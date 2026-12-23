using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown
{
    // The copy button of an error message: its word turns into a check for a moment once the text is copied.
    public partial class MainWindow
    {
        internal static TimeSpan CopiedTime = TimeSpan.FromMilliseconds(1500);
        DispatcherTimer _copiedTimer;

        internal bool ShowsCopied { get; private set; }

        internal void ShowCopied()
        {
            if (_copiedTimer == null)
            {
                _copiedTimer = new DispatcherTimer();
                _copiedTimer.Tick += (s, e) => ResetCopied(fade: true);
            }
            _copiedTimer.Stop();
            _copiedTimer.Interval = CopiedTime;
            _copiedTimer.Start();
            // The check says it on screen; a screen reader hears the word.
            NameCopyButton("Copied");
            AnnounceChange(CopyButton);
            if (ShowsCopied) return;
            ShowsCopied = true;
            if (!Motion.On(CopyButton))
            {
                Effects.Rest(CopyLabel, OpacityProperty, 0.0);
                Effects.Rest(CopyCheck, OpacityProperty, 1.0);
                return;
            }
            Effects.Run(CopyLabel, OpacityProperty, CopyLabel.Opacity, 0, Motion.LeaveTime, Motion.Exit);
            Effects.Pop(CopyCheck);
        }

        void NameCopyButton(string key) => CopyButton.SetBinding(AutomationProperties.NameProperty,
            new Binding("[" + key + "]") { Source = Loc.I });

        void ResetCopied(bool fade = false)
        {
            _copiedTimer?.Stop();
            if (!ShowsCopied) return;
            ShowsCopied = false;
            NameCopyButton("Copy");
            if (!fade || !Motion.On(CopyButton))
            {
                Effects.Rest(CopyLabel, OpacityProperty, 1.0);
                Effects.Rest(CopyCheck, OpacityProperty, 0.0);
                return;
            }
            Effects.Run(CopyLabel, OpacityProperty, CopyLabel.Opacity, 1, Motion.SmallTime, Motion.Standard);
            Effects.Run(CopyCheck, OpacityProperty, CopyCheck.Opacity, 0, Motion.LeaveTime, Motion.Exit);
        }
    }
}
