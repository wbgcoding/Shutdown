using System;
using System.Windows.Shell;
using Shutdown.Core;

namespace Shutdown.Ui
{
    internal static class JumpListSetup
    {
        /// <summary>Builds the list in the current language; the returned call hands it to Windows.</summary>
        internal static Action Prepare() => Build(typeof(JumpListSetup).Assembly.Location).Apply;

        internal static JumpList Build(string exePath) => new JumpList
        {
            JumpItems =
            {
                Task(Loc.I["JumpIn30"], "--shutdown --in 30", exePath),
                Task(Loc.I["JumpIn60"], "--shutdown --in 60", exePath),
                Task(Loc.I["Abort"], "--abort", exePath)
            }
        };

        static JumpTask Task(string title, string arguments, string exePath) => new JumpTask
        {
            Title = title,
            Arguments = arguments,
            ApplicationPath = exePath,
            IconResourcePath = exePath,
            IconResourceIndex = 0
        };
    }
}
