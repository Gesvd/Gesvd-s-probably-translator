using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeepSpaceTranslation
{
    internal sealed class TranslationText
    {
        private static readonly Regex VisibleLetters = new Regex(@"\p{L}");
        private const string MarkerPattern = @"__RT_TOKEN_\d+__";
        private static readonly Regex Marker = new Regex(MarkerPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly string source;
        private readonly List<(string Marker, string Text)> replacements = new List<(string, string)>();

        internal string RequestText { get; }
        internal bool NeedsTranslation { get; }

        internal TranslationText(string source, IReadOnlyDictionary<string, string> glossary)
        {
            this.source = source;

            string terms = string.Join("|", glossary.Keys.OrderByDescending(term => term.Length).Select(term =>
                (IsWordCharacter(term[0]) ? @"(?<![\p{L}\p{N}_])" : "") + Regex.Escape(term)
                + (IsWordCharacter(term[term.Length - 1]) ? @"(?![\p{L}\p{N}_])" : "")));
            string pattern = MarkerPattern + "|" + TranslationOverlay.FormatPattern + "|" + TranslationOverlay.RichTagPattern;
            if (terms.Length > 0)
                pattern += "|(?<term>" + terms + ")";

            int next = 0;
            RequestText = Regex.Replace(source, pattern, match =>
            {
                string token;
                do { token = "__RT_TOKEN_" + (next++).ToString(System.Globalization.CultureInfo.InvariantCulture) + "__"; }
                while (source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
                string text = match.Groups["term"].Success && glossary.TryGetValue(match.Value, out string translated)
                    ? translated : match.Value;
                replacements.Add((token, text));
                return token;
            }, RegexOptions.CultureInvariant);

            NeedsTranslation = VisibleLetters.IsMatch(RemoveMarkers(RequestText));
        }

        internal string Restore(string translated)
        {
            if (!HasIntactMarkers(translated))
                return null;

            string result = translated;
            foreach (var (marker, text) in replacements)
                result = result.Replace(marker, text);

            return !string.Equals(result.Trim(), source.Trim(), StringComparison.Ordinal)
                && TranslationOverlay.IsCompatible(source, result) ? result : null;
        }

        internal bool HasIntactMarkers(string translated)
        {
            if (string.IsNullOrWhiteSpace(translated))
                return false;
            foreach (var (marker, _) in replacements)
            {
                int first = translated.IndexOf(marker, StringComparison.Ordinal);
                if (first < 0 || translated.IndexOf(marker, first + marker.Length, StringComparison.Ordinal) >= 0)
                    return false;
            }
            return !Marker.IsMatch(RemoveMarkers(translated));
        }

        private string RemoveMarkers(string text)
        {
            foreach (var (marker, _) in replacements)
                text = text.Replace(marker, "");
            return text;
        }

        private static bool IsWordCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';
    }
}
