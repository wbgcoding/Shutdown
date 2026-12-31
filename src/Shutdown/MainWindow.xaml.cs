using System;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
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
        // The schedule the settings file holds, as far as this window knows: it would come back with the next one.
        string _fileAction;
        long? _fileDue;
        TimeSpan _lastTick;

        MessageKind _msgKind;
        string _msgKey, _msgDetail;
        bool _msgShowLog, _msgRetry;

        /// <summary>Time since Windows started; it keeps counting when the wall clock is set.</summary>
        internal static Func<TimeSpan> Uptime = SystemUptime.Now;

        /// <summary>Identifies the current Windows start; a pending schedule from an earlier start is gone.</summary>
        internal static Func<string> BootMarker = BootInfo.ReadMarker;

        /// <summary>Whether a monitor shows this point; tests stand in a desktop with gaps.</summary>
        internal static Func<Point, bool> ShownByMonitor = Monitors.Cover;
        internal static Func<int, int, bool> PixelShown = Monitors.CoverPixel;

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
            _lane = new WorkLane(Dispatcher);
            InitializeComponent();
            InitializeMotion();

            InitializeAction(settings.Action);
            (settings.Mode == nameof(TimeMode.At) ? ModeAt : ModeCountdown).IsChecked = true;
            InitializeCountdown(settings);

            // One real hour ahead: wall-clock math lands in the gap or an hour off on a DST change day.
            // Rounded up to five minutes before going local, so the rounding cannot step into a DST gap either.
            var utc = Now().ToUniversalTime().AddHours(1);
            var start = utc.AddMinutes((5 - utc.Minute % 5) % 5).ToLocalTime();
            _date = start.Date;
            AtHour.Value = start.Hour;
            AtMinute.Value = start.Minute;

            foreach (var sp in new[] { AtHour, AtMinute })
            {
                sp.ValueChanged += (s, e) => OnInputChanged(s, null);
                sp.TypingEnded += (s, e) => OnInputChanged(s, null);
            }

            _pending = RestorePending(settings);
            // Expired, unreadable or from before a restart (Windows dropped it): forget it so it never shows up again.
            if (_pending == null && !_restoreFailed) settings.ClearPending();
            _fileAction = settings.PendingAction;
            _fileDue = settings.PendingDue;
            // One whose runner did not start is forgotten too, but the next window could revive it from the file.
            if (_restoreFailed) settings.ClearPending();

            if (settings.PixelLeft is int pixelLeft && settings.PixelTop is int pixelTop)
            {
                // The title bar has to be on a monitor, so the window can be seen and dragged.
                if (PixelShown(pixelLeft + 75, pixelTop + 10) && PixelShown(pixelLeft + 75, pixelTop + 35))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    SourceInitialized += (s, e) => WindowPlace.Put(this, pixelLeft, pixelTop);
                }
            }
            else if (settings.Left.HasValue && settings.Top.HasValue && OnScreen(settings.Left.Value, settings.Top.Value))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.Left.Value;
                Top = settings.Top.Value;
            }

            Loc.I.Changed += OnLanguageChanged;
            _unwatchTheme = Theme.Watch(() => { Theme.Apply(Application.Current.Resources); Theme.ApplyTitleBar(this); });
            SystemEvents.TimeChanged += OnTimeChanged;
            if (Application.Current != null) Application.Current.SessionEnding += OnSessionEnding;
            SourceInitialized += (s, e) => Theme.ApplyTitleBar(this);
            Activated += (s, e) => RefreshActionAvailability();
            // Without the system frame, Windows 10 draws no window edge (Windows 11 adds its own border and corners).
            if (Environment.OSVersion.Version.Build < 22000)
            {
                Shell.BorderThickness = new Thickness(1, 1, 1, 0);
                BottomLine.Height = 1;
            }
            if (WindowEdge.HasGlass) WindowChrome.GetWindowChrome(this).GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness;

            _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += (s, e) => OnTick();
            _tick.Start();

            _loading = false;
            RefreshTexts();
            if (_restoreFailed)
            {
                Persist();
                ShowRunnerGone();
            }
        }

        void OnLanguageChanged(object sender, EventArgs e) => RefreshTexts();

        // .NET caches the local zone; after a zone or clock change the shown times would use the old one.
        internal void OnTimeChanged(object sender, EventArgs e)
        {
            TimeZoneInfo.ClearCachedData();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // Windows' timer and the app's countdown run on uptime: a clock change moves only the shown time.
                foreach (var p in new[] { _pending, _ahead })
                    if (p != null) p.TargetUtc = NowUtc() + (p.Due - Uptime());
                UpdateUi();
            }));
        }

        // Loc and the system theme events are process-wide and would keep a closed window alive.
        protected override void OnClosed(EventArgs e)
        {
            _isClosed = true;
            _tick.Stop();
            _saveTimer?.Stop();
            _adjustTimer?.Stop();
            DisposeTrayIcon();
            _pending = null;
            Loc.I.Changed -= OnLanguageChanged;
            _unwatchTheme();
            SystemEvents.TimeChanged -= OnTimeChanged;
            if (Application.Current != null) Application.Current.SessionEnding -= OnSessionEnding;
            base.OnClosed(e);
        }

        // On a monitor means its title bar: the point is well inside it, so the window can be seen and dragged.
        static bool OnScreen(double left, double top) =>
            ShownByMonitor(new Point(left + 75, top + 35)) &&
            left >= SystemParameters.VirtualScreenLeft - 50 &&
            top >= SystemParameters.VirtualScreenTop - 10 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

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
        /// schedule exists only in this window, with the reason shown, or when the newer build has given up meanwhile
        /// (<paramref name="stale"/>, asked once the running work is done).
        /// </summary>
        public bool CloseForNewerBuild(Func<bool> stale = null)
        {
            // Whatever closing would still hand over goes first: it may wait for the runner or shutdown.exe longer
            // than the newer build waits.
            _lane.Finish();
            CommitAdjust();
            _lane.Finish();
            if (stale?.Invoke() == true) return false;
            if (_pendingUnsaved)
            {
                // The newer copy restores schedules only from the settings file, so it would lose this one.
                ShowInfo("NewerBuildWaitsUnsaved");
                return false;
            }
            CloseWithoutAsking();
            return true;
        }

        TimeMode SelectedMode => ModeAt.IsChecked == true ? TimeMode.At : TimeMode.Countdown;

        ScheduleResult Compute(DateTime now) =>
            SelectedMode == TimeMode.At
                ? ComputeAt(now)
                : ComputeCountdown(now);

        void RefreshTexts()
        {
            var L = Loc.I;
            DurHours.Caption = L["Hours"];
            DurMinutes.Caption = L["Minutes"];
            AtHour.Caption = L["Hour"];
            AtMinute.Caption = L["Minute"];
            Extend15Button.Content = "+" + L.F("ChipMinutes", (int)ExtendShort.TotalMinutes);
            Extend60Button.Content = "+" + L.F("ChipHours", (int)ExtendLong.TotalHours);

            RefreshPresetChips();
            UpdateUi();
            RenderMessage();
        }

        void OnInputChanged(object sender, RoutedEventArgs e)
        {
            // Moving the time along sets hour and minute one after the other: the state in between is no input.
            if (_loading || _movingAhead) return;
            UpdateUi();
            // A time that only moved along with the clock is not stored; the user's change around it is.
            if (!_keepingAhead) PersistSoon();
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
                // A schedule that is being handed over saves the inputs with it, or after it.
                _saveTimer.Tick += (s, e) => { if (!_lane.IsBusy) Persist(); };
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
            ShowMode();

            CountdownPanel.Visibility = SelectedMode == TimeMode.Countdown ? Visibility.Visible : Visibility.Collapsed;
            AtPanel.Visibility = SelectedMode == TimeMode.At ? Visibility.Visible : Visibility.Collapsed;
            DateRow.Visibility = AtPanel.Visibility;

            ShowDate();
            bool prevDay = _date > now.Date;
            // A focused control that turns itself off drops the focus to the window and Tab starts over.
            if (!prevDay && PrevDay.IsKeyboardFocused) NextDay.Focus();
            PrevDay.IsEnabled = prevDay;
            // A day chip that would pick the day already shown is off, so only a click that changes something is offered.
            bool today = _date != now.Date, tomorrow = _date != now.Date.AddDays(1);
            // The chip that comes back goes on first: one that is still off cannot take the focus.
            if (today) TodayChip.IsEnabled = true;
            if (tomorrow) TomorrowChip.IsEnabled = true;
            if (!today && TodayChip.IsKeyboardFocused) TomorrowChip.Focus();
            if (!tomorrow && TomorrowChip.IsKeyboardFocused) TodayChip.Focus();
            TodayChip.IsEnabled = today;
            TomorrowChip.IsEnabled = tomorrow;

            var (startKey, actionKey) = action switch
            {
                PowerAction.Restart => ("StartRestart", "ActRestart"),
                PowerAction.Hibernate => ("StartHibernate", "ActHibernate"),
                PowerAction.Sleep => ("StartSleep", "ActSleep"),
                _ => ("StartShutdown", "ActShutdown")
            };
            bool pending = Shown != null;
            ShowStartLabel(L[pending ? "StartReschedule" : startKey], ActionIcon(action));
            System.Windows.Automation.AutomationProperties.SetName(StartButton,
                pending ? L.F("StartRescheduleFmt", L[actionKey]) : StartText.Text);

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
            if (IsInTray) _trayIcon.Show(TrayText);
        }

        bool _keepingAhead, _movingAhead;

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
            if (_keepingAhead || IsTypingTime) return;
            if (!TryEarliest(now, out var earliest)) return;
            _movingAhead = true;
            try
            {
                _date = earliest.Date;
                AtHour.Value = earliest.Hour;
                AtMinute.Value = earliest.Minute;
            }
            finally { _movingAhead = false; }
        }

        // A time being typed is left alone until it is committed: snapping "1" to the next minute would rewrite
        // the box before the "8" of "18" arrives.
        bool IsTypingTime => AtHour.IsTyping || AtMinute.IsTyping;

        /// <summary>The date and time as shown, or while typing the earliest valid one a commit would land on.</summary>
        ScheduleResult ComputeAt(DateTime now) =>
            IsTypingTime && TryEarliest(now, out var e)
                ? Schedule.FromTarget(e.Date, e.Hour, e.Minute, now)
                : Schedule.FromTarget(_date, AtHour.Value, AtMinute.Value, now);

        /// <summary>False while the shown date and time is fine; otherwise the earliest minute that is.</summary>
        bool TryEarliest(DateTime now, out DateTime earliest)
        {
            earliest = default;
            var r = Schedule.FromTarget(_date, AtHour.Value, AtMinute.Value, now);
            if (FarEnough(r, now) || (!r.Ok && r.ErrorKey != "ErrPast" && r.ErrorKey != "ErrTooSoon")) return false;
            // In real time: on the night the clocks go back, local arithmetic would skip the repeated hour.
            earliest = now.ToUniversalTime().AddSeconds(Schedule.MinPickLeadSeconds).ToLocalTime();
            earliest = new DateTime(earliest.Year, earliest.Month, earliest.Day, earliest.Hour, earliest.Minute, 0);
            // Whole minutes only, so round up until the lead is met (a DST gap is skipped the same way).
            for (int i = 0; i < 120 && !FarEnough(Schedule.FromTarget(earliest.Date, earliest.Hour, earliest.Minute, now), now); i++)
                earliest = earliest.AddMinutes(1);
            return true;
        }

        // Runs every second: a new resource reference only when the colour actually changes.
        static void SetBrush(TextBlock t, string key)
        {
            if (Equals(t.Tag, key)) return;
            t.Tag = key;
            Effects.Recolour(t, key);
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
            // A schedule on its way to Windows or the runner is not settled yet: nothing to check or warn about.
            if (_lane.IsBusy) { UpdateUi(); return; }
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
                    if (justRevived) DropWithoutRunner();
                    else _lane.Run(async () =>
                    {
                        if (await WorkLane.Slow(() => ReviveRunner(p.Action))) return;
                        // A newer click has already decided what comes next.
                        if (!_lane.HasWaiting) DropWithoutRunner();
                    });
                }
            }
            UpdateUi();
            WarnLastMinute();
        }

        void DropWithoutRunner()
        {
            ClearPending();
            ShowRunnerGone();
            UpdateUi();
        }

        // Left in the file, the schedule would come back with the next window; Retry clears it.
        void ShowRunnerGone()
        {
            bool left = _fileAction != null;
            ShowError("MsgRunnerGone", left ? FileNotSaved : null, true, retry: left);
        }

        void OnStart(object sender, RoutedEventArgs e)
        {
            // The typed minutes first: checked before, a value that turns out invalid would cancel the old schedule.
            if (SelectedMode == TimeMode.Countdown && !DurMinutes.Commit()) return;
            // A typed time that has passed snaps to the earliest valid one now, before it is read.
            if (SelectedMode == TimeMode.At)
            {
                AtHour.CommitTyping();
                AtMinute.CommitTyping();
            }
            if (!Compute(Now()).Ok) { UpdateUi(); return; }
            // The inputs as they are at the click: they can change while the schedule is handed over.
            ReplaceSchedule(SelectedAction, FixInputs());
        }

        Func<ScheduleResult> FixInputs()
        {
            if (SelectedMode == TimeMode.At)
            {
                var day = _date;
                int hour = AtHour.Value, minute = AtMinute.Value;
                return () => Schedule.FromTarget(day, hour, minute, Now());
            }
            int hours = DurHours.Value, minutes = DurMinutes.Value;
            return () => Schedule.FromCountdown(hours, minutes, Now());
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
            if (runner && persist) _lane.Run(() => StopRunner());
        }

        /// <summary>
        /// Runs shutdown.exe for a new timer. False and an error message when none was set; true with the message when
        /// the call timed out and taking it back failed too, so Windows may still run it.
        /// </summary>
        async Task<bool> Execute(string args)
        {
            if (!(await TryRun(args) is int code)) return false;
            if (code == 0) return true;
            // A timed-out call may still have registered the schedule; take it back so none stays hidden.
            bool maybeScheduled = code == ShutdownRunner.TimeoutCode &&
                !(await TryRun(Schedule.AbortArgs) is int undo && AbortSucceeded(undo));
            ShowRunError(args, code);
            return maybeScheduled;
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

        /// <summary>The exit code of shutdown.exe; null and an error message when it could not be started.</summary>
        async Task<int?> TryRun(string args)
        {
            try
            {
                return await WorkLane.Slow(() =>
                {
                    int code = _runner.Run(args);
                    Log.Write("shutdown " + args + " -> " + code);
                    return code;
                });
            }
            catch (RunnerException ex)
            {
                Log.Write("shutdown start failed", ex);
                ShowError("ErrStart", ex.Message, true);
                return null;
            }
        }

        void ShowRunError(string args, int code)
        {
            bool timeout = code == ShutdownRunner.TimeoutCode;
            string key = code == ShutdownRunner.ErrorAccessDenied ? "ErrAccessDenied" : timeout ? "ErrTimeout" : "ErrRunFailed";
            // The timeout marker is the app's own, not an exit code of shutdown.exe.
            ShowError(key, "shutdown " + args + (timeout ? "" : ": " + Loc.I.F("ExitCodeFmt", code)), false);
        }

        /// <summary>retry: offers to cancel whatever is left, as a failed cancel always does.</summary>
        public void ShowError(string key, string detail, bool showLog, bool retry = false) =>
            SetMessage(MessageKind.Error, key, detail, showLog, retry || key == AbortFailedKey);
        void ShowInfo(string key) => SetMessage(MessageKind.Info, key, null, false);
        void HideMessage() => SetMessage(MessageKind.None, null, null, false);

        void SetMessage(MessageKind kind, string key, string detail, bool showLog, bool retry = false)
        {
            _msgKind = kind; _msgKey = key; _msgDetail = detail; _msgShowLog = showLog; _msgRetry = retry;
            RenderMessage();
            if (IsInTray && !_inClosing && (kind == MessageKind.Error || (kind == MessageKind.Info && key == "MsgMissed")))
            {
                RestoreWithoutFocus();
                Flash(this);
            }
            if (kind != MessageKind.None) AnnounceChange(MessageText);
        }

        void RenderMessage()
        {
            ResetCopied();
            ShowNotice(MessageCard, _msgKind != MessageKind.None);
            if (_msgKind == MessageKind.None) return;
            bool error = _msgKind == MessageKind.Error;
            MessageCard.SetResourceReference(Border.BackgroundProperty, error ? "DangerSoft" : "Control");
            MessageText.SetResourceReference(ForegroundProperty, error ? "Danger" : "Text");
            MessageText.Text = Loc.I[_msgKey];
            MessageDetail.Text = _msgDetail ?? "";
            MessageDetail.Visibility = string.IsNullOrEmpty(_msgDetail) ? Visibility.Collapsed : Visibility.Visible;
            CopyButton.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
            OpenLogButton.Visibility = error && _msgShowLog ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Visibility = _msgRetry ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnCopyMessage(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(MessageText.Text + (string.IsNullOrEmpty(_msgDetail) ? "" : Environment.NewLine + _msgDetail)); }
            catch (Exception ex)
            {
                Log.Write("clipboard", ex);
                return;
            }
            ShowCopied();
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
            TakeInputs();
            return Saved(_store.Save(_settings));
        }

        /// <summary>As <see cref="Persist"/>, with the file written off the window's thread; busy is tried again briefly.</summary>
        async Task<bool> PersistAway(int attempts = 1)
        {
            TakeInputs();
            return Saved(await WorkLane.Slow(() =>
            {
                for (int attempt = 1; ; attempt++)
                {
                    if (_store.Save(_settings)) return true;
                    if (attempt >= attempts) return false;
                    Thread.Sleep(100);
                }
            }));
        }

        void TakeInputs()
        {
            _saveTimer?.Stop();
            _settings.Action = SelectedAction.ToString();
            _settings.Mode = SelectedMode.ToString();
            _settings.Hours = DurHours.Value;
            _settings.Minutes = DurMinutes.Value;
            if (WindowState != WindowState.Normal || !IsLoaded) return;
            _settings.Left = Left;
            _settings.Top = _lift.HomeTop;
            bool read = WindowPlace.TryRead(this, _lift.HomeTop, out int pixelLeft, out int pixelTop);
            _settings.PixelLeft = read ? pixelLeft : (int?)null;
            _settings.PixelTop = read ? pixelTop : (int?)null;
        }

        bool Saved(bool ok)
        {
            if (ok)
            {
                _fileAction = _settings.PendingAction;
                _fileDue = _settings.PendingDue;
            }
            // Inputs that could not be saved do not make a schedule unsaved that is already in the file.
            _pendingUnsaved = !ok && _pending?.AppTimed == false &&
                (_fileAction != _settings.PendingAction || _fileDue != _settings.PendingDue);
            return ok;
        }

        // A window must not be shown while it closes.
        bool _inClosing;

        protected override void OnClosing(CancelEventArgs e)
        {
            DurMinutes.Commit();
            // Whatever is on its way to Windows or the runner arrives before the window goes.
            bool underway = _lane.IsBusy || _handed != null;
            _inClosing = true;
            try
            {
                _lane.Finish();
                CommitAdjust();
                _lane.Finish();
            }
            finally { _inClosing = false; }
            Persist();
            if (AskBeforeClose()) e.Cancel = true;
            else if (underway && !_closeAnswered && _msgKind == MessageKind.Error)
            {
                // It failed only now: closing would take the error along unseen. The next close goes through.
                e.Cancel = true;
                if (IsHiddenOrMinimized)
                    Dispatcher.BeginInvoke(new Action(() => { if (!_isClosed && !_closeAnswered) BringToFront(); }));
            }
            base.OnClosing(e);
        }

        /// <summary>The glyph of an action, as on its button.</summary>
        string ActionIcon(PowerAction action) => action switch
        {
            PowerAction.Restart => "\uE777",
            PowerAction.Hibernate => "\uE823",
            PowerAction.Sleep => SleepIcon.Text,
            _ => "\uE7E8"
        };
    }
}
