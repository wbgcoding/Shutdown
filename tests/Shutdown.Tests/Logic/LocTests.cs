using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Shell;
using Shutdown.Core;
using Shutdown.Ui;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>Loc is process-wide state, so these share the collection with the window tests.</summary>
    [Collection("window")]
    [Trait("Layer", "Logic")]
    public class LocEdgeTests : IDisposable
    {
        readonly CultureInfo _culture = CultureInfo.CurrentCulture;
        readonly CultureInfo _ui = CultureInfo.CurrentUICulture;

        public LocEdgeTests() { Loc.I.Apply("en"); }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _culture;
            CultureInfo.CurrentUICulture = _ui;
            Loc.I.Apply("en");
        }

        static string Span(string lang, TimeSpan t) { Loc.I.Apply(lang); return Loc.I.Span(t); }
        static string Clock(string lang, TimeSpan t) { Loc.I.Apply(lang); return Loc.I.Clock(t); }

        [Fact]
        public void Languages_are_the_ten_supported_codes_in_that_order()
        {
            Assert.Equal(new[] { "en", "de", "es", "pt", "it", "nl", "pl", "tr", "ja", "zh" }, Loc.Languages);
        }

        [Theory]
        [InlineData(0, "0 s")]
        [InlineData(-1, "0 s")]
        [InlineData(-86400 * 3, "0 s")]
        [InlineData(1, "1 s")]
        [InlineData(45, "45 s")]
        [InlineData(59, "59 s")]
        [InlineData(60, "1 min")]
        [InlineData(119, "1 min")]
        [InlineData(3599, "59 min")]
        [InlineData(3600, "1 h")]
        [InlineData(3630, "1 h")]
        [InlineData(3660, "1 h 1 min")]
        [InlineData(5100, "1 h 25 min")]
        [InlineData(86399, "23 h 59 min")]
        [InlineData(86400, "1 d")]
        [InlineData(86400 + 59 * 60, "1 d")]
        [InlineData(86400 + 3600, "1 d 1 h")]
        [InlineData(86400 + 3 * 3600 + 20 * 60, "1 d 3 h")]
        [InlineData(2 * 86400, "2 d")]
        [InlineData(2 * 86400 + 30, "2 d")]
        [InlineData(400 * 86400, "400 d")]
        public void Span_in_english(int seconds, string expected)
        {
            Assert.Equal(expected, Span("en", TimeSpan.FromSeconds(seconds)));
        }

        [Theory]
        [InlineData(0, "0 Sek.")]
        [InlineData(-5, "0 Sek.")]
        [InlineData(45, "45 Sek.")]
        [InlineData(60, "1 Min.")]
        [InlineData(5100, "1 Std. 25 Min.")]
        [InlineData(86400, "1 Tag")]
        [InlineData(86400 + 3600, "1 Tag 1 Std.")]
        [InlineData(2 * 86400, "2 Tagen")]
        [InlineData(3 * 86400 + 4 * 3600 + 5 * 60, "3 Tagen 4 Std.")]
        public void Span_in_german_uses_singular_and_plural_day_forms(int seconds, string expected)
        {
            Assert.Equal(expected, Span("de", TimeSpan.FromSeconds(seconds)));
        }

        [Fact]
        public void Span_drops_fractions_of_a_second()
        {
            Assert.Equal("0 s", Span("en", TimeSpan.FromMilliseconds(999)));
            Assert.Equal("59 s", Span("en", TimeSpan.FromMilliseconds(59999)));
        }

        [Theory]
        [InlineData(0, "0:00:00")]
        [InlineData(-1, "0:00:00")]
        [InlineData(-100000, "0:00:00")]
        [InlineData(1, "0:00:01")]
        [InlineData(59, "0:00:59")]
        [InlineData(60, "0:01:00")]
        [InlineData(3600, "1:00:00")]
        [InlineData(5071, "1:24:31")]
        [InlineData(86399, "23:59:59")]
        [InlineData(86400, "1 d 00:00:00")]
        [InlineData(86401, "1 d 00:00:01")]
        [InlineData(2 * 86400 + 3 * 3600 + 10 * 60, "2 d 03:10:00")]
        [InlineData(100 * 86400, "100 d 00:00:00")]
        public void Clock_in_english(int seconds, string expected)
        {
            Assert.Equal(expected, Clock("en", TimeSpan.FromSeconds(seconds)));
        }

        [Theory]
        [InlineData(0, "0:00:00")]
        [InlineData(-9, "0:00:00")]
        [InlineData(5071, "1:24:31")]
        [InlineData(86400, "1 Tag 00:00:00")]
        [InlineData(2 * 86400 + 3 * 3600 + 10 * 60, "2 Tage 03:10:00")]
        public void Clock_in_german(int seconds, string expected)
        {
            Assert.Equal(expected, Clock("de", TimeSpan.FromSeconds(seconds)));
        }

        [Fact]
        public void Clock_truncates_fractions_and_ignores_the_regional_format()
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("0:00:01", Clock("en", TimeSpan.FromMilliseconds(1999)));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("1:00:00", Clock("de", TimeSpan.FromHours(1)));
        }

        [Fact]
        public void Notice_texts_name_the_action_and_the_time_today_and_the_date_on_other_days()
        {
            var now = new DateTime(2026, 12, 7, 12, 0, 0);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Loc.I.Apply("en");
            var today = NoticeTexts.From(Loc.I, PowerAction.Sleep, now.AddMinutes(150), now);
            Assert.Equal("Timer still running", today.Title);
            Assert.Equal("Sleep at 2:30 PM. Shutdown was closed unexpectedly.", today.Body);
            Assert.Equal("Cancel timer", today.CancelLabel);
            Assert.Equal("Open Shutdown", today.OpenLabel);
            var later = NoticeTexts.From(Loc.I, PowerAction.Hibernate, now.AddDays(1), now);
            Assert.Equal("Hibernate at Tue, 12/8/2026 12:00 PM. Shutdown was closed unexpectedly.", later.Body);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Loc.I.Apply("de");
            var de = NoticeTexts.From(Loc.I, PowerAction.Sleep, now.AddMinutes(150), now);
            Assert.Equal("Timer läuft noch", de.Title);
            Assert.Equal("Energie sparen um 14:30. Shutdown wurde unerwartet beendet.", de.Body);
            Assert.Equal("Timer abbrechen", de.CancelLabel);
            Assert.Equal("Shutdown öffnen", de.OpenLabel);
        }

        [Fact]
        public void Indexer_returns_the_active_language()
        {
            Loc.I.Apply("en");
            Assert.Equal("Hours", Loc.I["Hours"]);
            Loc.I.Apply("de");
            Assert.Equal("Stunden", Loc.I["Hours"]);
        }

        [Fact]
        public void Unknown_key_returns_the_key_itself_in_every_language()
        {
            foreach (var lang in Loc.Languages)
            {
                Loc.I.Apply(lang);
                Assert.Equal("NoSuchKey", Loc.I["NoSuchKey"]);
                Assert.Equal("", Loc.I[""]);
            }
        }

        [Fact]
        public void Indexer_falls_back_to_english_when_the_active_table_lacks_the_key()
        {
            var tables = (Dictionary<string, Dictionary<string, string>>)typeof(Loc)
                .GetField("_tables", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(Loc.I);
            var de = tables["de"];
            string saved = de["Hours"];
            try
            {
                de.Remove("Hours");
                Loc.I.Apply("de");
                Assert.Equal("Hours", Loc.I["Hours"]);
            }
            finally { de["Hours"] = saved; }
            Assert.Equal("Stunden", Loc.I["Hours"]);
        }

        [Fact]
        public void LoadTable_of_an_unknown_language_is_empty()
        {
            Assert.Empty(Loc.LoadTable("xx"));
            Assert.Empty(Loc.LoadTable(""));
        }

        [Fact]
        public void LoadTable_returns_a_fresh_copy_each_call()
        {
            var a = Loc.LoadTable("en");
            a["Hours"] = "changed";
            Assert.Equal("Hours", Loc.LoadTable("en")["Hours"]);
            Assert.Equal("Hours", Loc.I["Hours"]);
        }

        [Theory]
        [InlineData("de-DE", "de")]
        [InlineData("de-AT", "de")]
        [InlineData("de-CH", "de")]
        [InlineData("de", "de")]
        [InlineData("en-US", "en")]
        [InlineData("en-GB", "en")]
        [InlineData("fr-FR", "en")]
        [InlineData("es-ES", "es")]
        [InlineData("es-MX", "es")]
        [InlineData("pt-BR", "pt")]
        [InlineData("pt-PT", "pt")]
        [InlineData("it-IT", "it")]
        [InlineData("it-CH", "it")]
        [InlineData("nl-NL", "nl")]
        [InlineData("nl-BE", "nl")]
        [InlineData("pl-PL", "pl")]
        [InlineData("tr-TR", "tr")]
        [InlineData("ja-JP", "ja")]
        [InlineData("zh-CN", "zh")]
        [InlineData("zh-TW", "zh")]
        [InlineData("zh-HK", "zh")]
        [InlineData("zh-Hans", "zh")]
        [InlineData("zh-Hant", "zh")]
        [InlineData("ko-KR", "en")]
        [InlineData("ru-RU", "en")]
        [InlineData("", "en")]
        public void Resolve_maps_the_ui_culture_to_a_supported_language(string culture, string expected)
        {
            Assert.Equal(expected, Loc.Resolve(CultureInfo.GetCultureInfo(culture)));
        }

        [Theory]
        [InlineData("de-DE", "de")]
        [InlineData("fr-FR", "en")]
        public void System_setting_resolves_the_ui_culture(string ui, string expected)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(ui);
            Loc.I.Apply(expected == "de" ? "en" : "de");
            Loc.I.Apply("system");
            Assert.Equal(expected, Loc.I.Language);
        }

        [Theory]
        [InlineData("xx")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("fr")]
        [InlineData("zh-CN")]
        [InlineData("german")]
        public void Unknown_setting_falls_back_to_the_ui_culture(string setting)
        {
            // Codes are matched exactly; anything else means "follow the system".
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Loc.I.Apply("en");
            Loc.I.Apply(setting);
            Assert.Equal("de", Loc.I.Language);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            Loc.I.Apply(setting);
            Assert.Equal("en", Loc.I.Language);
        }

        [Theory]
        [InlineData("system", "system")]
        [InlineData("", "system")]
        [InlineData(null, "system")]
        [InlineData("xx", "system")]
        [InlineData("fr", "system")]
        [InlineData("de", "de")]
        [InlineData("DE", "de")]
        [InlineData("  ja ", "ja")]
        [InlineData("ZH", "zh")]
        [InlineData("pt", "pt")]
        public void Normalize_keeps_a_known_code_and_turns_everything_else_into_system(string setting, string expected)
        {
            Assert.Equal(expected, Loc.Normalize(setting));
        }

        [Fact]
        public void Every_language_can_be_applied_explicitly_whatever_the_ui_culture()
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (var lang in Loc.Languages)
            {
                Loc.I.Apply(lang);
                Assert.Equal(lang, Loc.I.Language);
            }
        }

        [Fact]
        public void Explicit_language_wins_over_the_ui_culture()
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Loc.I.Apply("en");
            Assert.Equal("en", Loc.I.Language);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Loc.I.Apply("de");
            Assert.Equal("de", Loc.I.Language);
        }

        [Fact]
        public void Apply_raises_both_events_once_per_real_change_only()
        {
            Loc.I.Apply("en");
            var props = new List<string>();
            int changed = 0;
            PropertyChangedEventHandler ph = (s, e) => props.Add(e.PropertyName);
            EventHandler ch = (s, e) => changed++;
            Loc.I.PropertyChanged += ph;
            Loc.I.Changed += ch;
            try
            {
                Loc.I.Apply("en");
                Assert.Empty(props);
                Assert.Equal(0, changed);

                Loc.I.Apply("de");
                Assert.Equal(new[] { "Item[]" }, props);
                Assert.Equal(1, changed);

                Loc.I.Apply("de");
                Assert.Single(props);
                Assert.Equal(1, changed);

                Loc.I.Apply("en");
                Assert.Equal(2, props.Count);
                Assert.Equal(2, changed);
            }
            finally
            {
                Loc.I.PropertyChanged -= ph;
                Loc.I.Changed -= ch;
            }
        }

        [Fact]
        public void Apply_system_that_resolves_to_the_same_language_raises_nothing()
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            Loc.I.Apply("en");
            int changed = 0;
            EventHandler ch = (s, e) => changed++;
            Loc.I.Changed += ch;
            try
            {
                Loc.I.Apply("system");
                Loc.I.Apply("xx");
                Assert.Equal(0, changed);
            }
            finally { Loc.I.Changed -= ch; }
        }

        [Fact]
        public void Handlers_see_the_new_language_when_called()
        {
            Loc.I.Apply("en");
            string seen = null;
            EventHandler ch = (s, e) => seen = Loc.I["Hours"];
            Loc.I.Changed += ch;
            try { Loc.I.Apply("de"); }
            finally { Loc.I.Changed -= ch; }
            Assert.Equal("Stunden", seen);
        }

        [Fact]
        public void Culture_matches_the_language_unless_the_regional_format_already_does()
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
            Loc.I.Apply("de");
            Assert.Equal("de-DE", Loc.I.Culture.Name);
            Loc.I.Apply("en");
            Assert.Equal("en-GB", Loc.I.Culture.Name);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-AT");
            Loc.I.Apply("de");
            Assert.Equal("de-AT", Loc.I.Culture.Name);
            Loc.I.Apply("en");
            Assert.Equal("en-US", Loc.I.Culture.Name);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal("en-US", Loc.I.Culture.Name);
            Loc.I.Apply("de");
            Assert.Equal("de-DE", Loc.I.Culture.Name);
        }

        [Theory]
        [InlineData("en", "en-US")]
        [InlineData("de", "de-DE")]
        [InlineData("es", "es-ES")]
        [InlineData("pt", "pt-BR")]
        [InlineData("it", "it-IT")]
        [InlineData("nl", "nl-NL")]
        [InlineData("pl", "pl-PL")]
        [InlineData("tr", "tr-TR")]
        [InlineData("ja", "ja-JP")]
        [InlineData("zh", "zh-CN")]
        public void Culture_defaults_per_language_when_the_regional_format_is_another_language(string lang, string expected)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Loc.I.Apply(lang);
            Assert.Equal(expected, Loc.I.Culture.Name);
        }

        [Theory]
        [InlineData("es", "es-MX")]
        [InlineData("pt", "pt-PT")]
        [InlineData("nl", "nl-BE")]
        [InlineData("it", "it-CH")]
        [InlineData("zh", "zh-SG")]
        [InlineData("zh", "zh-CN")]
        public void Culture_keeps_a_regional_format_of_the_same_language(string lang, string regional)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(regional);
            Loc.I.Apply(lang);
            Assert.Equal(regional, Loc.I.Culture.Name);
        }

        [Theory]
        [InlineData("zh-TW")]
        [InlineData("zh-HK")]
        public void Chinese_uses_simplified_formats_unless_the_region_is_simplified(string regional)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(regional);
            Loc.I.Apply("zh");
            Assert.Equal("zh-CN", Loc.I.Culture.Name);
        }

        [Fact]
        public void Date_text_puts_the_day_name_where_the_language_expects_it()
        {
            // Friday 2026-10-16.
            var d = new DateTime(2026, 10, 16);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ja-JP");
            Loc.I.Apply("ja");
            Assert.Equal("2026/10/16(金)", Loc.I.DateText(d));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
            Loc.I.Apply("zh");
            Assert.Equal("2026/10/16 周五", Loc.I.DateText(d));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
            Loc.I.Apply("es");
            Assert.StartsWith("vi", Loc.I.DateText(d));
            Assert.EndsWith("16/10/2026", Loc.I.DateText(d));
        }

        [Theory]
        [InlineData("es", "1 d 1 h", "1 d 03:00:00")]
        [InlineData("pl", "1 d 1 godz.", "1 d 03:00:00")]
        [InlineData("ja", "1日 1時間", "1日 03:00:00")]
        [InlineData("zh", "1 天 1 小时", "1 天 03:00:00")]
        public void Spans_and_clocks_use_the_short_forms_of_each_language(string lang, string span, string clock)
        {
            Assert.Equal(span, Span(lang, TimeSpan.FromSeconds(86400 + 3600)));
            Assert.Equal(clock, Clock(lang, TimeSpan.FromSeconds(86400 + 3 * 3600)));
        }

        [Fact]
        public void Format_fills_placeholders_for_the_active_language()
        {
            Loc.I.Apply("en");
            Assert.Equal("Increase Hours", Loc.I.F("IncreaseFmt", "Hours"));
            Assert.Equal("exit code 5", Loc.I.F("ExitCodeFmt", 5));
            Loc.I.Apply("de");
            Assert.Equal("Stunden erhöhen", Loc.I.F("IncreaseFmt", "Stunden"));
            Assert.Equal("Rückgabecode 1116", Loc.I.F("ExitCodeFmt", 1116));
        }

        [Fact]
        public void Format_of_an_unknown_key_uses_the_key_as_the_pattern()
        {
            Assert.Equal("Nothing", Loc.I.F("Nothing"));
        }

        [Fact]
        public void Date_and_time_text_split_app_language_and_regional_format()
        {
            // Friday 2026-10-16 15:05.
            var d = new DateTime(2026, 10, 16, 15, 5, 0);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Loc.I.Apply("de");
            Assert.StartsWith("Fr, ", Loc.I.DateText(d));
            Assert.EndsWith("10/16/2026", Loc.I.DateText(d));
            Assert.Equal("3:05 PM", Loc.I.TimeText(d));

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Loc.I.Apply("en");
            Assert.Equal("Fri, 16.10.2026", Loc.I.DateText(d));
            Assert.Equal("15:05", Loc.I.TimeText(d));
        }
    }

    [Collection("window")]
    [Trait("Layer", "Logic")]
    public class LocTests
    {
        [Theory]
        [InlineData("en", "Shut down in 30 minutes", "Shut down in 1 hour", "Cancel timer")]
        [InlineData("de", "In 30 Minuten herunterfahren", "In 1 Stunde herunterfahren", "Timer abbrechen")]
        [InlineData("es", "Apagar en 30 minutos", "Apagar en 1 hora", "Cancelar temporizador")]
        [InlineData("pt", "Desligar em 30 minutos", "Desligar em 1 hora", "Cancelar temporizador")]
        [InlineData("it", "Spegni tra 30 minuti", "Spegni tra 1 ora", "Annulla timer")]
        [InlineData("nl", "Over 30 minuten afsluiten", "Over 1 uur afsluiten", "Timer annuleren")]
        [InlineData("pl", "Wyłącz za 30 minut", "Wyłącz za 1 godzinę", "Anuluj timer")]
        [InlineData("tr", "30 dakika sonra kapat", "1 saat sonra kapat", "Zamanlayıcıyı iptal et")]
        [InlineData("ja", "30分後にシャットダウン", "1時間後にシャットダウン", "タイマーを取り消す")]
        [InlineData("zh", "30 分钟后关机", "1 小时后关机", "取消定时器")]
        public void Jump_list_has_three_localized_tasks(string language, string in30, string in60, string abort)
        {
            var loc = Loc.I;
            var previousLanguage = loc.Language;
            var exePath = typeof(App).Assembly.Location;
            try
            {
                loc.Apply(language);
                var list = JumpListSetup.Build(exePath);
                Assert.Collection(list.JumpItems,
                    item => CheckTask(item, in30, "--shutdown --in 30"),
                    item => CheckTask(item, in60, "--shutdown --in 60"),
                    item => CheckTask(item, abort, "--abort"));
            }
            finally { loc.Apply(previousLanguage); }

            void CheckTask(JumpItem item, string title, string arguments)
            {
                var task = Assert.IsType<JumpTask>(item);
                Assert.Equal(title, task.Title);
                Assert.Equal(arguments, task.Arguments);
                Assert.Equal(exePath, task.ApplicationPath);
                Assert.Equal(exePath, task.IconResourcePath);
                Assert.Equal(0, task.IconResourceIndex);
            }
        }

        [Fact]
        public void Jump_list_tasks_are_commands_the_command_line_accepts()
        {
            var list = JumpListSetup.Build(typeof(App).Assembly.Location);
            var commands = list.JumpItems.Cast<JumpTask>()
                .Select(t => CommandLine.Parse(t.Arguments.Split(' '))).ToArray();

            Assert.All(commands, c => Assert.Null(c.Error));
            Assert.Equal(PowerAction.Shutdown, commands[0].Action);
            Assert.Equal(30, commands[0].CountdownMinutes);
            Assert.Equal(PowerAction.Shutdown, commands[1].Action);
            Assert.Equal(60, commands[1].CountdownMinutes);
            Assert.True(commands[2].Abort);
        }

        [Theory]
        [InlineData("en", "Today", "Tomorrow")]
        [InlineData("de", "Heute", "Morgen")]
        [InlineData("es", "Hoy", "Mañana")]
        [InlineData("pt", "Hoje", "Amanhã")]
        [InlineData("it", "Oggi", "Domani")]
        [InlineData("nl", "Vandaag", "Morgen")]
        [InlineData("pl", "Dzisiaj", "Jutro")]
        [InlineData("tr", "Bugün", "Yarın")]
        [InlineData("ja", "今日", "明日")]
        [InlineData("zh", "今天", "明天")]
        public void Relative_dates_use_local_calendar_days(string language, string today, string tomorrow)
        {
            var loc = Loc.I;
            var previousLanguage = loc.Language;
            var now = new DateTime(2026, 10, 31, 23, 59, 0);
            var dayAfterTomorrow = now.Date.AddDays(2);
            try
            {
                loc.Apply(language);
                Assert.Equal(today, loc.RelativeDateText(now.Date, now));
                Assert.Equal(tomorrow, loc.RelativeDateText(now.Date.AddDays(1), now));
                Assert.Equal(loc.DateText(dayAfterTomorrow), loc.RelativeDateText(dayAfterTomorrow, now));
            }
            finally { loc.Apply(previousLanguage); }
        }

        static string ProjectRoot()
        {
            // The test assembly, not the app domain: the test host runs without a domain of its own.
            var dir = Path.GetDirectoryName(typeof(LocTests).Assembly.Location);
            while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "Shutdown")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return dir;
        }

        [Fact]
        public void Every_locale_has_the_same_keys_both_ways()
        {
            var en = Loc.LoadTable("en");
            Assert.True(en.Count > 40);
            foreach (var lang in Loc.Languages)
            {
                var table = Loc.LoadTable(lang);
                Assert.True(en.Keys.Except(table.Keys).Count() == 0, lang + " lacks " + string.Join(", ", en.Keys.Except(table.Keys)));
                Assert.True(table.Keys.Except(en.Keys).Count() == 0, lang + " has extra " + string.Join(", ", table.Keys.Except(en.Keys)));
            }
        }

        [Fact]
        public void Values_are_filled_and_placeholders_match()
        {
            var en = Loc.LoadTable("en");
            foreach (var lang in Loc.Languages)
            foreach (var key in en.Keys)
            {
                var other = Loc.LoadTable(lang);
                Assert.False(string.IsNullOrWhiteSpace(en[key]), "en " + key);
                Assert.False(string.IsNullOrWhiteSpace(other[key]), lang + " " + key);
                string placeholders = key.StartsWith("Installer", StringComparison.Ordinal) ? @"%\d+|%n" : @"\{\d\}";
                var pe = Regex.Matches(en[key], placeholders).Cast<Match>().Select(m => m.Value).OrderBy(x => x);
                var pd = Regex.Matches(other[key], placeholders).Cast<Match>().Select(m => m.Value).OrderBy(x => x);
                Assert.True(pe.SequenceEqual(pd), lang + " " + key + ": placeholders differ from English");
                // The product name is never translated.
                if (Regex.IsMatch(en[key], @"\bShutdown\b") && key != "PendingShutdown")
                    Assert.True(other[key].Contains("Shutdown"), lang + " " + key + ": product name missing");
                Assert.True(other[key] == other[key].Trim(), lang + " " + key + ": stray whitespace");
            }
        }

        [Fact]
        public void Every_key_is_used_in_the_source()
        {
            var dir = ProjectRoot();
            var src = string.Concat(Directory.GetFiles(Path.Combine(dir, "src", "Shutdown"), "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
                .Select(File.ReadAllText));
            var installer = File.ReadAllText(Path.Combine(dir, "installer", "Shutdown.iss"))
                + File.ReadAllText(Path.Combine(dir, "tools", "build-installer.ps1"));
            var unused = Loc.LoadTable("en").Keys.Where(k => k.StartsWith("Installer", StringComparison.Ordinal)
                ? !installer.Contains("'" + k + "'") && !installer.Contains("{cm:" + k + "}")
                : !src.Contains("\"" + k + "\"") && !src.Contains("[" + k + "]")).ToList();
            Assert.Empty(unused);
        }

        [Fact]
        public void Installer_language_switches_match_the_app_language_codes()
        {
            var script = File.ReadAllText(Path.Combine(ProjectRoot(), "installer", "Shutdown.iss"));
            var languages = Regex.Matches(script, "^Name: \"([^\"]+)\"; MessagesFile:", RegexOptions.Multiline)
                .Cast<Match>().Select(m => m.Groups[1].Value);
            Assert.Equal(Loc.Languages, languages);
        }

        [Theory]
        [InlineData("en", "Also delete the Shutdown settings and logs?")]
        [InlineData("de", "Auch die Einstellungen und Protokolle von Shutdown löschen?")]
        [InlineData("es", "¿Eliminar también la configuración y los registros de Shutdown?")]
        [InlineData("ja", "Shutdownの設定とログも削除しますか?")]
        public void Installer_displays_the_expected_uninstall_opt_in(string language, string caption)
        {
            Assert.Equal(caption, Loc.LoadTable(language)["InstallerDeleteAppData"]);
        }

        [Fact]
        public void Installer_warns_in_every_language_before_an_uninstall_with_another_account()
        {
            string english = Loc.LoadTable("en")["InstallerOtherAccount"];
            foreach (string code in Loc.Languages)
            {
                string text = Loc.LoadTable(code)["InstallerOtherAccount"];
                Assert.Contains("%n%n", text);
                if (code != "en") Assert.NotEqual(english, text);
            }
        }

        [Fact]
        public void No_dashes_in_ui_text()
        {
            foreach (var lang in Loc.Languages)
                foreach (var v in Loc.LoadTable(lang).Values)
                {
                    Assert.DoesNotContain((char)0x2014, v);
                    Assert.DoesNotContain((char)0x2013, v);
                    Assert.DoesNotContain((char)0x2012, v);
                    Assert.DoesNotContain((char)0x2015, v);
                }
        }
    }
}
