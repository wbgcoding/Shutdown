using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class RunnerNoticeTests : IDisposable
    {
        sealed class FakeToast : IToast
        {
            public readonly List<string> Calls = new List<string>();
            public string Title, Body;
            public IReadOnlyList<ToastButton> Buttons;
            public Action<string> Press;
            public Action WhileShowing;
            public void Show(string title, string body, IReadOnlyList<ToastButton> buttons, Action<string> onActivated)
            {
                Calls.Add("show");
                WhileShowing?.Invoke();
                Title = title; Body = body; Buttons = buttons; Press = onActivated;
            }
            public void Hide() => Calls.Add("hide");
        }

        readonly string _dir = Path.Combine(Path.GetTempPath(), "ShutdownNotice-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

        static readonly DateTime Now = new DateTime(2026, 12, 7, 12, 0, 0);

        static StoredSchedule Schedule(PowerAction action, TimeSpan due)
        {
            var settings = new Settings();
            StoredSchedule.Store(settings, action, due, "boot:1");
            return StoredSchedule.Read(settings, () => "boot:1");
        }

        sealed class Rig
        {
            public readonly FakeToast Toast = new FakeToast();
            public StoredSchedule Pending = Schedule(PowerAction.Sleep, TimeSpan.FromHours(10) + TimeSpan.FromMinutes(30));
            public int Cancels, Opens;
            public StoredSchedule CancelledWith;
            public bool CancelResult = true;
            public bool OpenFails;
            public DateTime Clock = Now;
            public Action WhileReadingTexts;
            public readonly List<string> Log = new List<string>();
            public RunnerNotice Notice;

            public Rig()
            {
                Notice = new RunnerNotice(Toast, () => Pending, () => TimeSpan.FromHours(10), () => Clock,
                    (s, target, now) =>
                    {
                        WhileReadingTexts?.Invoke();
                        return new NoticeTexts { Title = "T", Body = s.Action + "|" + target.ToString("HH:mm"), CancelLabel = "C", OpenLabel = "O" };
                    },
                    s => { Cancels++; CancelledWith = s; return CancelResult; },
                    () => { Opens++; if (OpenFails) throw new InvalidOperationException("no exe"); },
                    Log.Add);
            }
        }

        [Fact]
        public void A_killed_window_shows_one_notification_with_both_buttons_and_the_due_time()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            Assert.Equal(new[] { "show" }, rig.Toast.Calls);
            Assert.Equal("T", rig.Toast.Title);
            Assert.Equal("Sleep|12:30", rig.Toast.Body);
            Assert.Equal(new[] { "C", "O" }, rig.Toast.Buttons.Select(b => b.Label));
            Assert.Equal(new[] { "cancel", "open" }, rig.Toast.Buttons.Select(b => b.Argument));
        }

        // Stop comes from the run's own thread and gives up waiting for the notification.
        static void StopElsewhere(Rig rig)
        {
            var stop = new Thread(rig.Notice.Stop);
            stop.Start();
            stop.Join();
        }

        [Fact]
        public void A_run_that_ends_while_the_texts_are_read_shows_nothing()
        {
            var rig = new Rig();
            rig.WhileReadingTexts = () => StopElsewhere(rig);
            rig.Notice.WindowKilled();
            Assert.Empty(rig.Toast.Calls);
            Assert.Empty(rig.Log);
        }

        [Fact]
        public void A_run_that_ends_while_the_notification_comes_up_takes_it_down_again()
        {
            var rig = new Rig();
            rig.Toast.WhileShowing = () => StopElsewhere(rig);
            rig.Notice.WindowKilled();
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
            Assert.Empty(rig.Log);
        }

        [Fact]
        public void The_due_time_is_right_across_a_clock_change()
        {
            var zone = TimeZoneInfo.Local;
            var day = new DateTime(2026, 1, 1, 12, 0, 0);
            while (day.Year == 2026 && zone.GetUtcOffset(day) == zone.GetUtcOffset(day.AddDays(2))) day = day.AddDays(1);
            if (day.Year != 2026) return; // no clock change in this zone, nothing to get wrong

            var rig = new Rig { Clock = day, Pending = Schedule(PowerAction.Sleep, TimeSpan.FromHours(10 + 48)) };
            rig.Notice.WindowKilled();

            DateTime expected = day.ToUniversalTime().AddHours(48).ToLocalTime();
            Assert.Equal("Sleep|" + expected.ToString("HH:mm"), rig.Toast.Body);
        }

        [Fact]
        public void Nothing_pending_shows_nothing()
        {
            var rig = new Rig { Pending = null };
            rig.Notice.WindowKilled();
            Assert.Empty(rig.Toast.Calls);
        }

        [Fact]
        public void A_window_that_is_back_takes_the_notification_away_once()
        {
            var rig = new Rig();
            rig.Notice.WindowPresent();
            Assert.Empty(rig.Toast.Calls);
            rig.Notice.WindowKilled();
            rig.Notice.WindowPresent();
            rig.Notice.WindowPresent();
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void The_cancel_button_ends_the_timer_and_hides_the_notification()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            rig.Toast.Press("cancel");
            Assert.Equal(1, rig.Cancels);
            Assert.Equal(0, rig.Opens);
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void A_cancel_that_fails_is_logged_and_shows_the_notification_again()
        {
            var rig = new Rig { CancelResult = false };
            rig.Notice.WindowKilled();
            rig.Toast.Press("cancel");
            Assert.Contains(rig.Log, l => l.Contains("could not be cancelled"));
            Assert.Equal(new[] { "show", "hide", "show" }, rig.Toast.Calls);
            // The second try works like the first.
            rig.CancelResult = true;
            rig.Toast.Press("cancel");
            Assert.Equal(new[] { "show", "hide", "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void A_cancel_that_fails_after_the_schedule_ended_shows_nothing_again()
        {
            var rig = new Rig { CancelResult = false };
            rig.Notice.WindowKilled();
            rig.Pending = null;
            rig.Toast.Press("cancel");
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void The_open_button_starts_the_window_and_hides_the_notification()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            rig.Toast.Press("open");
            Assert.Equal(1, rig.Opens);
            Assert.Equal(0, rig.Cancels);
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void A_window_that_cannot_be_started_is_logged_not_thrown()
        {
            var rig = new Rig { OpenFails = true };
            rig.Notice.WindowKilled();
            rig.Toast.Press("open");
            Assert.Contains(rig.Log, l => l.Contains("no exe"));
        }

        [Fact]
        public void An_unknown_button_does_nothing()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            rig.Toast.Press("other");
            Assert.Equal(0, rig.Cancels + rig.Opens);
        }

        [Fact]
        public void Stop_hides_the_notification_and_no_later_kill_shows_one()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            rig.Notice.Stop();
            rig.Notice.WindowKilled();
            Assert.Equal(new[] { "show", "hide" }, rig.Toast.Calls);
        }

        [Fact]
        public void A_second_kill_after_the_window_came_back_shows_a_new_notification()
        {
            var rig = new Rig();
            rig.Notice.WindowKilled();
            rig.Notice.WindowPresent();
            rig.Notice.WindowKilled();
            Assert.Equal(new[] { "show", "hide", "show" }, rig.Toast.Calls);
        }

        sealed class HangingToast : IToast
        {
            public readonly ManualResetEvent InShow = new ManualResetEvent(false);
            public readonly ManualResetEvent Release = new ManualResetEvent(false);
            public int Hides;
            public void Show(string title, string body, IReadOnlyList<ToastButton> buttons, Action<string> onActivated)
            {
                InShow.Set();
                Release.WaitOne();
            }
            public void Hide() => Hides++;
        }

        [Fact]
        public void Stop_does_not_wait_for_a_notification_that_hangs_in_show()
        {
            var toast = new HangingToast();
            var notice = new RunnerNotice(toast, () => Schedule(PowerAction.Sleep, TimeSpan.FromHours(11)), () => TimeSpan.FromHours(10),
                () => Now, (s, target, now) => new NoticeTexts { Title = "T", Body = "B", CancelLabel = "C", OpenLabel = "O" },
                s => true, () => { }, l => { });
            var watch = new Thread(notice.WindowKilled) { IsBackground = true };
            watch.Start();
            try
            {
                Assert.True(toast.InShow.WaitOne(TimeSpan.FromSeconds(10)));
                var stopper = new Thread(notice.Stop) { IsBackground = true };
                stopper.Start();
                Assert.True(stopper.Join(TimeSpan.FromSeconds(10)), "Stop waited for the hanging Show");
                Assert.Equal(0, toast.Hides);
            }
            finally
            {
                toast.Release.Set();
                Assert.True(watch.Join(TimeSpan.FromSeconds(10)));
            }
        }

        // ClearStored: the runner's own write after the notification's cancel.

        SettingsStore Store() => new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));

        [Fact]
        public void Clearing_drops_only_the_pending_fields_of_a_fresh_read()
        {
            var first = Store();
            var saved = new Settings { Hours = 3, Minutes = 20, Theme = "dark" };
            StoredSchedule.Store(saved, PowerAction.Sleep, TimeSpan.FromHours(11), "boot:1");
            Assert.True(first.Save(saved));
            var expected = StoredSchedule.Read(saved, () => "boot:1");

            // The window changes other settings after the runner started; they must survive.
            var later = Store().Load();
            later.Minutes = 45;
            Assert.True(Store().Save(later));

            Assert.True(RunnerEntry.ClearStored(Store, () => "boot:1", expected));
            var after = Store().Load();
            Assert.Null(after.PendingAction);
            Assert.Null(after.PendingDue);
            Assert.Null(after.PendingBoot);
            Assert.Equal(45, after.Minutes);
            Assert.Equal(3, after.Hours);
            Assert.Equal("dark", after.Theme);
        }

        [Fact]
        public void Clearing_leaves_a_replaced_or_missing_schedule_alone()
        {
            var saved = new Settings();
            StoredSchedule.Store(saved, PowerAction.Sleep, TimeSpan.FromHours(11), "boot:1");
            Assert.True(Store().Save(saved));
            var other = Schedule(PowerAction.Sleep, TimeSpan.FromHours(12));
            Assert.False(RunnerEntry.ClearStored(Store, () => "boot:1", other));
            Assert.NotNull(Store().Load().PendingAction);

            var cleared = Store().Load();
            cleared.ClearPending();
            Assert.True(Store().Save(cleared));
            Assert.False(RunnerEntry.ClearStored(Store, () => "boot:1", Schedule(PowerAction.Sleep, TimeSpan.FromHours(11))));
        }

        [Fact]
        public void Clearing_tries_again_while_the_file_is_held_open()
        {
            var saved = new Settings();
            StoredSchedule.Store(saved, PowerAction.Sleep, TimeSpan.FromHours(11), "boot:1");
            Assert.True(Store().Save(saved));
            // As a virus scanner or backup does: readable, but not to be replaced until it lets go.
            var held = new FileStream(Path.Combine(_dir, SettingsStore.FileName), FileMode.Open, FileAccess.Read, FileShare.Read);
            int opens = 0;
            try
            {
                Assert.True(RunnerEntry.ClearStored(() => { if (++opens == 2) held.Dispose(); return Store(); },
                    () => "boot:1", StoredSchedule.Read(saved, () => "boot:1")));
            }
            finally { held.Dispose(); }
            Assert.Null(Store().Load().PendingAction);
        }

        [Fact]
        public void Clearing_gives_up_on_a_file_that_stays_held_open()
        {
            var saved = new Settings();
            StoredSchedule.Store(saved, PowerAction.Sleep, TimeSpan.FromHours(11), "boot:1");
            Assert.True(Store().Save(saved));
            int opens = 0;
            using (new FileStream(Path.Combine(_dir, SettingsStore.FileName), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.False(RunnerEntry.ClearStored(() => { opens++; return Store(); },
                    () => "boot:1", StoredSchedule.Read(saved, () => "boot:1")));
            Assert.Equal(3, opens);
            Assert.NotNull(Store().Load().PendingAction);
        }

        [Fact]
        public void Clearing_reports_a_save_that_did_not_happen()
        {
            var saved = new Settings();
            StoredSchedule.Store(saved, PowerAction.Sleep, TimeSpan.FromHours(11), "boot:1");
            Assert.True(Store().Save(saved));
            // A settings file of a newer version is kept as it is: nothing is written, so nothing is cancelled.
            string path = Path.Combine(_dir, SettingsStore.FileName);
            string newer = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(path), "\"Version\"\\s*:\\s*\\d+", "\"Version\": 99");
            Assert.Contains("\"Version\": 99", newer);
            File.WriteAllText(path, newer);
            Assert.False(RunnerEntry.ClearStored(Store, () => "boot:1", StoredSchedule.Read(saved, () => "boot:1")));
            Assert.Equal(newer, File.ReadAllText(path));
        }
    }
}
