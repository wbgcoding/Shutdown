using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Shutdown.Core;
using Shutdown.Ui;

namespace Shutdown
{
    public partial class MainWindow
    {
        ITrayIcon _trayIcon;

        internal Func<Action, Func<ContextMenu>, ITrayIcon> CreateTrayIcon { get; set; } =
            (restore, createMenu) => new TrayIcon(restore, createMenu);

        internal bool IsInTray { get; private set; }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            // The timer may have come or gone in the meantime, and with it the room the window needs.
            if (WindowState == WindowState.Normal) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitAfterRestore));
            if (WindowState != WindowState.Minimized || !IsVisible) return;

            _trayIcon ??= CreateTrayIcon(BringToFront, CreateTrayMenu);
            _trayIcon.Show(TrayText);
            Hide();
            IsInTray = true;
        }

        void HideTrayIcon()
        {
            if (!IsInTray) return;
            IsInTray = false;
            _trayIcon.Hide();
        }

        void RestoreWithoutFocus()
        {
            ShowNoActivate(this);
            if (IsVisible) HideTrayIcon();
        }

        void DisposeTrayIcon()
        {
            IsInTray = false;
            _trayIcon?.Dispose();
            _trayIcon = null;
        }

        ContextMenu CreateTrayMenu()
        {
            var menu = new ContextMenu();
            AutomationProperties.SetAutomationId(menu, "TrayMenu");
            menu.Items.Add(TrayMenuItem("TrayOpen", Loc.I["TrayOpen"], BringToFront));
            if (Shown != null)
            {
                var extend = TrayMenuItem("TrayExtend15", (string)Extend15Button.Content, () =>
                    RunTrayScheduleAction(() => OnExtend15(null, null)));
                AutomationProperties.SetName(extend, AutomationProperties.GetName(Extend15Button));
                menu.Items.Add(extend);
                menu.Items.Add(TrayMenuItem("TrayAbort", Loc.I["Abort"], () =>
                    RunTrayScheduleAction(() => OnAbort(null, null))));
            }
            menu.Items.Add(new Separator());
            // The only way back after "Don't ask again" in the close question.
            var ask = TrayMenuItem("TrayAskOnClose", Loc.I["TrayAskOnClose"], () =>
            {
                _lane.Finish();
                _settings.ConfirmClose = !_settings.ConfirmClose;
                Persist();
            });
            ask.IsCheckable = true;
            ask.IsChecked = _settings.ConfirmClose;
            menu.Items.Add(ask);
            menu.Items.Add(TrayMenuItem("TrayExit", Loc.I["TrayExit"], Close));
            return menu;
        }

        void RunTrayScheduleAction(Action action)
        {
            if (Shown == null) return;
            action();
        }

        static MenuItem TrayMenuItem(string id, string header, Action click)
        {
            var item = new MenuItem { Header = header };
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (s, e) => click();
            return item;
        }
    }
}
