using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Win32;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class ToastTests
    {
        static readonly ToastButton[] Buttons = { new ToastButton("Cancel timer", "cancel"), new ToastButton("Open Shutdown", "open") };

        [Fact]
        public void Xml_is_a_reminder_with_both_texts_and_both_buttons()
        {
            var root = XElement.Parse(Toast.BuildXml("Timer still running", "Sleep at 14:30.", Buttons));
            Assert.Equal("toast", root.Name.LocalName);
            Assert.Equal("reminder", (string)root.Attribute("scenario"));
            Assert.Equal("ToastGeneric", (string)root.Element("visual").Element("binding").Attribute("template"));
            Assert.Equal(new[] { "Timer still running", "Sleep at 14:30." }, root.Descendants("text").Select(t => t.Value));
            var actions = root.Element("actions").Elements("action").ToArray();
            Assert.Equal(new[] { "Cancel timer", "Open Shutdown" }, actions.Select(a => (string)a.Attribute("content")));
            Assert.Equal(new[] { "cancel", "open" }, actions.Select(a => (string)a.Attribute("arguments")));
            Assert.All(actions, a => Assert.Equal("foreground", (string)a.Attribute("activationType")));
        }

        [Fact]
        public void Texts_and_labels_are_escaped()
        {
            string nasty = "a <b> & \"c\" 'd' </text><script>";
            string xml = Toast.BuildXml(nasty, nasty, new[] { new ToastButton(nasty, "x\"y") });
            var root = XElement.Parse(xml);
            Assert.All(root.Descendants("text"), t => Assert.Equal(nasty, t.Value));
            var action = root.Descendants("action").Single();
            Assert.Equal(nasty, (string)action.Attribute("content"));
            Assert.Equal("x\"y", (string)action.Attribute("arguments"));
            Assert.DoesNotContain("<script>", xml);
        }

        [Fact]
        public void Xml_keeps_non_latin_texts()
        {
            var root = XElement.Parse(Toast.BuildXml("タイマー実行中", "スリープ 14:30", Buttons));
            Assert.Equal("タイマー実行中", root.Descendants("text").First().Value);
        }

        [Fact]
        public void Windows_accepts_the_markup_without_showing_it()
        {
            // Proves the WinRT types resolve at run time from the Windows folder, with no DLL beside the exe.
            Assert.NotNull(Toast.CreateNotification(Toast.BuildXml("Title", "Body", Buttons)));
        }

        [Fact]
        public void Register_writes_name_and_icon_once_into_the_given_key()
        {
            string key = @"Software\BGCoding.Shutdown.Tests." + Guid.NewGuid().ToString("N");
            try
            {
                Toast.Register(key, @"C:\x\notify.png");
                Toast.Register(key, @"C:\x\notify.png");
                using (var k = Registry.CurrentUser.OpenSubKey(key))
                {
                    Assert.Equal("Shutdown", k.GetValue("DisplayName"));
                    Assert.Equal(@"C:\x\notify.png", k.GetValue("IconUri"));
                }
                Toast.Register(key, @"C:\y\notify.png");
                using (var k = Registry.CurrentUser.OpenSubKey(key)) Assert.Equal(@"C:\y\notify.png", k.GetValue("IconUri"));
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
        }

        [Fact]
        public void The_real_app_id_key_stays_under_the_classes_hive()
        {
            Assert.Equal(@"Software\Classes\AppUserModelId\BGCoding.Shutdown", Toast.RegistryPath);
        }

        [Fact]
        public void Icon_is_written_once_and_is_a_png()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ShutdownToast" + Guid.NewGuid().ToString("N"));
            try
            {
                string path = Toast.EnsureIcon(dir);
                Assert.Equal(Path.Combine(dir, "notify.png"), path);
                var bytes = File.ReadAllBytes(path);
                Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes.Take(4).ToArray());
                // An old stamp shows any rewrite, whatever the file system's clock resolution is.
                var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(path, stamp);
                Assert.Equal(path, Toast.EnsureIcon(dir));
                Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
                File.WriteAllBytes(path, new byte[] { 1 });
                Toast.EnsureIcon(dir);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                // The icon of another version can have the same size.
                var other = (byte[])bytes.Clone();
                other[other.Length - 1] ^= 1;
                File.WriteAllBytes(path, other);
                Toast.EnsureIcon(dir);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                // Held by another program, it must not cost the notification.
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.Equal(path, Toast.EnsureIcon(dir));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }
    }
}
