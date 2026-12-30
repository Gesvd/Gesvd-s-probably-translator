using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepSpaceTranslation
{
    public sealed partial class TranslationMod : IMod
    {
        internal const string PilotId = "gesvd.deep-space-translation.pilot";
        private readonly TranslationOverlay overlay = new TranslationOverlay();
        private readonly Dictionary<string, ConfigEntry<bool>> targetSettings =
            new Dictionary<string, ConfigEntry<bool>>(StringComparer.Ordinal);
        private string modId;
        private ModLog log;
        private LoadedMod pack;
        private ModConfig config;
        private ConfigEntry<bool> enabled;
        private TranslationStore store;

        public void Init(ModManifest manifest)
        {
            modId = manifest.ID;
            log = new ModLog(manifest);
            config = ModHelper.GetConfig(modId);
            enabled = config.Define("enabled", true, "补译设置", () => "启用模组补译",
                () => "用已保存译文和预置词表补齐所选模组缺少的译文。关闭后撤销本轮补译。");
        }

        public void OnEnable()
        {
            ModHook.OnModAssetsLoaded += OnAssetsLoaded;
            ModHook.OnModConfigApplied += OnConfigApplied;
            TranslationWorkbench.Bind(this);
        }

        public void OnDisable()
        {
            CancelTranslation();
            StopConnectionTest();
            ModHook.OnModAssetsLoaded -= OnAssetsLoaded;
            ModHook.OnModConfigApplied -= OnConfigApplied;
            TranslationWorkbench.Unbind(this);
            overlay.Restore();
            pack = null;
            store = null;
            SessionKey = "";
        }

        private void OnAssetsLoaded(LoadedMod mod)
        {
            if (mod.Manifest.ID == modId)
            {
                if (pack == null)
                    store = new TranslationStore(modId);
                pack = mod;
                foreach (LoadedMod target in ModLoader.Mods)
                    RegisterAndApply(target);
                return;
            }

            RegisterAndApply(mod);
        }

        private bool IsTarget(LoadedMod target) => target.Manifest.ID != modId && target.IsEnabled
            && TranslationLanguages.Codes.Any(language => TranslationLanguages.Locales(language)
                .Any(locale => target.Localization.TryGetValue(locale, out var table) && table.Count > 0));

        private void RegisterAndApply(LoadedMod target)
        {
            if (pack == null || !IsTarget(target))
                return;

            string id = target.Manifest.ID;
            if (!targetSettings.ContainsKey(id))
            {
                string label = target.Manifest.Name ?? id;
                targetSettings.Add(id, config.Define("target." + id, true, "目标模组", () => label));
            }

            ApplyTo(target);
        }

        private void OnConfigApplied(string changedModId)
        {
            if (changedModId == modId)
                Reapply();
        }

        private void Reapply()
        {
            overlay.Restore();
            foreach (LoadedMod target in ModLoader.Mods)
                ApplyTo(target);
        }

        private void ApplyTo(LoadedMod target)
        {
            string targetId = target.Manifest.ID;
            if (pack == null || !enabled.Value || !IsTarget(target)
                || !IsTargetSelected(targetId))
                return;

            var saved = new List<(string Id, string Key, string Source, string Target)>();
            foreach (string record in store.Keys)
                if (TranslationLanguages.TryDecode(record, out var entry) && entry.ModId == targetId)
                    saved.Add((record, entry.Key, entry.Source, entry.Target));

            int applied = 0;
            foreach (var entry in saved.OrderBy(item => item.Source == SourceLanguage && item.Target == TargetLanguage
                ? 0 : item.Source == TranslationLanguages.DefaultSource ? 1 : 2).ThenBy(item => item.Id, StringComparer.Ordinal))
            {
                if (!TryGetSource(target, entry.Key, entry.Source, out string locale, out string source))
                    continue;
                string text = store.Find(entry.Id, source);
                if (text != null && ApplyLocalized(target, entry.Key, source, text, locale, entry.Target))
                    applied++;
            }

            foreach (var entry in Sources(target, TranslationLanguages.DefaultSource))
            {
                string text = GetPreset(targetId + ":" + entry.Key, entry.Source);
                if (text != null && ApplyLocalized(target, entry.Key, entry.Source, text, entry.Locale, TranslationLanguages.DefaultTarget))
                    applied++;
            }

            if (applied > 0)
                log.Log($"{targetId}: applied {applied} translated entries.");
        }

        private bool HasSupportedPair => TranslationLanguages.Contains(store?.SourceLanguage)
            && TranslationLanguages.Contains(store?.TargetLanguage);
        internal string SourceLanguage => HasSupportedPair ? store.SourceLanguage : TranslationLanguages.DefaultSource;
        internal string TargetLanguage => HasSupportedPair ? store.TargetLanguage : TranslationLanguages.DefaultTarget;

        internal string SetLanguages(string source, string target)
        {
            if (store == null) return "正在加载翻译器。";
            if (Job.Running) return "任务结束后可以更改语言。";
            if (!TranslationLanguages.Contains(source) || !TranslationLanguages.Contains(target) || source == target)
                return "请选择不同的原文语言和目标语言。";

            string error = store.SaveLanguages(source, target);
            if (error == null) Reapply();
            return error;
        }

        internal List<(string Id, string Name)> GetTargets() => ModLoader.Mods.Where(IsTarget)
            .Select(mod => (Id: mod.Manifest.ID, Name: mod.Manifest.Name ?? mod.Manifest.ID))
            .OrderBy(target => target.Name, StringComparer.CurrentCulture).ToList();

        internal bool IsTargetSelected(string id) => targetSettings.TryGetValue(id, out var setting) && setting.Value;

        internal string SaveTargetSelection(IReadOnlyCollection<string> selectedIds)
        {
            if (pack == null)
                return "正在加载翻译器。";
            if (Job.Running)
                return "任务结束后可以应用新的模组选择。";

            var selected = new HashSet<string>(selectedIds, StringComparer.Ordinal);
            var targets = GetTargets().Select(target => target.Id).Where(targetSettings.ContainsKey).ToList();
            if (selected.Except(targets, StringComparer.Ordinal).Any())
                return "可选模组已变化，请重新打开工作台。";

            foreach (string id in targets)
            {
                var entry = targetSettings[id];
                bool value = selected.Contains(id);
                if (entry.Value != value)
                    entry.Set(value);
            }

            config.Save();
            Reapply();
            return null;
        }

        internal List<TranslationRow> Scan(string targetId)
        {
            var rows = new List<TranslationRow>();
            var target = FindTarget(targetId);
            if (target == null)
                return rows;

            string sourceLanguage = SourceLanguage;
            string targetLanguage = TargetLanguage;
            foreach (var entry in Sources(target, sourceLanguage).OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (HasNativeTranslation(target, entry.Key, targetLanguage))
                    continue;

                string key = TranslationLanguages.RecordKey(targetId, entry.Key, sourceLanguage, targetLanguage);
                string custom = store.Find(key, entry.Source, out bool automatic);
                rows.Add(new TranslationRow(entry.Key, entry.Source, custom ?? GetPreset(key, entry.Source) ?? "", custom != null, automatic));
            }

            return rows;
        }

        internal string SaveTranslation(string targetId, string key, string source, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "请输入译文。";
            if (string.IsNullOrWhiteSpace(source) || !TranslationOverlay.IsCompatible(source, text))
                return "译文必须保留原文的占位符和格式标签。";

            return SaveEdit(targetId, key, source, text);
        }

        internal string ResetTranslation(string targetId, string key, string source) => SaveEdit(targetId, key, source, null);

        private string SaveEdit(string targetId, string key, string source, string text)
        {
            var target = FindTarget(targetId);
            if (target == null || !TryGetSource(target, key, SourceLanguage, out _, out string currentSource)
                || !string.Equals(currentSource, source, StringComparison.Ordinal))
                return "目标或原文已变更，请刷新条目。";
            if (HasNativeTranslation(target, key, TargetLanguage))
                return "目标模组已经提供该语言的译文。";

            string error = store.Save(TranslationLanguages.RecordKey(targetId, key, SourceLanguage, TargetLanguage), source, text);
            if (error == null)
                Reapply();
            return error;
        }

        private LoadedMod FindTarget(string id) => pack == null ? null : ModLoader.Mods.Find(mod => mod.Manifest.ID == id && IsTarget(mod));

        private IEnumerable<(string Key, string Source, string Locale)> Sources(LoadedMod target, string language)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string locale in TranslationLanguages.Locales(language))
            {
                if (!target.Localization.TryGetValue(locale, out var table)) continue;
                foreach (var item in table)
                    if (!string.IsNullOrWhiteSpace(item.Value) && !overlay.HasOwnTranslation(table, item.Key, item.Value) && seen.Add(item.Key))
                        yield return (item.Key, item.Value, locale);
            }
        }

        private bool TryGetSource(LoadedMod target, string key, string language, out string locale, out string source)
        {
            foreach (string alias in TranslationLanguages.Locales(language))
            {
                if (target.Localization.TryGetValue(alias, out var table) && table.TryGetValue(key, out source)
                    && !string.IsNullOrWhiteSpace(source) && !overlay.HasOwnTranslation(table, key, source))
                {
                    locale = alias;
                    return true;
                }
            }

            locale = source = null;
            return false;
        }

        private bool HasNativeTranslation(LoadedMod target, string key, string language) => TranslationLanguages.Locales(language)
            .Any(locale => target.Localization.TryGetValue(locale, out var table) && table.TryGetValue(key, out string text)
                && !overlay.HasOwnTranslation(table, key, text));

        private bool ApplyLocalized(LoadedMod target, string key, string source, string text, string sourceLocale, string outputLanguage)
        {
            if (HasNativeTranslation(target, key, outputLanguage)) return false;
            bool applied = false;
            foreach (string locale in TranslationLanguages.Locales(outputLanguage))
                applied |= overlay.TryApply(target.Localization, key, source, text, sourceLocale, locale);
            return applied;
        }

        private string GetPreset(string key, string source) => pack.Localization.TryGetValue("en", out var originals)
            && originals.TryGetValue(key, out string expected) && string.Equals(expected, source, StringComparison.Ordinal)
            && pack.Localization.TryGetValue("zh", out var chinese) && chinese.TryGetValue(key, out string text)
            && !string.IsNullOrWhiteSpace(text) && TranslationOverlay.IsCompatible(source, text) ? text : null;
    }
}
