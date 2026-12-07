using System;
using System.Reflection;
using Shutdown.Ui;
using Xunit;
using Forms = System.Windows.Forms;

namespace Shutdown.Tests
{
    /// <summary>The notification-area icon: what a click on it does (the icon itself is never shown here).</summary>
    [Collection("window")]
    [Trait("Layer", "Ui")]
    public class TrayIconTests
    {
        static void Click(TrayIcon icon, Forms.MouseButtons button) =>
            typeof(TrayIcon).GetMethod("OnMouseClick", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(icon, new object[] { null, new Forms.MouseEventArgs(button, 1, 0, 0, 0) });

        [Fact]
        public void A_left_click_restores_the_window_and_the_other_buttons_do_not() => Sta.Run(() =>
        {
            int restored = 0;
            using (var icon = new TrayIcon(() => restored++, () => null))
            {
                Click(icon, Forms.MouseButtons.Middle);
                Assert.Equal(0, restored);
                Click(icon, Forms.MouseButtons.Left);
                Assert.Equal(1, restored);
            }
        });
    }
}
