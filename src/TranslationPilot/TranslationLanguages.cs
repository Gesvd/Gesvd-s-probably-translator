using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepSpaceTranslation
{
    internal static class TranslationLanguages
    {
        internal const string DefaultSource = "en";
        internal const string DefaultTarget = "zh";

        private static readonly Dictionary<string, (string Name, string[] Locales)> Languages =
            new Dictionary<string, (string, string[])>(StringComparer.Ordinal)
            {
                ["en"] = ("英语", new[] { "en" }),
                ["zh"] = ("简体中文", new[] { "zh", "zh-Hans", "zh-CN" }),
                ["ja"] = ("日语", new[] { "ja" }),
                ["ko"] = ("韩语", new[] { "ko" }),
                ["fr"] = ("法语", new[] { "fr" }),
                ["de"] = ("德语", new[] { "de" }),
                ["es"] = ("西班牙语", new[] { "es" }),
                ["pt"] = ("葡萄牙语", new[] { "ptBR", "pt-BR", "pt" }),
                ["ru"] = ("俄语", new[] { "ru" })
            };

        internal static IReadOnlyList<string> Codes { get; } = Languages.Keys.ToArray();
        internal static string Name(string code) => Languages[code].Name;
        internal static IReadOnlyList<string> Locales(string code) => Languages[code].Locales;
        internal static bool Contains(string code) => code != null && Languages.ContainsKey(code);

        internal static string RecordKey(string modId, string key, string source, string target) =>
            source == DefaultSource && target == DefaultTarget ? modId + ":" + key : $":{source}>{target}|{modId}:{key}";

        internal static bool TryDecode(string recordKey, out (string ModId, string Key, string Source, string Target) entry)
        {
            entry = default;
            if (string.IsNullOrEmpty(recordKey))
                return false;

            string source = DefaultSource;
            string target = DefaultTarget;
            int offset = 0;
            if (recordKey[0] == ':')
            {
                int pivot = recordKey.IndexOf('>', 1);
                int end = recordKey.IndexOf('|', 1);
                if (pivot <= 1 || end <= pivot + 1)
                    return false;
                source = recordKey.Substring(1, pivot - 1);
                target = recordKey.Substring(pivot + 1, end - pivot - 1);
                if (!Contains(source) || !Contains(target) || source == target)
                    return false;
                offset = end + 1;
            }

            int separator = recordKey.IndexOf(':', offset);
            if (separator <= offset || separator >= recordKey.Length - 1)
                return false;

            entry = (recordKey.Substring(offset, separator - offset), recordKey.Substring(separator + 1), source, target);
            return true;
        }
    }
}
