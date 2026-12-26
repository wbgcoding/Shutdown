using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace Shutdown.Core
{
    [DataContract]
    public sealed class Settings
    {
        public const int CurrentVersion = 1;

        [DataMember(Order = 0)] public int Version { get; set; } = CurrentVersion;
        /// <summary>system, light or dark. Not shown in the UI, editable in the file.</summary>
        [DataMember(Order = 2)] public string Theme { get; set; } = "system";
        [DataMember(Order = 3)] public string Action { get; set; } = nameof(PowerAction.Shutdown);
        [DataMember(Order = 4)] public string Mode { get; set; } = nameof(TimeMode.Countdown);
        [DataMember(Order = 6)] public int Hours { get; set; } = 1;
        [DataMember(Order = 7)] public int Minutes { get; set; } = 0;
        [DataMember(Order = 8)] public double? Left { get; set; }
        [DataMember(Order = 9)] public double? Top { get; set; }
        /// <summary>
        /// The same place in real pixels. Left and Top count in the scale of the monitor the window was on, which the
        /// next start does not know yet; they stay for files and versions without these.
        /// </summary>
        [DataMember(Order = 16)] public int? PixelLeft { get; set; }
        [DataMember(Order = 17)] public int? PixelTop { get; set; }
        /// <summary>
        /// The pending action, so the countdown survives closing the app: a shutdown or restart handed to the Windows
        /// timer, a hibernate or sleep carried out by the background runner.
        /// </summary>
        [DataMember(Order = 10)] public string PendingAction { get; set; }
        /// <summary>Windows uptime in milliseconds at the target; unlike a clock time it survives setting the clock.</summary>
        [DataMember(Order = 11)] public long? PendingDue { get; set; }
        /// <summary>Marker of the Windows start the schedule was made in (BootInfo); a new start drops the schedule.</summary>
        [DataMember(Order = 12)] public string PendingBoot { get; set; }

        string _language = "system";
        /// <summary>system (the Windows display language) or one of Loc.Languages. Not shown in the UI, editable in the file; anything else means system.</summary>
        [DataMember(Order = 13)]
        public string Language
        {
            get => _language;
            set => _language = Loc.Normalize(value);
        }

        /// <summary>Asks before the window closes while a schedule is pending; off once "Don't ask again" was chosen.</summary>
        [DataMember(Order = 14)] public bool ConfirmClose { get; set; } = true;

        /// <summary>What a close without the question does to a pending schedule: cancel it (true) or leave it (false).
        /// Set by the exit chosen together with "Don't ask again".</summary>
        [DataMember(Order = 15)] public bool CloseCancelsPlan { get; set; }

        /// <summary>Forgets the stored schedule; true when there was one to forget.</summary>
        public bool ClearPending()
        {
            if (PendingAction == null && PendingDue == null && PendingBoot == null) return false;
            PendingAction = null;
            PendingDue = null;
            PendingBoot = null;
            return true;
        }

        [OnDeserializing]
        void OnDeserializing(StreamingContext c)
        {
            Version = CurrentVersion; Theme = "system"; _language = "system";
            Action = nameof(PowerAction.Shutdown); Mode = nameof(TimeMode.Countdown);
            Hours = 1; Minutes = 0; ConfirmClose = true; CloseCancelsPlan = false;
        }
    }

    public sealed class SettingsStore
    {
        public const string FileName = "Shutdown.settings.json";
        public string FilePath { get; }

        public SettingsStore(string filePath) { FilePath = filePath; }

        /// <summary>The pause before Load looks for a missing file again, or Save tries a file in use again.</summary>
        internal Action LookAgain = () => System.Threading.Thread.Sleep(20);

        /// <summary>Always %APPDATA%\Shutdown, never beside the exe.</summary>
        public static SettingsStore Default() => new SettingsStore(Path.Combine(AppPaths.AppData, FileName));

        /// <summary>
        /// Loads the file, repeating a read that found it locked: a save of another process replaces it, and a virus
        /// scanner or backup holds it briefly. Settled: a fresh store whose state belongs to the read returned.
        /// </summary>
        public static Settings LoadSettled(Func<SettingsStore> open, out SettingsStore settled, int attempts = 6)
        {
            for (int attempt = 1; ; attempt++)
            {
                settled = open();
                var settings = settled.Load();
                if (!settled.ReadFailed || attempt >= attempts) return settings;
                System.Threading.Thread.Sleep(100);
            }
        }

        /// <summary>The last Load found the file locked or unreadable (not damaged, not from a newer version).</summary>
        internal bool ReadFailed { get; private set; }

        public Settings Load()
        {
            try
            {
                if (!Exists()) return new Settings();
                // Delete sharing: another process can replace the file with its save while this one reads it.
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    // Some editors put a byte order mark in front, which the JSON reader takes for damage.
                    if (fs.ReadByte() != 0xEF || fs.ReadByte() != 0xBB || fs.ReadByte() != 0xBF) fs.Position = 0;
                    var s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(fs);
                    if (s == null) return new Settings();
                    // Unknown future format: start fresh instead of guessing, and keep the file for the newer version.
                    if (s.Version > Settings.CurrentVersion)
                    {
                        Log.Write("settings file is from a newer version, not saving over it");
                        KeepFile = true;
                        return new Settings();
                    }
                    return s;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Locked or not readable right now, not damaged: defaults for this run, but never saved over it.
                Log.Write("settings file not readable, not saving over it", ex);
                KeepFile = true;
                ReadFailed = true;
                return new Settings();
            }
            catch (Exception ex)
            {
                // A newer version may have changed a field's type, so the file does not parse here at all.
                if (FileVersion() > Settings.CurrentVersion)
                {
                    Log.Write("settings file is from a newer version, not saving over it", ex);
                    KeepFile = true;
                    return new Settings();
                }
                Log.Write("settings load failed", ex);
                // The next save overwrites the file with defaults: keep the damaged one for the user to repair.
                try { if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bad", true); }
                catch (Exception copyEx) { Log.Write("settings backup failed", copyEx); }
                return new Settings();
            }
        }

        // While another process saves, File.Replace can report the file as missing for a moment:
        // only a file that stays away counts as missing.
        bool Exists()
        {
            for (int look = 1; !File.Exists(FilePath); look++)
            {
                if (look >= 3) return false;
                LookAgain();
            }
            return true;
        }

        // The "Version" number from the raw file text, 0 when it cannot be read.
        long FileVersion()
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(FilePath), "\"Version\"\\s*:\\s*(\\d{1,18})");
                return m.Success ? long.Parse(m.Groups[1].Value) : 0;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>Set when the file on disk belongs to a newer version or could not be read; saving then leaves it alone.</summary>
        public bool KeepFile { get; private set; }

        /// <summary>False when nothing was written (file of a newer version, or a write error).</summary>
        public bool Save(Settings s)
        {
            if (KeepFile) return false;
            try
            {
                s.Version = Settings.CurrentVersion;
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                byte[] json;
                using (var ms = new MemoryStream())
                {
                    using (var w = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                        new DataContractJsonSerializer(typeof(Settings)).WriteObject(w, s);
                    json = ms.ToArray();
                }
                for (int attempt = 1; ; attempt++)
                {
                    try { Write(json); break; }
                    // Another process holds the file for a moment (the runner's own save, a virus scanner, a backup).
                    // Saves that keep failing get one try each, so the input behind them does not stall.
                    catch (IOException) when (attempt < 3 && !_saveFailing) { LookAgain(); }
                }
                _saveFailing = false;
                return true;
            }
            catch (Exception ex)
            {
                // Every input saves; a folder that stays unwritable is logged once, not on every step.
                if (!_saveFailing) Log.Write("settings save failed", ex);
                _saveFailing = true;
                return false;
            }
        }

        void Write(byte[] json)
        {
            string tmp = FilePath + ".new";
            File.WriteAllBytes(tmp, json);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        bool _saveFailing;
    }

    public static class AppPaths
    {
        public static string AppData =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shutdown");

        public static string LogDir => Path.Combine(AppData, "logs");
    }

    public static class Log
    {
        const long MaxBytes = 512 * 1024;
        static readonly object Gate = new object();

        static string _dir;
        /// <summary>The log folder; tests point it elsewhere.</summary>
        internal static string Dir { get => _dir ?? AppPaths.LogDir; set => _dir = value; }

        public static string FilePath => Path.Combine(Dir, "shutdown.log");

        internal static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(profile)) return text;
            return Regex.Replace(text, Regex.Escape(profile), "%USERPROFILE%",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static void Write(string what, Exception ex = null)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Dir);
                    // Rotate: the full log moves to .1 (replacing the older one), so both stay under 1 MB.
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = FilePath + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + Redact(what) +
                        (ex != null ? Environment.NewLine + Redact(ex.ToString()) : "") + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
