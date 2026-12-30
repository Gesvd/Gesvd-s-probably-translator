using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DeepSpaceTranslation
{
    internal sealed class TranslationRow
    {
        internal TranslationRow(string key, string source, string text, bool hasCustom, bool automatic = false)
        {
            Key = key;
            Source = source;
            Text = text;
            HasCustom = hasCustom;
            Automatic = automatic;
        }

        internal string Key { get; }
        internal string Source { get; }
        internal string Text { get; }
        internal bool HasCustom { get; }
        internal bool Automatic { get; }
    }

    internal sealed class ProviderOptions
    {
        internal const string LocalKind = "rimlingo";
        internal const string LocalEndpoint = "http://127.0.0.1:17861/runtime-translator/translate";

        public string Kind { get; set; } = LocalKind;
        public string Endpoint { get; set; } = LocalEndpoint;
        public string Model { get; set; } = "";
        public int BatchSize { get; set; } = 6;
    }

    internal sealed class TranslationRecord
    {
        public string Key { get; set; }
        public string Source { get; set; }
        public string Text { get; set; }
        public bool Automatic { get; set; }
    }

    internal sealed class TranslationStore
    {
        internal const string ExportFile = "translations.export.json";
        internal const string ImportFile = "translations.import.json";
        private static readonly string[] Slots = { "translations.0.json", "translations.1.json" };
        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            MaxDepth = 16
        };
        private readonly string modId;
        private Document current = new Document { Entries = new Dictionary<string, Entry>(StringComparer.Ordinal) };
        private int activeSlot = -1;
        private bool unreadable;

        internal TranslationStore(string modId)
        {
            this.modId = modId;

            for (int slot = 0; slot < Slots.Length; slot++)
            {
                try
                {
                    string json = ModHelper.ReadModDataFileText(modId, Slots[slot]);
                    if (json == null)
                        continue;

                    var snapshot = JsonConvert.DeserializeObject<Document>(json, SerializerSettings);
                    if (snapshot == null || snapshot.Revision <= 0 || snapshot.Entries == null
                        || snapshot.Entries.Any(item => !HasText(item.Value)))
                    {
                        unreadable = true;
                        continue;
                    }

                    if (snapshot.Revision > current.Revision)
                    {
                        snapshot.Glossary = snapshot.Glossary?.Where(term => !string.IsNullOrWhiteSpace(term.Key)
                                && !string.IsNullOrWhiteSpace(term.Value))
                            .ToDictionary(term => term.Key, term => term.Value, StringComparer.Ordinal)
                            ?? new Dictionary<string, string>(StringComparer.Ordinal);
                        if (!IsValidProvider(snapshot.Provider))
                            snapshot.Provider = new ProviderOptions();
                        if (!IsLanguagePair(snapshot.SourceLanguage, snapshot.TargetLanguage))
                        {
                            snapshot.SourceLanguage = "en";
                            snapshot.TargetLanguage = "zh";
                        }
                        current = snapshot;
                        activeSlot = slot;
                    }
                }
                catch (Exception error) when (IsStorageError(error))
                {
                    unreadable = true;
                }
            }
        }

        internal IReadOnlyDictionary<string, string> Glossary => new ReadOnlyDictionary<string, string>(current.Glossary);
        internal ProviderOptions Provider => CopyProvider(current.Provider);
        internal IEnumerable<string> Keys => current.Entries.Keys;
        internal string SourceLanguage => current.SourceLanguage;
        internal string TargetLanguage => current.TargetLanguage;

        internal string Find(string key, string source) => Find(key, source, out _);

        internal string Find(string key, string source, out bool automatic)
        {
            automatic = false;
            if (!current.Entries.TryGetValue(key, out Entry entry)
                || !string.Equals(entry.Source, source, StringComparison.Ordinal)
                || !TranslationOverlay.IsCompatible(source, entry.Text))
                return null;

            automatic = entry.Automatic;
            return entry.Text;
        }

        internal bool HasManualRecord(string key) => current.Entries.TryGetValue(key, out Entry entry) && !entry.Automatic;

        internal string Save(string key, string source, string text)
        {
            if (!IsKey(key) || (text != null && !IsValidText(source, text)))
                return "译文的键、原文或格式无效。";
            if (text == null && !current.Entries.ContainsKey(key))
                return null;

            var entries = new Dictionary<string, Entry>(current.Entries, StringComparer.Ordinal);
            if (text == null)
                entries.Remove(key);
            else
                entries[key] = new Entry { Source = source, Text = text };
            return Commit(entries: entries);
        }

        internal string SaveBatch(IReadOnlyList<TranslationRecord> entries)
        {
            Dictionary<string, Entry> updated = null;
            foreach (TranslationRecord entry in entries)
            {
                if (entry == null || !IsKey(entry.Key) || !IsValidText(entry.Source, entry.Text))
                    return "批量译文含有无效的键或格式，未保存本批译文。";
                if (HasManualRecord(entry.Key))
                    continue;

                if (updated == null)
                    updated = new Dictionary<string, Entry>(current.Entries, StringComparer.Ordinal);
                updated[entry.Key] = new Entry { Source = entry.Source, Text = entry.Text, Automatic = true };
            }

            return updated == null ? null : Commit(entries: updated);
        }

        internal string SaveTerm(string source, string text)
        {
            if (string.IsNullOrWhiteSpace(source) || (text != null && string.IsNullOrWhiteSpace(text)))
                return "请输入原文术语和译法。";

            var terms = new Dictionary<string, string>(current.Glossary, StringComparer.Ordinal);
            if (text == null)
            {
                if (!terms.Remove(source))
                    return null;
            }
            else
                terms[source] = text;

            return Commit(glossary: terms);
        }

        internal string SaveProvider(ProviderOptions options)
        {
            if (!IsValidProvider(options))
                return "翻译服务类型、地址或批次大小无效。";

            return Commit(provider: CopyProvider(options));
        }

        internal string SaveLanguages(string source, string target)
        {
            if (!IsLanguagePair(source, target))
                return "请选择两个不同的有效语言。";

            return source == SourceLanguage && target == TargetLanguage
                ? null : Commit(sourceLanguage: source, targetLanguage: target);
        }

        internal string Export(out int count)
        {
            count = 0;
            if (unreadable && activeSlot < 0)
                return "现有译文文件无法读取，已保留原文件。";

            var entries = current.Entries.Where(item => IsKey(item.Key) && IsValidText(item.Value.Source, item.Value.Text))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            int version = entries.Keys.Any(key => key[0] == ':') ? 2 : 1;
            try
            {
                ModHelper.WriteModDataFileText(modId, ExportFile,
                    JsonConvert.SerializeObject(new Exchange { Version = version, Entries = entries }, Formatting.Indented, SerializerSettings));
            }
            catch (Exception error) when (IsStorageError(error))
            {
                return "无法写入导出文件，已保存的译文仍可使用。";
            }

            count = entries.Count;
            return null;
        }

        internal string Import(out int count)
        {
            count = 0;
            Exchange exchange;
            try
            {
                string json = ModHelper.ReadModDataFileText(modId, ImportFile);
                if (json == null)
                    return "未找到译文导入文件。";
                exchange = JsonConvert.DeserializeObject<Exchange>(json, SerializerSettings);
            }
            catch (Exception error) when (IsStorageError(error))
            {
                return "无法读取译文导入文件。";
            }

            if (exchange == null || (exchange.Version != 1 && exchange.Version != 2) || exchange.Entries == null
                || exchange.Entries.Any(item => !IsKey(item.Key, exchange.Version == 2) || !HasText(item.Value)
                    || !IsValidText(item.Value.Source, item.Value.Text)))
                return "导入文件版本、键或译文格式无效，未导入。";

            var updated = new Dictionary<string, Entry>(current.Entries, StringComparer.Ordinal);
            foreach (var item in exchange.Entries)
                updated.TryAdd(item.Key, item.Value);

            int added = updated.Count - current.Entries.Count;
            if (added == 0)
                return null;

            string message = Commit(entries: updated);
            if (message == null)
                count = added;
            return message;
        }

        private string Commit(Dictionary<string, Entry> entries = null, Dictionary<string, string> glossary = null,
            ProviderOptions provider = null, string sourceLanguage = null, string targetLanguage = null)
        {
            if (unreadable && activeSlot < 0)
                return "现有译文文件无法读取，已保留原文件。";
            if (current.Revision == long.MaxValue)
                return "译文文件的版本号超出范围，已保留原文件。";

            var next = new Document
            {
                Revision = current.Revision + 1,
                Entries = entries ?? current.Entries,
                Glossary = glossary ?? current.Glossary,
                Provider = provider ?? current.Provider,
                SourceLanguage = sourceLanguage ?? current.SourceLanguage,
                TargetLanguage = targetLanguage ?? current.TargetLanguage
            };

            // Write to the other slot so an interrupted write leaves the last saved translation set readable.
            int slot = activeSlot == 0 ? 1 : 0;
            try
            {
                ModHelper.WriteModDataFileText(modId, Slots[slot], JsonConvert.SerializeObject(next, SerializerSettings));
            }
            catch (Exception error) when (IsStorageError(error))
            {
                return "保存译文失败，已有译文仍可使用。";
            }

            activeSlot = slot;
            current = next;
            return null;
        }

        private static bool IsKey(string key, bool allowLanguagePair = true)
        {
            if (string.IsNullOrEmpty(key))
                return false;

            int modStart = 0;
            if (key[0] == ':')
            {
                // A leading colon could never be written by the legacy modId:key format.
                int direction = key.IndexOf('>', 1);
                int pairEnd = key.IndexOf('|', 1);
                if (!allowLanguagePair || direction <= 1 || pairEnd <= direction + 1)
                    return false;

                string source = key.Substring(1, direction - 1);
                string target = key.Substring(direction + 1, pairEnd - direction - 1);
                if (!IsLanguagePair(source, target) || (source == "en" && target == "zh"))
                    return false;

                modStart = pairEnd + 1;
            }

            int separator = key.IndexOf(':', modStart);
            return separator > modStart && !string.IsNullOrWhiteSpace(key.Substring(modStart, separator - modStart))
                && !string.IsNullOrWhiteSpace(key.Substring(separator + 1));
        }

        private static bool IsLanguagePair(string source, string target) =>
            source != target && IsLanguageCode(source) && IsLanguageCode(target);

        private static bool IsLanguageCode(string code)
        {
            if (string.IsNullOrEmpty(code) || code.Length > 32)
                return false;

            var tags = code.Split('-');
            return tags[0].Length >= 2 && tags[0].Length <= 3 && tags[0].All(IsLowerAsciiLetter)
                && tags.Skip(1).All(tag => tag.Length >= 2 && tag.Length <= 8
                    && tag.All(character => IsLowerAsciiLetter(character) || (character >= '0' && character <= '9')));
        }

        private static bool IsLowerAsciiLetter(char character) => character >= 'a' && character <= 'z';

        private static bool HasText(Entry entry) => entry != null && !string.IsNullOrWhiteSpace(entry.Source)
            && !string.IsNullOrWhiteSpace(entry.Text);

        private static bool IsValidText(string source, string text) => !string.IsNullOrWhiteSpace(source)
            && !string.IsNullOrWhiteSpace(text) && TranslationOverlay.IsCompatible(source, text);

        private static bool IsValidProvider(ProviderOptions options) => options != null
            && (options.Kind == "libre" || options.Kind == "openai" || options.Kind == "rimlingo")
            && options.BatchSize >= 1 && options.BatchSize <= 32
            && Uri.TryCreate(options.Endpoint, UriKind.Absolute, out Uri uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment);

        private static ProviderOptions CopyProvider(ProviderOptions options) => new ProviderOptions
        {
            Kind = options.Kind,
            Endpoint = options.Endpoint,
            Model = options.Model ?? "",
            BatchSize = options.BatchSize
        };

        private static bool IsStorageError(Exception error) => error is IOException || error is UnauthorizedAccessException
            || error is JsonException;

        private sealed class Document
        {
            public long Revision { get; set; }
            public Dictionary<string, Entry> Entries { get; set; }
            public Dictionary<string, string> Glossary { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public ProviderOptions Provider { get; set; } = new ProviderOptions();
            public string SourceLanguage { get; set; } = "en";
            public string TargetLanguage { get; set; } = "zh";
        }

        private sealed class Exchange
        {
            public int Version { get; set; }
            public Dictionary<string, Entry> Entries { get; set; }
        }

        private sealed class Entry
        {
            public string Source { get; set; }
            public string Text { get; set; }
            public bool Automatic { get; set; }
        }
    }
}
