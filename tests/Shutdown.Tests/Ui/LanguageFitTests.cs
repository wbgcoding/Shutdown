using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// The window is a fixed 360 units wide, so every translation has to fit its control in every language.
    /// A string that does not fit is shortened in its resx file; the layout never changes.
    /// </summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class LanguageFitTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownFitTests-" + Guid.NewGuid().ToString("N"));
        DateTime _now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        readonly FakeRunner _runner = new FakeRunner();
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 5, 0, 0, DateTimeKind.Utc);
        readonly List<MainWindow> _windows = new List<MainWindow>();

        public static IEnumerable<object[]> AllLanguages => Loc.Languages.Select(l => new object[] { l });

        public LanguageFitTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            Sta.Run(() =>
            {
                foreach (var w in _windows) w.Close();
                Loc.I.Apply("en");
            });
            try { Directory.Delete(_dir, true); } catch { }
        }

        MainWindow Make(string language)
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => _now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            var w = new MainWindow(new SettingsStore(Path.Combine(_dir, SettingsStore.FileName)), new Settings { ConfirmClose = false }, _runner,
                new FakeRunnerControl(), () => _now);
            _windows.Add(w);
            Loc.I.Apply(language);
            return w;
        }

        static void LayOut(MainWindow w)
        {
            var root = Assert.IsAssignableFrom<FrameworkElement>(w.Content);
            double clientWidth = w.Width - w.BorderThickness.Left - w.BorderThickness.Right;
            root.Measure(new Size(clientWidth, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, clientWidth, root.DesiredSize.Height));
            root.UpdateLayout();
            // Runs the slider's deferred selection update.
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        static double NaturalWidth(UIElement e)
        {
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return e.DesiredSize.Width;
        }

        /// <summary>True when the text block is laid out on a single line (its wrapped height equals one line).</summary>
        static bool OnOneLine(TextBlock block)
        {
            double laidOut = block.ActualHeight;
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return laidOut <= block.DesiredSize.Height + 0.5;
        }

        static void AssertSegmentsFit(UniformGrid row, string what, string language) =>
            AssertSegmentsFit(row.Children.OfType<ToggleButton>(), row.ActualWidth, row.Columns, what, language);

        /// <summary>A segment in a grid cell has columnWidth / columns; one that spans both columns has the whole row.</summary>
        static void AssertSegmentsFit(Grid row, string what, string language) =>
            AssertSegmentsFit(row.Children.OfType<ToggleButton>().Where(s => s.Visibility == Visibility.Visible),
                row.ActualWidth, row.ColumnDefinitions.Count, what, language);

        static void AssertSegmentsFit(IEnumerable<ToggleButton> segments, double rowWidth, int columns, string what, string language)
        {
            foreach (var segment in segments)
            {
                int span = Grid.GetColumnSpan(segment);
                double cell = rowWidth / columns * Math.Max(1, span);
                double need = NaturalWidth(segment);
                Assert.True(need <= cell, $"[{language}] {what}: segment {segment.Name} needs {need:F1} px, its cell has {cell:F1} px.");
            }
        }

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Action_segments_fit_the_two_by_two_grid_whichever_is_checked(string language) => Sta.Run(() =>
        {
            var previousHibernate = MainWindow.HibernateAllowed;
            var previousSleep = MainWindow.SleepAllowed;
            try
            {
                var w = Make(language);
                var row = Assert.IsType<Grid>(w.ActShutdown.Parent);
                foreach (bool hibernate in new[] { true, false })
                foreach (bool sleep in new[] { true, false })
                {
                    MainWindow.HibernateAllowed = () => hibernate;
                    MainWindow.SleepAllowed = () => sleep;
                    typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(w, new object[] { EventArgs.Empty });
                    foreach (var act in new[] { w.ActShutdown, w.ActRestart, w.ActHibernate, w.ActSleep })
                    {
                        if (!act.IsEnabled) continue;
                        // The checked segment is semi-bold, the widest state of a segment.
                        act.IsChecked = true;
                        LayOut(w);
                        AssertSegmentsFit(row, $"hibernate {hibernate}, sleep {sleep}, {act.Name} checked", language);
                    }
                }
            }
            finally
            {
                MainWindow.HibernateAllowed = previousHibernate;
                MainWindow.SleepAllowed = previousSleep;
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Mode_segments_fit_their_row_whichever_is_checked(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            var row = Assert.IsType<UniformGrid>(w.ModeCountdown.Parent);
            foreach (var mode in new[] { w.ModeCountdown, w.ModeAt })
            {
                mode.IsChecked = true;
                LayOut(w);
                AssertSegmentsFit(row, mode.Name + " checked", language);
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Preset_chips_stay_on_one_row_in_every_language(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            LayOut(w);
            var tops = w.Chips.Children.Cast<FrameworkElement>().Select(c => c.TranslatePoint(new Point(0, 0), w.Chips).Y).Distinct().ToList();
            Assert.True(w.Chips.Children.Count >= 5);
            Assert.True(tops.Count == 1, $"[{language}] the preset chips wrap onto {tops.Count} rows.");
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Day_chips_and_the_date_label_fit_for_every_day_of_a_fortnight(string language) => Sta.Run(() =>
        {
            string culture = new Dictionary<string, string>
            {
                ["en"] = "en-US", ["de"] = "de-DE", ["es"] = "es-ES", ["pt"] = "pt-BR", ["it"] = "it-IT",
                ["nl"] = "nl-NL", ["pl"] = "pl-PL", ["tr"] = "tr-TR", ["ja"] = "ja-JP", ["zh"] = "zh-CN"
            }[language];
            var previous = System.Threading.Thread.CurrentThread.CurrentCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo(culture);
            try
            {
                // Late December: two-digit months and days, and every weekday within the fortnight.
                _now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Local);
                var w = Make(language);
                w.ModeAt.IsChecked = true;
                LayOut(w);
                double column = w.DateRow.ColumnDefinitions[2].ActualWidth;
                for (int day = 0; day < 14; day++)
                {
                    Click(w.NextDay);
                    LayOut(w);
                    foreach (string word in w.DateLabel.Text.Split(' ').Where(s => s.Length > 0))
                    {
                        double need = NaturalWidth(new TextBlock
                        {
                            Text = word, FontFamily = w.DateLabel.FontFamily, FontSize = w.DateLabel.FontSize,
                            FontWeight = w.DateLabel.FontWeight,
                        });
                        Assert.True(need <= column, $"[{language}] \"{word}\" of \"{w.DateLabel.Text}\" needs {need:F1} px, the column has {column:F1} px.");
                    }
                }
                // The two day chips share one width, so the longer word sets both.
                foreach (var chip in new[] { w.TodayChip, w.TomorrowChip })
                {
                    var text = Assert.IsType<string>(chip.Content);
                    Assert.True(chip.ActualWidth <= 100, $"[{language}] the day chip \"{text}\" is {chip.ActualWidth:F1} px wide.");
                }
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = previous; }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_start_button_text_stays_on_one_line_for_every_action(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            foreach (var act in new[] { w.ActShutdown, w.ActRestart, w.ActHibernate, w.ActSleep })
            {
                act.IsChecked = true;
                LayOut(w);
                Assert.True(OnOneLine(w.StartText), $"[{language}] the start button text \"{w.StartText.Text}\" wraps ({act.Name}).");
            }
            // The same button reads "Reschedule" while a schedule is pending.
            w.ActShutdown.IsChecked = true;
            Click(w.StartButton);
            LayOut(w);
            Assert.True(OnOneLine(w.StartText), $"[{language}] the start button text \"{w.StartText.Text}\" wraps (pending).");
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_pending_card_fits_for_every_action(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            foreach (var act in new[] { w.ActShutdown, w.ActRestart, w.ActHibernate, w.ActSleep })
            {
                act.IsChecked = true;
                w.DurHours.Value = 23;
                w.DurMinutes.Value = 59;
                if (w.PendingCard.Visibility == Visibility.Visible) Click(w.AbortButton);
                Click(w.StartButton);
                LayOut(w);
                Assert.Equal(Visibility.Visible, w.PendingCard.Visibility);

                string where = $"[{language}] pending {act.Name}";
                Assert.True(OnOneLine(w.PendingTitle), $"{where}: the title \"{w.PendingTitle.Text}\" wraps next to the clock \"{w.PendingClock.Text}\".");
                Assert.True(OnOneLine(w.PendingWhen), $"{where}: \"{w.PendingWhen.Text}\" wraps.");
                var abortText = ((Panel)w.AbortButton.Content).Children.OfType<TextBlock>().Single();
                Assert.True(OnOneLine(abortText), $"{where}: the button \"{abortText.Text}\" wraps.");
                double card = ((FrameworkElement)w.Extend15Button.Parent).ActualWidth;
                double used = w.Extend15Button.ActualWidth + 6 + w.Extend60Button.ActualWidth + w.AbortButton.ActualWidth;
                Assert.True(used <= card + 0.5, $"{where}: the postpone and cancel buttons need {used:F1} px of {card:F1} px.");
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_title_shows_the_whole_pending_text_with_a_clock_under_a_day(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            foreach (var act in new[] { w.ActShutdown, w.ActRestart, w.ActHibernate, w.ActSleep })
            {
                act.IsChecked = true;
                w.DurHours.Value = 23;
                w.DurMinutes.Value = 59;
                if (w.PendingCard.Visibility == Visibility.Visible) Click(w.AbortButton);
                Click(w.StartButton);
                LayOut(w);

                var title = w.TitleBar.Children.OfType<TitleGlyph>().Single();
                double available = title.ActualWidth;
                double need = NaturalWidth(new TextBlock
                {
                    Text = title.Text, FontFamily = title.FontFamily, FontSize = title.FontSize, FontWeight = title.FontWeight,
                });
                Assert.True(need <= available + 0.5, $"[{language}] the title \"{title.Text}\" needs {need:F1} px, the title bar has {available:F1} px.");
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_title_shows_a_countdown_of_days_whole_in_a_smaller_size(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            foreach (var act in new[] { w.ActShutdown, w.ActRestart, w.ActHibernate, w.ActSleep })
            {
                act.IsChecked = true;
                // 6 days 23:59: the widest countdown before the day count gets a second digit.
                w.DurHours.Value = 167;
                w.DurMinutes.Value = 59;
                if (w.PendingCard.Visibility == Visibility.Visible) Click(w.AbortButton);
                Click(w.StartButton);
                LayOut(w);

                var title = w.TitleBar.Children.OfType<TitleGlyph>().Single();
                double need = NaturalWidth(new TextBlock
                {
                    Text = title.Text, FontFamily = title.FontFamily, FontSize = title.FontSize, FontWeight = title.FontWeight,
                });
                Assert.True(need <= title.ActualWidth + 0.5,
                    $"[{language}] the title \"{title.Text}\" needs {need:F1} px at {title.FontSize}, the title bar has {title.ActualWidth:F1} px.");
                Assert.True(title.FontSize >= TitleGlyph.MinFontSize, $"[{language}] {title.FontSize}");
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Message_buttons_fit_their_panel(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            w.ShowError("ErrStart", "shutdown.exe: detail", true);
            LayOut(w);
            AssertOneRow(w, language, "error");

            w.ShowError("ErrStart", null, false);
            LayOut(w);
            AssertOneRow(w, language, "error without detail");
        });

        /// <summary>The message buttons sit in a wrapping panel; each one must fit the panel and read on one line.</summary>
        static void AssertOneRow(MainWindow w, string language, string what)
        {
            var visible = w.MessageActions.Children.Cast<Button>().Where(c => c.Visibility == Visibility.Visible).ToList();
            Assert.NotEmpty(visible);
            foreach (var button in visible)
            {
                Assert.True(button.ActualWidth <= w.MessageActions.ActualWidth + 0.5, $"[{language}] the {what} button \"{button.Content}\" is wider than its panel.");
                var text = button.Content as string;
                Assert.True(text == null || NaturalWidth(new TextBlock { Text = text, FontSize = button.FontSize, FontFamily = button.FontFamily }) <= button.ActualWidth, $"[{language}] the {what} button \"{text}\" is clipped.");
            }
        }

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void Runner_messages_wrap_inside_the_window(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            w.ActSleep.IsChecked = true;
            LayOut(w);
            double client = w.Width - w.BorderThickness.Left - w.BorderThickness.Right;
            foreach (string key in new[] { "NewerBuildWaitsUnsaved", "MsgNotSaved", "ElevatedRunning", "ErrRunnerStart", "ErrRunnerStop", "MsgRunnerGone" })
            {
                w.ShowError(key, null, false);
                LayOut(w);
                Assert.True(w.MessageText.ActualWidth <= client, $"[{language}] {key} is wider than the window.");
            }
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_close_question_keeps_its_button_on_one_line(string language) => Sta.Run(() =>
        {
            var w = Make(language);
            w.CloseConfirm.Visibility = Visibility.Visible;
            w.CloseTitle.Text = Loc.I["ActSleep"];
            // A date further out than tomorrow, as a schedule days ahead shows it.
            var target = new System.DateTime(2026, 12, 8, 17, 40, 0);
            w.CloseWhen.Text = Loc.I.F("SummaryAt", Loc.I.DateText(target), Loc.I.TimeText(target));
            var longest = new TimeSpan(6, 23, 59, 59);
            w.CloseDays.Text = Loc.I.ClockDayCount(longest);
            w.CloseDays.Visibility = Visibility.Visible;
            w.CloseClock.Text = Loc.I.ClockTime(longest);
            w.CloseClock.FontSize = 16;
            LayOut(w);

            var quit = Assert.IsType<TextBlock>(w.CloseQuitButton.Content);
            Assert.True(OnOneLine(quit), $"[{language}] \"{quit.Text}\" wraps at {quit.ActualWidth:F1} px.");
            Assert.True(OnOneLine(w.CloseTitle), $"[{language}] \"{w.CloseTitle.Text}\" wraps beside the countdown.");
            Assert.True(OnOneLine(w.CloseWhen), $"[{language}] \"{w.CloseWhen.Text}\" wraps beside the countdown.");
            var panel = (FrameworkElement)w.CloseDontAsk.Parent;
            Assert.True(NaturalWidth(w.CloseDontAsk) <= panel.ActualWidth, $"[{language}] the box is wider than the dialog.");
            Assert.True(w.CloseClock.ActualWidth > 0, $"[{language}] the countdown has no room.");
        });

        [Theory]
        [MemberData(nameof(AllLanguages))]
        public void The_close_question_timer_row_and_quit_button_fit(string language) => Sta.Run(() =>
        {
            foreach (bool days in new[] { false, true })
                foreach (bool timerOn in new[] { true, false })
                {
                    var w = Make(language);
                    w.CloseConfirm.Visibility = Visibility.Visible;
                    w.CloseTitle.Text = Loc.I["ActSleep"];
                    var target = new System.DateTime(2026, 12, 8, 17, 40, 0);
                    w.CloseWhen.Text = Loc.I.F("SummaryAt", Loc.I.DateText(target), Loc.I.TimeText(target));
                    var left = days ? new TimeSpan(6, 23, 59, 59) : new TimeSpan(5, 59, 59);
                    w.CloseDays.Text = days ? Loc.I.ClockDayCount(left) : "";
                    w.CloseDays.Visibility = days ? Visibility.Visible : Visibility.Collapsed;
                    w.CloseClock.Text = Loc.I.ClockTime(left);
                    w.CloseClock.FontSize = days ? 16 : 22;
                    w.CloseTimerToggle.IsChecked = timerOn;
                    LayOut(w);
                    string where = $"[{language}, days {days}, timer {(timerOn ? "on" : "off")}]";

                    var panel = (FrameworkElement)w.CloseTimerToggle.Parent;
                    Assert.True(OnOneLine(w.CloseTimerLabel), $"{where} \"{w.CloseTimerLabel.Text}\" wraps.");
                    Assert.True(NaturalWidth(w.CloseTimerLabel) + w.CloseTimerLabel.Margin.Right + w.CloseTimerToggle.ActualWidth <= panel.ActualWidth + 0.5,
                        $"{where} the timer row is wider than the dialog.");
                    Assert.True(w.CloseTimerToggle.ActualWidth > 0 && w.CloseTimerToggle.ActualHeight > 0, $"{where} the switch has no room.");

                    var quit = Assert.IsType<TextBlock>(w.CloseQuitButton.Content);
                    Assert.True(OnOneLine(quit), $"{where} \"{quit.Text}\" wraps at {quit.ActualWidth:F1} px.");
                    Assert.True(NaturalWidth(quit) <= w.CloseQuitButton.ActualWidth - w.CloseQuitButton.Padding.Left - w.CloseQuitButton.Padding.Right,
                        $"{where} the button \"{quit.Text}\" is clipped.");
                    Assert.True(OnOneLine(w.CloseHeading), $"{where} the heading \"{w.CloseHeading.Text}\" wraps.");
                    Assert.True(OnOneLine(w.CloseTitle), $"{where} \"{w.CloseTitle.Text}\" wraps beside the countdown.");
                    Assert.True(OnOneLine(w.CloseWhen), $"{where} \"{w.CloseWhen.Text}\" wraps beside the countdown.");
                }
        });
    }
}
