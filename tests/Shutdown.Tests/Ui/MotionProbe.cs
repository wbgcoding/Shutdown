using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Shutdown.Tests
{
    /// <summary>
    /// Records the boxes of the window and its elements on every drawn frame while something opens, closes or changes.
    /// Phases: "open", "close" (brings the start back), "interrupt" (open and close quickly), anything else ends freely.
    /// </summary>
    internal sealed class MotionProbe
    {
        private const double RestMs = 250;
        private const double MaxMs = 3000;

        private readonly Window _window;
        private readonly string _surface;
        private readonly string _trigger;
        private readonly bool _restores;
        private readonly ConditionalWeakTable<DependencyObject, string> _keys = new();
        private readonly Dictionary<string, object> _elements = new();
        private readonly List<object> _phases = new();
        private int _next;

        /// <summary>The reason an element may go there and back, or null; it leaves out everything inside it too.</summary>
        public Func<FrameworkElement, string> Intended { get; set; } = _ => null;

        private static string Json(object value) => new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(value);

        public MotionProbe(Window window, string surface, string trigger, bool restores = true)
        {
            _window = window;
            _surface = surface;
            _trigger = trigger;
            _restores = restores;
        }

        public async Task<MotionProbe> Phase(string name, Func<Task> act)
        {
            var frames = new List<object>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var lastRender = TimeSpan.MinValue;
            var lastBoxes = "";
            double lastChange = 0;

            void OnFrame(object sender, EventArgs e)
            {
                // WPF may raise the event several times for one frame
                var render = ((RenderingEventArgs)e).RenderingTime;
                if (render == lastRender) return;
                lastRender = render;
                var boxes = Snapshot();
                var now = clock.Elapsed.TotalMilliseconds;
                var text = Json(boxes);
                if (text != lastBoxes) { lastBoxes = text; lastChange = now; }
                frames.Add(new { t = Math.Round(now, 1), boxes });
            }

            CompositionTarget.Rendering += OnFrame;
            try
            {
                while (frames.Count < 2) await Task.Delay(10);
                await act();
                var from = clock.Elapsed.TotalMilliseconds;
                await Task.Delay(120);
                while (clock.Elapsed.TotalMilliseconds - lastChange < RestMs && clock.Elapsed.TotalMilliseconds - from < MaxMs)
                    await Task.Delay(30);
            }
            finally
            {
                CompositionTarget.Rendering -= OnFrame;
            }
            _phases.Add(new { name, frames });
            return this;
        }

        public Task<MotionProbe> Phase(string name, Action act) => Phase(name, () => { act(); return Task.CompletedTask; });

        public string Save(string dir)
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{_surface}-{_trigger}-{_window.ActualWidth:0}x{_window.ActualHeight:0}.frames.json".Replace(' ', '_'));
            File.WriteAllText(file, Json(new
            {
                surface = _surface,
                size = $"{_window.ActualWidth:0}x{_window.ActualHeight:0}",
                trigger = _trigger,
                restores = _restores,
                elements = _elements,
                phases = _phases,
            }));
            return file;
        }

        private Dictionary<string, double[]> Snapshot()
        {
            var boxes = new Dictionary<string, double[]>();
            var dpi = VisualTreeHelper.GetDpi(_window);
            GetWindowRect(new WindowInteropHelper(_window).Handle, out var r);
            boxes["window"] = new[] { r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY, (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY };
            _elements["window"] = new { name = "window", parent = "" };
            // popups, menus and tooltips live in their own native windows
            foreach (PresentationSource source in PresentationSource.CurrentSources)
            {
                if (source.RootVisual is not FrameworkElement root || !root.IsVisible) continue;
                if (root != _window && Window.GetWindow(root) is { } owner && owner != _window) continue;
                var offset = root == _window ? new Point() : _window.PointFromScreen(root.PointToScreen(new Point()));
                Walk(root, root, offset, "window", boxes);
            }
            return boxes;
        }

        private void Walk(DependencyObject node, Visual root, Point offset, string parent, Dictionary<string, double[]> boxes)
        {
            var me = parent;
            if (node is UIElement { IsVisible: false }) return;
            if (node is FrameworkElement el && el.RenderSize.Width > 0 && el.RenderSize.Height > 0)
            {
                me = _keys.GetValue(el, _ => "e" + _next++);
                var b = el.TransformToAncestor(root).TransformBounds(new Rect(el.RenderSize));
                boxes[me] = new[] { Math.Round(b.X + offset.X, 1), Math.Round(b.Y + offset.Y, 1), Math.Round(b.Width, 1), Math.Round(b.Height, 1) };
                if (!_elements.ContainsKey(me))
                {
                    var status = AutomationProperties.GetItemStatus(el);
                    var ok = status.StartsWith("motion-ok", StringComparison.Ordinal) ? status
                        : Intended(el) is { } reason ? reason
                        : el is ProgressBar { IsIndeterminate: true } ? "endless animation" : "";
                    _elements[me] = new { name = Label(el), parent, interactive = el is ButtonBase or TextBoxBase or Selector or MenuItem, ok };
                }
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i), root, offset, me, boxes);
        }

        private static string Label(FrameworkElement el)
        {
            var id = el.Name.Length > 0 ? el.Name : AutomationProperties.GetAutomationId(el);
            var text = el is TextBlock t ? t.Text : (el as ContentControl)?.Content as string ?? "";
            return el.GetType().Name + (id.Length > 0 ? "#" + id : "") + (text.Length > 0 ? $" \"{text.Substring(0, Math.Min(40, text.Length))}\"" : "");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    }
}
