using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// Records every surface that opens, closes or switches, frame by frame, plus pictures on the way. It only runs with
    /// SHUTDOWN_MOTION_DIR set to a folder for the recordings; motion-check judges them.
    /// </summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class MotionRecording
    {
        static readonly DateTime Now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Local);
        static readonly DateTime Boot = new DateTime(2026, 10, 16, 7, 0, 0, DateTimeKind.Local).ToUniversalTime();

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

        static void Toggle(ToggleButton b) => ((IToggleProvider)new ToggleButtonAutomationPeer(b)).Toggle();

        static void Picture(FrameworkElement root, string file)
        {
            var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file)) png.Save(stream);
        }

        // What goes a few pixels there and back on purpose.
        static string Intended(MainWindow w, string surface, FrameworkElement el) =>
            el == w.ModeArea.Child ? "the new view fades in from just below its place"
            : el == w.StartLabel || el == w.StartGhostA || el == w.StartGhostB ? "the words roll over inside the button, which stands still"
            : el == w.CopyCheck ? "the check mark pops up around its centre and settles like a spring"
            : el == w.PendingCard && surface == "card-and-mode" ? "the card rises while the rows above it take 4 px more"
            : el.Name == "Knob" ? "the knob stretches on its way and settles like a spring"
            : null;

        static async Task Record(string dir, bool animate)
        {
            Loc.I.Apply("en");
            MainWindow.Uptime = () => Now.ToUniversalTime() - Boot;
            MainWindow.BootMarker = () => "boot:7";
            string data = Path.Combine(dir, "data");
            Directory.CreateDirectory(data);
            var w = new MainWindow(new SettingsStore(Path.Combine(data, SettingsStore.FileName)), new Settings(),
                new FakeRunner(), new FakeRunnerControl(), () => Now) { ShowActivated = false };
            Motion.Animations = true;
            Motion.SystemAllows = () => animate;
            OffScreen.Show(w);
            await Task.Delay(700);
            var root = (FrameworkElement)w.Content;

            async Task Shots(string name, Action act, params int[] at)
            {
                act();
                int before = 0;
                foreach (int ms in at)
                {
                    await Task.Delay(ms - before);
                    before = ms;
                    Picture(root, Path.Combine(dir, $"{name}-{ms}.png"));
                }
            }

            async Task Pair(string surface, Action open, Action close)
            {
                var probe = new MotionProbe(w, surface, animate ? "full" : "reduced") { Intended = el => Intended(w, surface, el) };
                await probe.Phase("open", open);
                await probe.Phase("close", close);
                await probe.Phase("interrupt", async () => { open(); await Task.Delay(90); close(); });
                probe.Save(dir);
                if (!animate) return;
                await Shots(surface + "-open", open, 50, 110, 600);
                await Shots(surface + "-close", close, 50, 110, 600);
            }

            async Task Change(string surface, Action change)
            {
                var probe = new MotionProbe(w, surface, animate ? "full" : "reduced", restores: false) { Intended = el => Intended(w, surface, el) };
                await probe.Phase("change", change);
                probe.Save(dir);
            }

            await Pair("timer-card", () => Click(w.StartButton), () => Click(w.AbortButton));
            await Pair("message", () => w.ShowError("ErrStart", "file not found", true), () => Click(w.DismissButton));
            await Pair("mode", () => w.ModeAt.IsChecked = true, () => w.ModeCountdown.IsChecked = true);
            await Pair("press", () => Effects.SetPressed(w.StartButton, true), () => Effects.SetPressed(w.StartButton, false));
            await Pair("preset", () => Toggle(w.Chips.Children.OfType<ToggleButton>().First()),
                () => Toggle(w.Chips.Children.OfType<ToggleButton>().ElementAt(2)));
            await Pair("action", () => w.ActRestart.IsChecked = true, () => w.ActShutdown.IsChecked = true);
            await Shots("start-label", () => w.ActSleep.IsChecked = true, 40, 70, 100, 400);
            w.ActShutdown.IsChecked = true;
            await Task.Delay(600);
            await Pair("card-and-mode", () => { Click(w.StartButton); w.ModeAt.IsChecked = true; },
                () => { Click(w.AbortButton); w.ModeCountdown.IsChecked = true; });

            w.ShowError("ErrStart", "file not found", true);
            await Task.Delay(600);
            await Change("copied", w.ShowCopied);
            await Shots("copied", w.ShowCopied, 60, 400);
            Click(w.DismissButton);
            await Task.Delay(600);

            Click(w.StartButton);
            await Task.Delay(600);
            await Change("extend", () => Click(w.Extend15Button));
            await Shots("extend", () => Click(w.Extend15Button), 40, 80, 400);
            await Pair("close-question", () => w.Close(), () => Click(w.CloseBackButton));
            // The first bit of the way lies over the title bar.
            await Shots("close-question-early", () => w.Close(), 15, 30);
            await Task.Delay(400);
            await Pair("switch", () => w.CloseTimerToggle.IsChecked = false, () => w.CloseTimerToggle.IsChecked = true);
            await Pair("check", () => w.CloseDontAsk.IsChecked = true, () => w.CloseDontAsk.IsChecked = false);
            Click(w.CloseBackButton);
            w.CloseWithoutAsking();
        }

        [Fact]
        public void Record_every_surface()
        {
            string dir = Environment.GetEnvironmentVariable("SHUTDOWN_MOTION_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            foreach (bool animate in new[] { true, false })
            {
                Exception failure = null;
                Sta.Run(() =>
                {
                    var frame = new DispatcherFrame();
                    bool animations = Motion.Animations;
                    var allows = Motion.SystemAllows;
                    Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
                    {
                        try { await Record(Path.Combine(dir, animate ? "full" : "reduced"), animate); }
                        catch (Exception ex) { failure = ex; }
                        finally
                        {
                            Motion.Animations = animations;
                            Motion.SystemAllows = allows;
                            TestEnvironment.RestoreWindowSeams();
                            frame.Continue = false;
                        }
                    }));
                    Dispatcher.PushFrame(frame);
                });
                if (failure != null) throw new InvalidOperationException("recording failed", failure);
            }
        }
    }
}
