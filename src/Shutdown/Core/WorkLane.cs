using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Shutdown.Core
{
    /// <summary>
    /// Runs one piece of work after the other whose slow calls (<see cref="Slow{T}"/>) leave the window's thread, while
    /// everything between them stays on it. Whoever needs the result right now calls <see cref="Finish"/>, which does
    /// the rest on the spot instead of waiting for the message loop.
    /// </summary>
    internal sealed class WorkLane : SynchronizationContext
    {
        /// <summary>Set by the test suite: slow calls run in place, so a click has its whole effect at once.</summary>
        internal static bool Inline { get; set; }

        readonly Dispatcher _dispatcher;
        readonly Queue<Action> _steps = new Queue<Action>();
        Task _running;
        Func<Task> _waiting;

        internal WorkLane(Dispatcher dispatcher) => _dispatcher = dispatcher;

        /// <summary>Work has started and is not over.</summary>
        internal bool IsBusy { get; private set; }

        /// <summary>Newer work waits for the running one to end.</summary>
        internal bool HasWaiting => _waiting != null;

        /// <summary>Makes a call that may take a while off the window's thread.</summary>
        internal static Task<T> Slow<T>(Func<T> call) => Inline ? Task.FromResult(call()) : Task.Run(call);

        /// <summary>
        /// Starts the work, or lets it wait for the running one. Only the newest waits: each piece of work sets the
        /// whole state anew, so one that never started has nothing left to say.
        /// </summary>
        internal void Run(Func<Task> work)
        {
            if (IsBusy) { _waiting = work; return; }
            Begin(work);
        }

        /// <summary>Returns once nothing is running or waiting any more.</summary>
        internal void Finish()
        {
            while (IsBusy)
            {
                Action step;
                lock (_steps)
                {
                    while (_steps.Count == 0) Monitor.Wait(_steps);
                    step = _steps.Dequeue();
                }
                Do(step);
            }
        }

        void Begin(Func<Task> work)
        {
            IsBusy = true;
            Do(() => _running = work());
        }

        // One step on the window's thread; what it awaits comes back to this lane.
        void Do(Action step)
        {
            var before = Current;
            SetSynchronizationContext(this);
            try { step(); }
            catch
            {
                // Work that fails before its first await has no task to hold the error.
                _running = Task.CompletedTask;
                throw;
            }
            finally
            {
                SetSynchronizationContext(before);
                if (_running?.IsCompleted == true) End();
            }
        }

        void End()
        {
            var ended = _running;
            var next = _waiting;
            _running = null;
            _waiting = null;
            IsBusy = false;
            try { if (next != null) Begin(next); }
            // An error of the work surfaces like one of any other handler.
            finally { ended.GetAwaiter().GetResult(); }
        }

        public override void Post(SendOrPostCallback d, object state)
        {
            lock (_steps)
            {
                _steps.Enqueue(() => d(state));
                Monitor.Pulse(_steps);
            }
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Next));
        }

        public override SynchronizationContext CreateCopy() => this;

        // Finish may have done the step already.
        void Next()
        {
            Action step;
            lock (_steps)
            {
                if (_steps.Count == 0) return;
                step = _steps.Dequeue();
            }
            Do(step);
        }
    }
}
