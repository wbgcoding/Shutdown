using System.IO;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    // Changes that move a pending Windows timer in one call instead of aborting it first.
    public partial class WindowTests
    {
        MainWindow MakeWithOverride(FakeOverrideRunner runner, Settings s)
        {
            s.ConfirmClose = false;
            Loc.I.Apply("en");
            MainWindow.Uptime = () => UptimeNow;
            MainWindow.BootMarker = () => _marker;
            _store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
            var w = new MainWindow(_store, s, runner, _control, () => _now);
            _windows.Add(w);
            return w;
        }

        [Fact]
        public void A_new_start_in_the_last_minute_stops_staying_on_top() => Sta.Run(() =>
        {
            var previousFlash = MainWindow.Flash;
            MainWindow.Flash = _ => { };
            try
            {
                var runner = new FakeOverrideRunner();
                var w = MakeWithOverride(runner, new Settings { Hours = 0, Minutes = 2 });
                Click(w.StartButton);
                var due = _now.AddMinutes(2);
                _now = due.AddSeconds(-30);
                w.OnTick();
                Assert.True(w.Topmost);

                w.DurHours.Value = 2;
                Click(w.StartButton);

                Assert.StartsWith("Shutdown ", Assert.Single(runner.Overrides));
                Assert.False(w.Topmost);
                w.OnTick();
                Assert.False(w.Topmost);
            }
            finally { MainWindow.Flash = previousFlash; }
        });
    }
}
