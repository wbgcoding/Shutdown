using System;
using System.IO;
using Shutdown.Core;
using Xunit;

namespace Shutdown.Tests
{
    [Trait("Layer", "Logic")]
    public class LogPrivacyTests
    {
        static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        [Fact]
        public void Redact_replaces_profile_at_the_start()
        {
            Assert.Equal(@"%USERPROFILE%\file.txt", Log.Redact(Profile + @"\file.txt"));
        }

        [Fact]
        public void Redact_replaces_profile_in_the_middle_regardless_of_case()
        {
            string profile = Profile;
            string differentCase = profile.ToUpperInvariant();
            if (differentCase == profile) differentCase = profile.ToLowerInvariant();

            Assert.Equal(@"Copy %USERPROFILE%\source.txt to %USERPROFILE%\target.txt failed.",
                Log.Redact("Copy " + profile + @"\source.txt to " + differentCase + @"\target.txt failed."));
        }

        [Theory]
        [InlineData("runner: window was closed unexpectedly, notification shown")]
        [InlineData("runner: cancelled from notification")]
        [InlineData("runner: the timer could not be cancelled from the notification")]
        [InlineData("runner: notification failed, 0x80070005")]
        public void Runner_log_lines_hold_no_profile_data(string line)
        {
            Assert.Equal(line, Log.Redact(line));
            Assert.DoesNotContain(Environment.UserName, line, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Write_redacts_a_profile_path_inside_the_message()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ShutdownLogPrivacy" + Guid.NewGuid().ToString("N"));
            string before = Log.Dir;
            Log.Dir = dir;
            try
            {
                Log.Write("runner: window could not be opened from the notification: Cannot find " + Profile + @"\x\Shutdown.exe");
                string text = File.ReadAllText(Log.FilePath);
                Assert.DoesNotContain(Profile, text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(@"%USERPROFILE%\x\Shutdown.exe", text);
            }
            finally
            {
                Log.Dir = before;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Theory]
        [InlineData("Access denied.")]
        [InlineData(null)]
        [InlineData("")]
        public void Redact_keeps_text_without_a_profile_path(string text)
        {
            Assert.Equal(text, Log.Redact(text));
        }
    }
}
