using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeepSpaceTranslation
{
    internal sealed class TranslationOverlay
    {
        // shortcut: supports numeric composite-format items, extend validation before adding other formatter syntaxes.
        internal const string FormatPattern = @"\{\{|\}\}|\{[0-9]+(?:\s*,\s*-?[0-9]+)?(?::[^{}]*)?\}|[{}]";
        internal const string RichTagPattern = @"</?[a-zA-Z][^<>]*>|<#[0-9a-fA-F]{3,8}>";
        private static readonly Regex FormatToken = new Regex(FormatPattern);
        private static readonly Regex RichTag = new Regex(RichTagPattern);
        private readonly Dictionary<(Dictionary<string, string> Table, string Key), string> added =
            new Dictionary<(Dictionary<string, string>, string), string>();

        internal bool TryApply(Dictionary<string, Dictionary<string, string>> tables, string key, string source, string translation,
            string sourceLocale = "en", string targetLocale = "zh")
        {
            if (sourceLocale == targetLocale || !tables.TryGetValue(sourceLocale, out var original)
                || !original.TryGetValue(key, out var currentSource)
                || string.IsNullOrWhiteSpace(source)
                || !string.Equals(currentSource, source, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(translation))
                return false;

            bool hasTarget = tables.TryGetValue(targetLocale, out var target);
            if ((hasTarget && target.ContainsKey(key)) || !IsCompatible(source, translation))
                return false;

            if (!hasTarget)
            {
                target = new Dictionary<string, string>(original.Comparer);
                tables.Add(targetLocale, target);
            }

            target.Add(key, translation);
            added.Add((target, key), translation);
            return true;
        }

        internal bool HasOwnTranslation(Dictionary<string, string> table, string key, string current) =>
            added.TryGetValue((table, key), out string written) && string.Equals(written, current, StringComparison.Ordinal);

        internal void RestoreEntry(Dictionary<string, string> table, string key)
        {
            if (table.TryGetValue(key, out string text) && HasOwnTranslation(table, key, text))
                table.Remove(key);
            added.Remove((table, key));
        }

        internal void Restore()
        {
            foreach (var entry in added)
            {
                var (table, key) = entry.Key;
                if (table.TryGetValue(key, out string current)
                    && string.Equals(current, entry.Value, StringComparison.Ordinal))
                    table.Remove(key);
            }

            added.Clear();
        }

        internal static bool IsCompatible(string source, string translation)
        {
            var sourceTokens = FormatToken.Matches(source).Cast<Match>().Select(match => match.Value).ToArray();
            var translatedTokens = FormatToken.Matches(translation).Cast<Match>().Select(match => match.Value).ToArray();
            return !sourceTokens.Any(token => token.Length == 1)
                && sourceTokens.OrderBy(token => token, StringComparer.Ordinal)
                    .SequenceEqual(translatedTokens.OrderBy(token => token, StringComparer.Ordinal))
                && RichTag.Matches(source).Cast<Match>().Select(match => match.Value)
                    .SequenceEqual(RichTag.Matches(translation).Cast<Match>().Select(match => match.Value));
        }
    }
}
