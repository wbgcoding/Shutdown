using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Integration")]
    public class BootInfoTests
    {
        [Fact]
        public void Marker_is_read_and_stable_within_one_boot()
        {
            // ReadMarker remembers its first answer, so only real searches can tell whether the event log answers alike.
            string a = BootInfo.Search(), b = BootInfo.Search();
            Assert.StartsWith("boot:", a);
            Assert.Equal(a, b);
            Assert.Equal(a, BootInfo.ReadMarker());
        }
    }
}
