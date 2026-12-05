using System;
using System.Runtime.CompilerServices;
using Shutdown.Core;

namespace Shutdown
{
    static class Program
    {
        /// <summary>
        /// The background runner is a mode of the same exe and starts here, before any window or WPF
        /// resource exists. Everything else is the normal app.
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == RunnerChannel.Argument) return RunnerEntry.Run();
            return RunApp();
        }

        // Its own method, so the runner never loads the UI libraries that App needs.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunApp()
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
