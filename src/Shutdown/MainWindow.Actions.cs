using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Shutdown.Core;

namespace Shutdown
{
    public partial class MainWindow
    {
        // The native function returns a one-byte BOOLEAN.
        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        static extern bool IsPwrHibernateAllowed();

#if FORCE_POWER_ACTIONS
        // Test VM copies only (build with -p:ForcePowerActions=true): the VM offers neither action.
        internal static Func<bool> HibernateAllowed = () => true;
        internal static Func<bool> SleepAllowed = () => true;
#else
        internal static Func<bool> HibernateAllowed = () =>
        {
            try { return IsPwrHibernateAllowed(); } catch { return true; }
        };

        internal static Func<bool> SleepAllowed = SuspendRunner.IsSleepAllowed;
#endif

        void InitializeAction(string stored)
        {
            RefreshActionAvailability();

            var button = Enum.TryParse(stored, out PowerAction action) && Enum.IsDefined(typeof(PowerAction), stored.Trim())
                ? ActionButton(action) : ActShutdown;
            (IsOffered(button) ? button : ActShutdown).IsChecked = true;
        }

        // The app can stay open in the tray for days while hibernation or sleep gets turned on or off.
        // An action this PC does not offer is not shown at all; it stays disabled too, so commands are refused.
        internal void RefreshActionAvailability()
        {
            ShowAvailableActions();
            if (!IsOffered(ActionButton(SelectedAction))) ActShutdown.IsChecked = true;
        }

        /// <summary>Shows what the PC offers now and leaves the selection as it is.</summary>
        void ShowAvailableActions()
        {
            SetAvailable(ActHibernate, HibernateAllowed());
            SetAvailable(ActSleep, SleepAllowed());
            LayoutActions();
        }

        // Not IsEnabled: that is false for every action while the close question disables the content.
        static bool IsOffered(RadioButton button) => button.Visibility == Visibility.Visible;

        static void SetAvailable(RadioButton button, bool available)
        {
            button.IsEnabled = available;
            button.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Two per row in their fixed order; an odd last one takes the whole row.</summary>
        void LayoutActions()
        {
            var shown = new[] { ActShutdown, ActRestart, ActHibernate, ActSleep }
                .Where(IsOffered).ToList();
            for (int i = 0; i < shown.Count; i++)
            {
                Grid.SetRow(shown[i], i / 2);
                Grid.SetColumn(shown[i], i % 2);
                Grid.SetColumnSpan(shown[i], i == shown.Count - 1 && i % 2 == 0 ? 2 : 1);
            }
        }

        PowerAction SelectedAction =>
            ActRestart.IsChecked == true ? PowerAction.Restart :
            ActHibernate.IsChecked == true ? PowerAction.Hibernate :
            ActSleep.IsChecked == true ? PowerAction.Sleep : PowerAction.Shutdown;

        RadioButton ActionButton(PowerAction action) => action switch
        {
            PowerAction.Restart => ActRestart,
            PowerAction.Hibernate => ActHibernate,
            PowerAction.Sleep => ActSleep,
            _ => ActShutdown
        };
    }
}
