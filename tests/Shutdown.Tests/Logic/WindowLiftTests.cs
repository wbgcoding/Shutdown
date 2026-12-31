using System.Windows;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class WindowLiftTests
    {
        // A work area of 1000 x 750 that starts 50 below the screen top; the window is 200 wide.
        static readonly Rect Area = new Rect(0, 50, 1000, 750);

        static double? Target(double left, double top, double height, double home, double current, bool settled) =>
            WindowLift.TryTarget(Area, new Rect(left, top, 200, height), home, current, settled, out double target)
                ? target : (double?)null;

        [Theory]
        // Room enough: it stays. Too tall for where it is: up as far as it must, never above the work area.
        [InlineData(300, 300, null)]
        [InlineData(500, 300, null)]
        [InlineData(600, 300, 500.0)]
        [InlineData(600, 750, 50.0)]
        [InlineData(600, 900, 50.0)]
        // Less than half a unit is not worth a move.
        [InlineData(500, 300.49, null)]
        [InlineData(500, 300.5, 499.5)]
        public void A_window_goes_up_only_as_far_as_its_height_asks(double top, double height, double? expected)
        {
            Assert.Equal(expected, Target(100, top, height, top, top, true));
        }

        [Theory]
        // Back down to where the user had it, once its content has stopped sliding.
        [InlineData(600, 500, true, 600.0)]
        [InlineData(600, 500, false, null)]
        [InlineData(400, 500, false, 400.0)]
        [InlineData(400, 500, true, 400.0)]
        public void A_window_that_still_slides_only_goes_up(double home, double current, bool settled, double? expected)
        {
            Assert.Equal(expected, Target(100, 500, 100, home, current, settled));
        }

        [Theory]
        // The middle of the window decides which monitor it is on.
        [InlineData(-101, 600, null)]
        [InlineData(-100, 600, 500.0)]
        [InlineData(899, 600, 500.0)]
        [InlineData(900, 600, null)]
        // Above and below the work area it stays alone too.
        [InlineData(100, 49, null)]
        [InlineData(100, 799, 500.0)]
        [InlineData(100, 800, null)]
        public void A_window_on_another_monitor_is_left_alone(double left, double top, double? expected)
        {
            Assert.Equal(expected, Target(left, top, 300, top, top, true));
        }

        [Fact]
        public void A_window_at_the_top_edge_of_the_work_area_belongs_to_it()
        {
            Assert.Equal(100.0, Target(100, 50, 300, 100, 50, true));
        }
    }
}
