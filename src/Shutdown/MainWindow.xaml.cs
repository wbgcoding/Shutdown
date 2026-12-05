using System;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown
{
    public partial class MainWindow : Window
    {
        sealed class Pending
        {
            public PowerAction Action;
            public DateTime TargetUtc;
            /// <summary>Uptime at the target; it puts TargetUtc right again after the clock is set.</summary>
            public TimeSpan Due;
            public TimeSpan Total;
            public DateTime Target => TargetUtc.ToLocalTime();
            public bool AppTimed;
            public bool WarnedLastMinute;
        }

        enum MessageKind { None, Info, Error }

        // The runner skips a target this late (the PC was asleep) instead of firing on wake.
        static readonly TimeSpan MissedGrace = ScheduleRunner.MissedGrace;

        // The window ticks every second; a last tick this close to the target means the PC was awake until then.
        static readonly TimeSpan TickSlack = TimeSpan.FromSeconds(10);

        readonly SettingsStore _store;
        readonly Settings _settings;
        readonly IShutdownRunner _runner;
        readonly IRunnerControl _control;
        readonly DispatcherTimer _tick;
        readonly Action _unwatchTheme;
        DateTime _date;
        Pending _pending;
        bool _loading = true;
        string _lastInputError;
        // A Windows-timed schedule whose last save failed: only this window knows about it.
        bool _pendingUnsaved;
        TimeSpan _lastTick;

        MessageKind _msgKind;
        string _msgKey, _msgDetail;
        bool _msgShowLog;

        /// <summary>Time since Windows started; it keeps counting when the wall clock is set.</summary>
        internal static Func<TimeSpan> Uptime = SystemUptime.Now;

        /// <summary>Identifies the current Windows start; a pending schedule from an earlier start is gone.</summary>
        internal static Func<string> BootMarker = BootInfo.ReadMarker;

        readonly Func<DateTime> _clock;
        DateTime Now() => _clock();
        DateTime NowUtc() => _clock().ToUniversalTime();

        public MainWindow(SettingsStore store, Settings settings, IShutdownRunner runner, Func<DateTime> clock = null)
            : this(store, settings, runner, new RunnerControl(), clock)
        {
        }

        internal MainWindow(SettingsStore store, Settings settings, IShutdownRunner runner, IRunnerControl control, Func<DateTime> clock)
        {
            _clock = clock ?? (() => DateTime.Now);
            _store = store;
            _settings = settings;
            _runner = runner;
            _control = control;
            _lastTick = Uptime();
            InitializeComponent();
            ModeArea.Moving += OnModeAreaMoving;
            ModeArea.Settled += OnModeAreaSettled;

            InitializeAction(settings.Action);
            (settings.Mode == nameof(TimeMode.At) ? ModeAt : ModeCountdown).IsChecked = true;
            InitializeCountdown(settings);

            // One real hour ahead: wall-clock math lands in the gap or an hour off on a DST change day.
            var start = Now().ToUniversalTime().AddHours(1).ToLocalTime();
            start = start.AddMinutes((5 - start.Minute % 5) % 5);
            _date = start.Date;
            AtHour.Value = start.Hour;
            AtMinute.Value = start.Minute;

            foreach (var sp in new[] { AtHour, AtMinute }) sp.ValueChanged += (s, e) => OnInputChanged(s, null);

            _pending = RestorePending(settings);
            if (_pending == null)
            {
                // Expired, unreadable or from before a restart (Windows dropped it): forget it so it never shows up again.
                settings.ClearPending();
            }

            if (settings.Left.HasValue && settings.Top.HasValue && OnScreen(settings.Left.Value, settings.Top.Value))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.Left.Value;
                Top = settings.Top.Value;
            }

            Loc.I.Changed += OnLanguageChanged;
            _unwatchTheme = Theme.Watch(() => { Theme.Apply(Application.Current.Resources); Theme.ApplyTitleBar(this); });
            SystemEvents.TimeChanged += OnTimeChanged;
            SourceInitialized += (s, e) => Theme.ApplyTitleBar(this);
            Activated += (s, e) => RefreshActionAvailability();
            SizeChanged += (s, e) => KeepOnScreen();
            // Without the system frame, Windows 10 draws no window edge (Windows 11 adds its own border and corners).
            if (Environment.OSVersion.Version.Build < 22000)
            {
                BorderThickness = new Thickness(1);
                SetResourceReference(BorderBrushProperty, "ControlBorder");
            }

            _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += (s, e) => OnTick();
            _tick.Start();

            _loading = false;
            RefreshTexts();
            if (_restoreFailed) ShowError("MsgRunnerGone", null, true);
        }

        void OnLanguageChanged(object sender, EventArgs e) => RefreshTexts();

        // .NET caches the local zone; after a zone or clock change the shown times would use the old one.
        internal void OnTimeChanged(object sender, EventArgs e)
        {
            TimeZoneInfo.ClearCachedData();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // Windows' timer and the app's countdown run on uptime: a clock change moves only the shown time.
                if (_pending != null) _pending.TargetUtc = NowUtc() + (_pending.Due - Uptime());
                UpdateUi();
            }));
        }

        // Loc and the system theme events are process-wide and would keep a closed window alive.
        protected override void OnClosed(EventArgs e)
        {
            _tick.Stop();
            _saveTimer?.Stop();
            _adjustTimer?.Stop();
            DisposeTrayIcon();
            _pending = null;
            Loc.I.Changed -= OnLanguageChanged;
            _unwatchTheme();
            SystemEvents.TimeChanged -= OnTimeChanged;
            base.OnClosed(e);
        }

        static bool OnScreen(double left, double top) =>
            left >= SystemParameters.VirtualScreenLeft - 50 &&
            top >= SystemParameters.VirtualScreenTop - 10 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

        // The window grows when a status or message card appears; keep its bottom inside the work area.
        void KeepOnScreen()
        {
            if (WindowState != WindowState.Normal || !IsLoaded) return;
            var area = SystemParameters.WorkArea;
            // WorkArea is the primary monitor; leave windows on other monitors alone (beside, above or below).
            if (Left < area.Left || Left > area.Right || Top < area.Top || Top >= area.Bottom) return;
            double overflow = Top + ActualHeight - area.Bottom;
            if (overflow > 0) Top = Math.Max(area.Top, Top - overflow);
        }

        public void BringToFront()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            HideTrayIcon();
            // Topmost for a moment lifts the window above others even where Windows refuses the focus.
            if (!Topmost)
            {
                Topmost = true;
                Topmost = false;
            }
            Activate();
        }

        void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

        void OnCloseButton(object sender, RoutedEventArgs e) => Close();

        /// <summary>
        /// Closes for a newer build of the app that was just started; false (window stays) while the
        /// schedule exists only in this window, with the reason shown.
        /// </summary>
        public bool CloseForNewerBuild()
        {
            if (_pendingUnsaved)
            {
                // The newer copy restores schedules only from the settings file, so it would lose this one.
                ShowInfo("NewerBuildWaitsUnsaved");
                return false;
            }
            Close();
            return true;
        }

        TimeMode SelectedMode => ModeAt.IsChecked == true ? TimeMode.At : TimeMode.Countdown;

        ScheduleResult Compute(DateTime now) =>
            SelectedMode == TimeMode.At
                ? Schedule.FromTarget(_date, AtHour.Value, AtMinute.Value, now)
                : ComputeCountdown(now);

        void RefreshTexts()
        {
            var L = Loc.I;
            DurHours.Caption = L["Hours"];
            DurMinutes.Caption = L["Minutes"];
            AtHour.Caption = L["Hour"];
            AtMinute.Caption = L["Minute"];
            Extend15Button.Content = "+" + L.F("ChipMinutes", 15);
            Extend60Button.Content = "+" + L.F("ChipHours", 1);

            RefreshPresetChips();
            UpdateUi();
            RenderMessage();
        }

        void OnInputChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            UpdateUi();
            PersistSoon();
        }

        /// <summary>Input changes are saved after this pause, so a click's first animation frames never wait on the disk.</summary>
        internal static TimeSpan InputSaveDelay = TimeSpan.FromMilliseconds(400);
        DispatcherTimer _saveTimer;

        void PersistSoon()
        {
            if (InputSaveDelay <= TimeSpan.Zero) { Persist(); return; }
            if (_saveTimer == null)
            {
                _saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = InputSaveDelay };
                _saveTimer.Tick += (s, e) => Persist();
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        void UpdateUi()
        {
            if (_loading) return;
            var L = Loc.I;
            var now = Now();
            var action = SelectedAction;
            bool appTimed = Schedule.IsAppTimed(action);

            if (SelectedMode == TimeMode.At) KeepTargetAhead(now);
            // A switch between countdown and date fades the new rows in while the area slides to its new height.
            if (_shownMode is TimeMode shown && shown != SelectedMode) ModeArea.FadeIn();
            _shownMode = SelectedMode;

            CountdownPanel.Visibility = SelectedMode == TimeMode.Countdown ? Visibility.Visible : Visibility.Collapsed;
            AtPanel.Visibility = SelectedMode == TimeMode.At ? Visibility.Visible : Visibility.Collapsed;
            DateRow.Visibility = AtPanel.Visibility;

            string dateText = L.DateText(_date);
            if (DateLabel.Text != dateText)
            {
                if (_shownDate is DateTime before && before != _date) SlideDate(DateLabel.Text, _date > before ? 1 : -1);
                DateLabel.Text = dateText;
            }
            _shownDate = _date;
            bool prevDay = _date > now.Date;
            // A focused control that turns itself off drops the focus to the window and Tab starts over.
            if (!prevDay && PrevDay.IsKeyboardFocused) NextDay.Focus();
            PrevDay.IsEnabled = prevDay;
            // A day chip that would pick the day already shown is off, so only a click that changes something is offered.
            bool today = _date != now.Date, tomorrow = _date != now.Date.AddDays(1);
            if (!today && TodayChip.IsKeyboardFocused) TomorrowChip.Focus();
            if (!tomorrow && TomorrowChip.IsKeyboardFocused) TodayChip.Focus();
            TodayChip.IsEnabled = today;
            TomorrowChip.IsEnabled = tomorrow;

            var (startKey, actionKey, icon) = action switch
            {
                PowerAction.Restart => ("StartRestart", "ActRestart", "\uE777"),
                PowerAction.Hibernate => ("StartHibernate", "ActHibernate", "\uE823"),
                PowerAction.Sleep => ("StartSleep", "ActSleep", SleepIcon.Text),
                _ => ("StartShutdown", "ActShutdown", "\uE7E8")
            };
            bool pending = _pending != null;
            StartText.Text = L[pending ? "StartReschedule" : startKey];
            System.Windows.Automation.AutomationProperties.SetName(StartButton,
                pending ? L.F("StartRescheduleFmt", L[actionKey]) : StartText.Text);
            StartIcon.Text = icon;

            Chips.Visibility = SelectedMode == TimeMode.Countdown ? Visibility.Visible : Visibility.Collapsed;
            UpdatePresetChips();

            var r = Compute(now);
            StartButton.IsEnabled = r.Ok;
            AnnounceInputError(r.Ok ? null : r.ErrorKey);
            SetBrush(ResultText, r.Ok ? "Text" : "Danger");
            // Show what the inputs do not: the end time for a countdown, the time left for a date.
            ResultText.Text = !r.Ok ? L[r.ErrorKey] : SelectedMode == TimeMode.Countdown
                ? L.F("SummaryAt", L.RelativeDateText(r.Target, now), L.TimeText(r.Target))
                : L.F("SummaryIn", L.Span(NearestMinute(r.TargetUtc - now.ToUniversalTime())));
            UpdatePending(now);
            if (IsInTray) _trayIcon.Show(Title);
        }

        bool _keepingAhead;
        bool _heldHeight;

        // Growing the window every frame makes Windows paint the new strip black for a moment and stutters:
        // the window takes its new height at once and the rows slide into the room. Shrinking keeps following
        // the content, since a smaller window uncovers nothing.
        void OnModeAreaMoving(double from, double to)
        {
            if (to <= from || WindowState != WindowState.Normal) return;
            if (!_heldHeight)
            {
                _heldHeight = true;
                SizeToContent = SizeToContent.Manual;
            }
            Height = ActualHeight + (to - from);
        }

        void OnModeAreaSettled(object sender, EventArgs e)
        {
            if (!_heldHeight) return;
            _heldHeight = false;
            SizeToContent = SizeToContent.Height;
        }
        TimeMode? _shownMode;

        // A date and time is a whole minute on the clock while now is not: 30 s to 89 s left reads "in 1 min",
        // and 2:59:30 left before a time three hours ahead reads "in 3 h".
        static TimeSpan NearestMinute(TimeSpan t) =>
            TimeSpan.FromMinutes(Math.Max(1, Math.Round(t.TotalMinutes, MidpointRounding.AwayFromZero)));

        static bool FarEnough(ScheduleResult r, DateTime now) =>
            r.Ok && (r.TargetUtc - now.ToUniversalTime()).TotalSeconds >= Schedule.MinPickLeadSeconds;

        /// <summary>
        /// A date and time never lies in the past or closer than the pick lead: stepping back stops at the
        /// earliest minute that reads "in 1 min", and a target the clock catches up with moves along with it.
        /// </summary>
        void KeepTargetAhead(DateTime now)
        {
            if (_keepingAhead) return;
            var r = Schedule.FromTarget(_date, AtHour.Value, AtMinute.Value, now);
            if (FarEnough(r, now) || (!r.Ok && r.ErrorKey != "ErrPast" && r.ErrorKey != "ErrTooSoon")) return;
            var earliest = now.AddSeconds(Schedule.MinPickLeadSeconds);
            earliest = new DateTime(earliest.Year, earliest.Month, earliest.Day, earliest.Hour, earliest.Minute, 0);
            // Whole minutes only, so round up until the lead is met (a DST gap is skipped the same way).
            for (int i = 0; i < 120 && !FarEnough(Schedule.FromTarget(earliest.Date, earliest.Hour, earliest.Minute, now), now); i++)
                earliest = earliest.AddMinutes(1);
            _keepingAhead = true;
            try
            {
                _date = earliest.Date;
                AtHour.Value = earliest.Hour;
                AtMinute.Value = earliest.Minute;
            }
            finally { _keepingAhead = false; }
        }

        // Runs every second: a new resource reference only when the colour actually changes.
        static void SetBrush(TextBlock t, string key)
        {
            if (Equals(t.Tag, key)) return;
            t.Tag = key;
            t.SetResourceReference(TextBlock.ForegroundProperty, key);
        }

        // Screen readers hear why Start is disabled, once per new reason rather than on every tick.
        void AnnounceInputError(string errorKey)
        {
            System.Windows.Automation.AutomationProperties.SetHelpText(StartButton, errorKey == null ? "" : Loc.I[errorKey]);
            if (errorKey == _lastInputError) return;
            _lastInputError = errorKey;
            if (errorKey != null && !_loading) AnnounceChange(ResultText);
        }

        internal void OnTick()
        {
            // A schedule handed to Windows stays until aborted or replaced: Windows counts its own timer and may fire later than this clock.
            // A hibernate or sleep schedule belongs to the runner process; this window only shows it and drops the card once it is over.
            // Uptime, not the wall clock: a clock change seen before its TimeChanged event must not end it early.
            var now = Uptime();
            var before = _lastTick;
            _lastTick = now;
            if (_pending?.AppTimed == true)
            {
                var p = _pending;
                if (now >= p.Due)
                {
                    // The settings stay as they are: the runner reads them once more at the target.
                    // The PC suspended by the runner (or hibernated) wakes up long after the target; a PC that
                    // was already off at the target did not run anything.
                    ResetLastMinuteWarning();
                    _pending = null;
                    if (now - p.Due > MissedGrace && before < p.Due - TickSlack) ShowInfo("MsgMissed");
                }
                else if (!_control.IsAlive())
                {
                    // Ended from outside while the schedule is still saved: start it again. A runner that keeps
                    // ending, or one that will not start, leaves nothing that would run, so the card goes.
                    bool justRevived = _revivedAt is TimeSpan at && now - at < ReviveQuiet;
                    if (justRevived || !ReviveRunner(p.Action))
                    {
                        ClearPending();
                        ShowError("MsgRunnerGone", null, true);
                    }
                }
            }
            UpdateUi();
            WarnLastMinute();
        }

        void OnStart(object sender, RoutedEventArgs e)
        {
            if (!Compute(Now()).Ok) { UpdateUi(); return; }
            if (SelectedMode == TimeMode.Countdown && !DurMinutes.Commit()) return;
            ReplaceSchedule(SelectedAction, () => Compute(Now()));
        }

        void OnAbort(object sender, RoutedEventArgs e)
        {
            HideMessage();
            // The runner's schedule needs no call to Windows: Start already cleared Windows' schedule.
            // A Windows schedule only counts as gone when /a says so.
            // Success needs no message: the pending card disappearing says it.
            if (_pending?.AppTimed == true)
            {
                ClearPending();
                UpdateUi();
                return;
            }
            if (TryRun(Schedule.AbortArgs, out int code))
            {
                if (AbortSucceeded(code)) ClearPending();
                else ShowRunError(Schedule.AbortArgs, code);
            }
            UpdateUi();
        }

        /// <summary>
        /// Forgets the pending schedule. A runner that waits for it is stopped only after the settings no longer
        /// hold it, so a runner that misses the signal still finds nothing to run.
        /// </summary>
        void ClearPending(bool persist = true)
        {
            DropAdjust();
            ResetLastMinuteWarning();
            bool runner = _pending?.AppTimed == true;
            _pending = null;
            // The note for a newer copy is about the schedule that just ended.
            if (_msgKey == "NewerBuildWaitsUnsaved") HideMessage();
            if (_settings.ClearPending() && persist) Persist();
            if (runner && persist) StopRunner();
        }

        /// <summary>Stops the runner process; its schedule is already gone from the settings. Shows an error when it cannot be reached.</summary>
        void StopRunner()
        {
            bool stopped;
            Log.Write("runner: cancel sent");
            try { stopped = _control.Cancel(); }
            catch (InvalidOperationException ex) { Log.Write("runner stop failed", ex); stopped = false; }
            if (!stopped) ShowError("ErrRunnerStop", null, true);
        }

        /// <summary>Runs shutdown.exe; false and an error message when it fails.</summary>
        bool Execute(string args) => Execute(args, out _);

        /// <summary>maybeScheduled: the call timed out and taking it back failed too, so Windows may still run it.</summary>
        bool Execute(string args, out bool maybeScheduled)
        {
            maybeScheduled = false;
            if (!TryRun(args, out int code)) return false;
            if (code == 0) return true;
            // A timed-out call may still have registered the schedule; take it back so none stays hidden.
            if (code == ShutdownRunner.TimeoutCode)
                maybeScheduled = !TryRun(Schedule.AbortArgs, out int undo) || !AbortSucceeded(undo);
            ShowRunError(args, code);
            return false;
        }

        // Nothing left to abort counts as aborted.
        static bool AbortSucceeded(int code) => code == 0 || code == ShutdownRunner.ErrorNoShutdownInProgress;

        // Without a listener (no screen reader) there is nothing to raise and no peer to create. CreatePeerForElement,
        // not FromElement: the latter is null until a client asked for the peer, as for a card that was just collapsed.
        static void AnnounceChange(UIElement element)
        {
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        bool TryRun(string args, out int code)
        {
            code = 0;
            try
            {
                code = _runner.Run(args);
                Log.Write("shutdown " + args + " -> " + code);
                return true;
            }
            catch (RunnerException ex)
            {
                Log.Write("shutdown start failed", ex);
                ShowError("ErrStart", ex.Message, true);
                return false;
            }
        }

        void ShowRunError(string args, int code)
        {
            bool timeout = code == ShutdownRunner.TimeoutCode;
            string key = code == ShutdownRunner.ErrorAccessDenied ? "ErrAccessDenied" : timeout ? "ErrTimeout" : "ErrRunFailed";
            // The timeout marker is the app's own, not an exit code of shutdown.exe.
            ShowError(key, "shutdown " + args + (timeout ? "" : ": " + Loc.I.F("ExitCodeFmt", code)), false);
        }

        public void ShowError(string key, string detail, bool showLog) => SetMessage(MessageKind.Error, key, detail, showLog);
        void ShowInfo(string key) => SetMessage(MessageKind.Info, key, null, false);
        void HideMessage() => SetMessage(MessageKind.None, null, null, false);

        void SetMessage(MessageKind kind, string key, string detail, bool showLog)
        {
            _msgKind = kind; _msgKey = key; _msgDetail = detail; _msgShowLog = showLog;
            RenderMessage();
            if (IsInTray && (kind == MessageKind.Error || (kind == MessageKind.Info && key == "MsgMissed")))
            {
                RestoreWithoutFocus();
                Flash(this);
            }
            if (kind != MessageKind.None) AnnounceChange(MessageText);
        }

        void RenderMessage()
        {
            if (_msgKind == MessageKind.None) { MessageCard.Visibility = Visibility.Collapsed; return; }
            MessageCard.Visibility = Visibility.Visible;
            bool error = _msgKind == MessageKind.Error;
            MessageCard.SetResourceReference(Border.BackgroundProperty, error ? "DangerSoft" : "Control");
            MessageText.SetResourceReference(ForegroundProperty, error ? "Danger" : "Text");
            MessageText.Text = Loc.I[_msgKey];
            MessageDetail.Text = _msgDetail ?? "";
            MessageDetail.Visibility = string.IsNullOrEmpty(_msgDetail) ? Visibility.Collapsed : Visibility.Visible;
            CopyButton.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
            OpenLogButton.Visibility = error && _msgShowLog ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnCopyMessage(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(MessageText.Text + (string.IsNullOrEmpty(_msgDetail) ? "" : Environment.NewLine + _msgDetail)); }
            catch (Exception ex) { Log.Write("clipboard", ex); }
        }

        void OnOpenLog(object sender, RoutedEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppPaths.LogDir);
                Process.Start(new ProcessStartInfo(AppPaths.LogDir) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("open log folder", ex); }
        }

        void OnDismissMessage(object sender, RoutedEventArgs e) => HideMessage();

        DateTime? _shownDate;
        readonly TranslateTransform _dateShift = new TranslateTransform();
        readonly TranslateTransform _dateGhostShift = new TranslateTransform();
        static readonly Duration DateSlideTime = new Duration(TimeSpan.FromMilliseconds(220));
        static readonly IEasingFunction DateSlideEase = Frozen.Of(new CubicEase { EasingMode = EasingMode.EaseOut });
        const double DateSlideDistance = 36;

        /// <summary>direction 1: a later day, it comes in from the right; -1: an earlier one, from the left.</summary>
        void SlideDate(string before, int direction)
        {
            if (!NumberSpinner.Animations || !SystemParameters.ClientAreaAnimation || !IsLoaded || DateRow.Visibility != Visibility.Visible) return;
            double from = DateSlideDistance * direction;
            DateLabel.RenderTransform = _dateShift;
            DateGhost.RenderTransform = _dateGhostShift;
            DateGhost.Text = before;
            _dateShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, DateSlideTime) { EasingFunction = DateSlideEase });
            DateLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, DateSlideTime));
            _dateGhostShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -from, DateSlideTime) { EasingFunction = DateSlideEase });
            DateGhost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, DateSlideTime));
        }

        void OnPrevDay(object sender, RoutedEventArgs e)
        {
            if (_date > Now().Date) _date = _date.AddDays(-1);
            UpdateUi();
        }

        void OnNextDay(object sender, RoutedEventArgs e) { _date = _date.AddDays(1); UpdateUi(); }
        void OnToday(object sender, RoutedEventArgs e) { _date = Now().Date; UpdateUi(); }
        void OnTomorrow(object sender, RoutedEventArgs e) { _date = Now().Date.AddDays(1); UpdateUi(); }

        bool Persist()
        {
            if (_loading) return true;
            _saveTimer?.Stop();
            _settings.Action = SelectedAction.ToString();
            _settings.Mode = SelectedMode.ToString();
            _settings.Hours = DurHours.Value;
            _settings.Minutes = DurMinutes.Value;
            if (WindowState == WindowState.Normal && IsLoaded) { _settings.Left = Left; _settings.Top = Top; }
            bool ok = _store.Save(_settings);
            _pendingUnsaved = !ok && _pending?.AppTimed == false;
            return ok;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            DurMinutes.Commit();
            CommitAdjust();
            Persist();
            base.OnClosing(e);
        }
    }
}
