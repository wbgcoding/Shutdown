using System;
using System.Diagnostics;
using System.Windows.Media;
using Xunit.Sdk;

namespace Shutdown.Tests
{
    /// <summary>
    /// A busy PC can keep the window from drawing for longer than a short movement lasts. A case that wants to see the
    /// movement on its way then fails with nothing wrong in the app: such a run proves nothing and is done again.
    /// </summary>
    static class FrameGaps
    {
        /// <summary>The longest wait between two frames a run may be judged with: three frames at 60 per second.</summary>
        internal const double Limit = 50;

        const int Runs = 3;

        /// <summary>
        /// Runs a case on the window's thread. It is repeated only when it failed and no frame was drawn for longer
        /// than <see cref="Limit"/> meanwhile; after three such runs it fails.
        /// </summary>
        /// <param name="prepare">Sets up a run; what it takes is not measured.</param>
        /// <param name="attempt">The case itself.</param>
        internal static void Retry<T>(Func<T> prepare, Action<T> attempt)
        {
            for (int run = 1; ; run++)
            {
                var state = prepare();
                var watch = Stopwatch.StartNew();
                double last = 0, longest = 0;
                void Frame(object s, EventArgs e)
                {
                    double now = watch.Elapsed.TotalMilliseconds;
                    longest = Math.Max(longest, now - last);
                    last = now;
                }
                CompositionTarget.Rendering += Frame;
                try
                {
                    attempt(state);
                    return;
                }
                catch (XunitException ex)
                {
                    Frame(null, null);
                    if (longest <= Limit) throw;
                    if (run == Runs)
                        throw new XunitException($"no run of {Runs} could be judged: frames stood still for {longest:0} ms " +
                            $"(limit {Limit:0} ms) in the last one, which failed with: {ex.Message}");
                }
                finally { CompositionTarget.Rendering -= Frame; }
            }
        }
    }
}
