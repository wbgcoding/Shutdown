using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Resources;

namespace Shutdown.Core
{
    /// <summary>UI strings for the active language; bindings to the indexer update live on a switch.</summary>
    public sealed class Loc : INotifyPropertyChanged
    {
        /// <summary>The product name: a brand, the same in every language (window title, dialog captions, toast name).</summary>
        public const string ProductName = "Shutdown";

        // Languages must be initialised before I, the constructor reads it.
        public static readonly string[] Languages = { "en", "de", "es", "pt", "it", "nl", "pl", "tr", "ja", "zh" };

        static readonly Dictionary<string, string> DefaultCultures = new Dictionary<string, string>
        {
            ["en"] = "en-US", ["de"] = "de-DE", ["es"] = "es-ES", ["pt"] = "pt-BR", ["it"] = "it-IT",
            ["nl"] = "nl-NL", ["pl"] = "pl-PL", ["tr"] = "tr-TR", ["ja"] = "ja-JP", ["zh"] = "zh-CN"
        };

        public static readonly Loc I = new Loc();

        readonly Dictionary<string, Dictionary<string, string>> _tables = new Dictionary<string, Dictionary<string, string>>();
        string _lang = "en";
        bool _applied;

        public event PropertyChangedEventHandler PropertyChanged;
        public event EventHandler Changed;

        Loc()
        {
            foreach (var l in Languages) _tables[l] = LoadTable(l);
        }

        public static Dictionary<string, string> LoadTable(string lang)
        {
            var asm = Assembly.GetExecutingAssembly();
            var table = new Dictionary<string, string>();
            using (var s = asm.GetManifestResourceStream("Shutdown.Lang." + lang + ".resources"))
            {
                if (s == null) return table;
                using (var r = new ResourceReader(s))
                    foreach (DictionaryEntry e in r) table[(string)e.Key] = e.Value as string ?? "";
            }
            return table;
        }

        /// <summary>Active language code, one of <see cref="Languages"/>.</summary>
        public string Language => _lang;

        public CultureInfo Culture
        {
            get
            {
                var cur = CultureInfo.CurrentCulture;
                if (cur.TwoLetterISOLanguageName == _lang && (_lang != "zh" || IsSimplifiedChinese(cur))) return cur;
                return CultureInfo.GetCultureInfo(DefaultCultures[_lang]);
            }
        }

        /// <summary>Sets the language: system (the Windows display language) or an explicit code from <see cref="Languages"/>.</summary>
        public void Apply(string setting)
        {
            string lang = Normalize(setting) == "system" ? Resolve(CultureInfo.CurrentUICulture) : Normalize(setting);
            if (lang == _lang && _applied) return;
            _applied = true;
            _lang = lang;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Maps a language setting to a code from <see cref="Languages"/>; anything else is "system".</summary>
        public static string Normalize(string setting)
        {
            string s = (setting ?? "").Trim().ToLowerInvariant();
            return Languages.Contains(s) ? s : "system";
        }

        /// <summary>Picks the app language for a Windows UI culture: a supported language in any region, else English.</summary>
        public static string Resolve(CultureInfo ui)
        {
            string two = ui.TwoLetterISOLanguageName;
            return Languages.Contains(two) ? two : "en";
        }

        static bool IsSimplifiedChinese(CultureInfo c)
        {
            string n = c.Name;
            return n.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) || n.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) || n.Equals("zh", StringComparison.OrdinalIgnoreCase);
        }

        public string this[string key]
        {
            get
            {
                if (_tables[_lang].TryGetValue(key, out var v)) return v;
                if (_tables["en"].TryGetValue(key, out v)) return v;
                return key;
            }
        }

        public string F(string key, params object[] args) => string.Format(Culture, this[key], args);

        /// <summary>Short human span, e.g. "1 h 25 min".</summary>
        public string Span(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            var parts = new List<string>();
            if (t.Days > 0) parts.Add(F(t.Days == 1 ? "SpanDay" : "SpanDays", t.Days));
            if (t.Hours > 0) parts.Add(F("SpanHours", t.Hours));
            if (t.Minutes > 0 && t.Days == 0) parts.Add(F("SpanMinutes", t.Minutes));
            if (parts.Count == 0) parts.Add(F("SpanSeconds", (int)t.TotalSeconds));
            return string.Join(" ", parts);
        }

        /// <summary>Countdown clock, e.g. "1:24:31" or "2 d 03:10:00".</summary>
        public string Clock(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            string hms = ClockTime(t);
            return t.Days > 0 ? F(t.Days == 1 ? "ClockDay" : "ClockDays", t.Days, hms) : hms;
        }

        /// <summary>The hours, minutes and seconds of <see cref="Clock"/>, two-digit hours once days lead.</summary>
        public string ClockTime(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.Days > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", t.Hours, t.Minutes, t.Seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", t.Hours, t.Minutes, t.Seconds);
        }

        /// <summary>The day part of <see cref="Clock"/> on its own ("2 Tage"), or null under one day.</summary>
        public string ClockDayCount(TimeSpan t)
        {
            if (t.Days <= 0) return null;
            // Every language puts the time last ("{0} d {1}"), so the day part is the text before it.
            return F(t.Days == 1 ? "ClockDay" : "ClockDays", t.Days, "").TrimEnd();
        }

        // Day names follow the app language; date and time layout follow the regional format, as in Windows.
        public string DateText(DateTime d)
        {
            string day = d.ToString("ddd", Culture), date = d.ToString("d", CultureInfo.CurrentCulture);
            switch (_lang)
            {
                case "ja": return date + "(" + day + ")";
                case "zh": return date + " " + day;
                default: return day + ", " + date;
            }
        }

        public string RelativeDateText(DateTime target, DateTime now) => (target.Date - now.Date).Days switch
        {
            0 => this["Today"],
            1 => this["Tomorrow"],
            _ => DateText(target)
        };

        public string TimeText(DateTime d) => d.ToString("t", CultureInfo.CurrentCulture);
    }
}
