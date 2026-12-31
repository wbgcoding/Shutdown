using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace Shutdown.Core
{
    /// <summary>One button of a notification; <see cref="Argument"/> comes back when it is pressed.</summary>
    internal sealed class ToastButton
    {
        public ToastButton(string label, string argument)
        {
            Label = label;
            Argument = argument;
        }

        public string Label { get; }
        public string Argument { get; }
    }

    /// <summary>What the runner needs from a notification, so its logic can be tested without showing one.</summary>
    internal interface IToast
    {
        /// <summary>Shows the notification, replacing one that is still up. The callback gets a pressed button's argument, on another thread.</summary>
        void Show(string title, string body, IReadOnlyList<ToastButton> buttons, Action<string> onActivated);

        /// <summary>Takes the notification away again; nothing to do when none is up.</summary>
        void Hide();
    }

    /// <summary>
    /// A real Windows notification from a plain exe: the WinRT toast API is part of Windows 10, so nothing ships beside
    /// the exe. The app id is registered under HKCU (the notification needs it for its name and icon) and is never set
    /// as the process id, so the taskbar pin and the jump list keep grouping the window as before.
    /// </summary>
    internal sealed class Toast : IToast
    {
        public const string AppId = "BGCoding.Shutdown";
        public const string RegistryPath = @"Software\Classes\AppUserModelId\" + AppId;
        public const string IconFileName = "notify.png";
        const string IconResource = "Shutdown.Notify.png";

        readonly string _registryPath;
        readonly string _iconDir;
        readonly object _gate = new object();
        ToastNotifier _notifier;
        ToastNotification _current;

        /// <param name="registryPath">Key below HKCU that holds the app id; tests pass a key of their own.</param>
        /// <param name="iconDir">Folder for the icon file.</param>
        public Toast(string registryPath = RegistryPath, string iconDir = null)
        {
            _registryPath = registryPath;
            _iconDir = iconDir ?? AppPaths.AppData;
        }

        public void Show(string title, string body, IReadOnlyList<ToastButton> buttons, Action<string> onActivated)
        {
            lock (_gate)
            {
                HideCore();
                Register(_registryPath, EnsureIcon(_iconDir));
                var toast = (ToastNotification)CreateNotification(BuildXml(title, body, buttons));
                toast.ExpiresOnReboot = true;
                toast.Activated += (sender, args) =>
                {
                    string argument = (args as ToastActivatedEventArgs)?.Arguments ?? "";
                    try { onActivated(argument); }
                    catch (Exception ex) { Log.Write("runner: notification button failed", ex); }
                };
                toast.Failed += (sender, args) => Log.Write("runner: notification failed, 0x" + args.ErrorCode.HResult.ToString("X8"));
                _notifier = ToastNotificationManager.CreateToastNotifier(AppId);
                _notifier.Show(toast);
                _current = toast;
            }
        }

        public void Hide()
        {
            lock (_gate) HideCore();
        }

        void HideCore()
        {
            var notifier = _notifier;
            var toast = _current;
            _notifier = null;
            _current = null;
            if (notifier == null || toast == null) return;
            try { notifier.Hide(toast); }
            catch (Exception ex) { Log.Write("runner: notification not hidden", ex); }
        }

        /// <summary>The notification markup. A reminder stays up until it is answered, which Windows only allows with buttons.</summary>
        internal static string BuildXml(string title, string body, IReadOnlyList<ToastButton> buttons)
        {
            var text = new System.Text.StringBuilder();
            var settings = new XmlWriterSettings { OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment };
            using (var w = XmlWriter.Create(text, settings))
            {
                w.WriteStartElement("toast");
                w.WriteAttributeString("scenario", "reminder");
                w.WriteStartElement("visual");
                w.WriteStartElement("binding");
                w.WriteAttributeString("template", "ToastGeneric");
                w.WriteElementString("text", title);
                w.WriteElementString("text", body);
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteStartElement("actions");
                foreach (var button in buttons)
                {
                    w.WriteStartElement("action");
                    w.WriteAttributeString("content", button.Label);
                    w.WriteAttributeString("arguments", button.Argument);
                    w.WriteAttributeString("activationType", "foreground");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndElement();
            }
            return text.ToString();
        }

        /// <summary>Parses the markup into a notification without showing it; an object, so callers need no WinRT reference.</summary>
        internal static object CreateNotification(string xml)
        {
            var doc = new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml);
            return new ToastNotification(doc);
        }

        /// <summary>Writes the app id's name and icon under HKCU, only what differs. Removed again by the uninstaller.</summary>
        internal static void Register(string registryPath, string iconPath)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
            {
                SetIfDifferent(key, "DisplayName", Loc.ProductName);
                SetIfDifferent(key, "IconUri", iconPath);
            }
        }

        static void SetIfDifferent(RegistryKey key, string name, string value)
        {
            if (value.Equals(key.GetValue(name) as string, StringComparison.Ordinal)) return;
            key.SetValue(name, value, RegistryValueKind.String);
        }

        /// <summary>Writes the embedded icon once (again when the file differs) and returns its path.</summary>
        internal static string EnsureIcon(string dir)
        {
            string path = Path.Combine(dir, IconFileName);
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(IconResource))
            {
                if (source == null) throw new InvalidOperationException("The notification icon is not embedded.");
                var icon = new MemoryStream();
                source.CopyTo(icon);
                byte[] bytes = icon.ToArray();
                try
                {
                    if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) return path;
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(path, bytes);
                }
                // Held by another program for a moment: the icon that is there will do, the notification matters more.
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && File.Exists(path)) { }
            }
            return path;
        }
    }
}
