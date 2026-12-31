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

        static readonly Stopwatch Watch = new Stopwatch();
        static double _last, _longest;

        /// <summary>Forgets the gaps so far. Called once the window stands: opening it always takes longer than a frame.</summary>
        internal static void Restart()
        {
            Watch.Restart();
            _last = _longest = 0;
        }

        /// <summary>Runs a case whose set-up is not measured.</summary>
        internal static void Retry<T>(Func<T> prepare, Action<T> attempt) => Retry(() =>
        {
            var state = prepare();
            Restart();
            attempt(state);
        });

        /// <summary>
        /// Runs a case on the window's thread. It is repeated only when it failed and no frame was drawn for longer
        /// than <see cref="Limit"/> since the last <see cref="Restart"/>; after three such runs it fails.
        /// </summary>
        internal static void Retry(Action attempt)
        {
            for (int run = 1; ; run++)
            {
                Restart();
                CompositionTarget.Rendering += Frame;
                try
                {
                    attempt();
                    return;
                }
                catch (XunitException ex)
                {
                    Frame(null, null);
                    if (_longest <= Limit) throw;
                    if (run == Runs)
                        throw new XunitException($"no run of {Runs} could be judged: frames stood still for {_longest:0} ms " +
                            $"(limit {Limit:0} ms) in the last one, which failed with: {ex.Message}");
                }
                finally { CompositionTarget.Rendering -= Frame; }
            }
        }

        static void Frame(object sender, EventArgs e)
        {
            double now = Watch.Elapsed.TotalMilliseconds;
            _longest = Math.Max(_longest, now - _last);
            _last = now;
        }
    }
}
