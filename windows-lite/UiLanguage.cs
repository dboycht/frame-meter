using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

internal static class UiLanguage
{
    static readonly Lazy<Dictionary<string, string>> English = new Lazy<Dictionary<string, string>>(LoadEnglish);
    internal static bool IsEnglish { get; private set; }

    internal static string CodeOrSystem(string code) { return code == "zh" || code == "en" ? code : ""; }

    internal static bool UsesEnglish(string code, string systemLanguage)
    {
        string preference = CodeOrSystem(code);
        return preference == "en" || (preference == "" && !string.Equals(systemLanguage, "zh", StringComparison.OrdinalIgnoreCase));
    }

    internal static void Apply(string code) { IsEnglish = UsesEnglish(code, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName); }

    internal static string Text(string chinese)
    {
        return IsEnglish && English.Value.TryGetValue(chinese, out var english) ? english : chinese;
    }

    internal static string Format(string chinese, string value) { return string.Format(Text(chinese), value); }

    static Dictionary<string, string> LoadEnglish()
    {
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var stream = typeof(UiLanguage).Assembly.GetManifestResourceStream("FrameMeter.en.tsv")) {
            if (stream == null) return strings;
            using (var reader = new StreamReader(stream)) {
                string line;
                while ((line = reader.ReadLine()) != null) {
                    int separator = line.IndexOf('\t');
                    if (separator > 0) strings[line.Substring(0, separator)] = line.Substring(separator + 1);
                }
            }
        }
        return strings;
    }
}
