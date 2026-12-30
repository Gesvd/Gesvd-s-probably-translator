using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace DeepSpaceTranslation
{
    internal sealed class TranslationWorkbench
    {
        private const string WindowId = TranslationMod.PilotId + ".workbench";
        private const string OpenButtonId = TranslationMod.PilotId + ".open-workbench";
        private static readonly string[] ProviderKinds = { ProviderOptions.LocalKind, "libre", "openai" };
        private static readonly string[] ProviderNames = { "本地引擎（libretranslate）", "LibreTranslate（自有服务）", "OpenAI 兼容" };
        private static TranslationWorkbench active;

        private readonly TranslationMod mod;
        private readonly Dictionary<(string Input, string Output, string ModId, string Key, string Source), string> drafts =
            new Dictionary<(string, string, string, string, string), string>();
        private string selectedTarget;
        private string previewSearch = "";
        private string targetSearch = "";
        private string startError;
        private bool selectionDirty;
        private bool languagesDirty;
        private CustomUIElement taskStatus;
        private CustomUIElement statusDetails;
        private CustomUIElement applyTargets;
        private CustomUIElement applyLanguages;
        private CustomUIElement startTarget;
        private CustomUIElement startAll;
        private CustomUIElement cancel;

        private TranslationWorkbench(TranslationMod mod) => this.mod = mod;

        internal static void Bind(TranslationMod mod)
        {
            active = new TranslationWorkbench(mod);
            mod.JobChanged += active.RefreshJob;
        }

        internal static void Unbind(TranslationMod mod)
        {
            if (active?.mod != mod)
                return;

            mod.JobChanged -= active.RefreshJob;
            active = null;
            var manager = CustomUIManager.Instance;
            if (manager != null)
                manager.CloseWindow(WindowId);
        }

        [HarmonyPatch(typeof(ModConfigWindow), nameof(ModConfigWindow.Open))]
        private static class WorkbenchButtonPatch
        {
            private static void Postfix(LoadedMod __0, CustomUIWindow __result)
            {
                if (active == null || __0?.Manifest?.ID != TranslationMod.PilotId || __result == null)
                    return;

                var manager = CustomUIManager.Instance;
                var applyButton = __result.Get("apply");
                if (manager == null || !CustomUIManager.HasLayer(CustomUIManager.LAYER_MENU) || applyButton == null
                    || !(applyButton.Rect.parent is RectTransform footer))
                    return;

                var builder = new CustomUIBuilder(manager, __result, footer).UseMetaPrefabs();
                builder.AddButton("打开翻译工作台", () => active?.Show(), OpenButtonId);
                builder.Last.SetFixedWidth(160);
                builder.Last.Rect.SetSiblingIndex(applyButton.Rect.GetSiblingIndex());
                CustomUIBuilder.RebuildLayout(footer);
            }
        }

        private void Show()
        {
            var manager = CustomUIManager.Instance;
            if (manager == null || !CustomUIManager.HasLayer(CustomUIManager.LAYER_MENU))
                return;

            var layerRoot = manager.GetLayerRoot(CustomUIManager.LAYER_MENU);
            var viewport = layerRoot != null ? layerRoot.rect.size : Vector2.zero;
            float width = viewport.x > 0f ? Mathf.Clamp(viewport.x - 48f, 1f, 1160f) : 1160f;
            float height = viewport.y > 0f ? Mathf.Clamp(viewport.y - 48f, 1f, 760f) : 760f;
            var existing = manager.GetWindow(WindowId);
            if (existing != null && existing.IsAlive)
            {
                existing.SetSize(width, height);
                existing.Show();
                existing.BringToFront();
                return;
            }

            var targets = mod.GetTargets();
            var builder = CustomUIManager.Window(WindowId, "翻译工作台", CustomUIManager.LAYER_MENU)
                .SetSize(width, height).SetCloseOnEscape();
            var window = builder.Handle;
            selectionDirty = false;
            languagesDirty = false;
            int selected = Math.Max(0, targets.FindIndex(target => target.Id == selectedTarget));
            selectedTarget = targets.Count == 0 ? null : targets[selected].Id;
            CustomUIElement previewStats = null;
            RectTransform preview = null;
            void RefreshTarget()
            {
                if (previewStats?.IsAlive != true || preview == null)
                    return;

                if (selectedTarget == null)
                {
                    previewStats.SetText("没有启用且提供受支持文本的目标模组。");
                }
                else
                {
                    var rows = mod.Scan(selectedTarget);
                    int missing = rows.Count(row => string.IsNullOrWhiteSpace(row.Text));
                    previewStats.SetText($"{TranslationLanguages.Name(mod.SourceLanguage)} → {TranslationLanguages.Name(mod.TargetLanguage)}"
                        + $"，可编辑 {rows.Count} 条，仍缺 {missing} 条译文。");
                }

                RenderRows(manager, window, preview, selectedTarget, 0);
            }

            AddLiteralLabel(builder, "");
            taskStatus = builder.Last;
            taskStatus.SetPreferredSize(-1, 50);

            builder.BeginTabs();
            builder.BeginTab("任务");
            BuildTask(builder, RefreshTarget);
            builder.End();

            builder.BeginTab("模组");
            BuildTargets(builder, manager, window, targets, height);
            builder.End();

            builder.BeginTab("服务");
            BuildProvider(builder);
            builder.End();

            builder.BeginTab("预览");
            startTarget = null;
            if (targets.Count > 0)
            {
                builder.BeginRow().AddLabel("当前模组");
                builder.AddDropdown(targets.ConvertAll(target => target.Name), selected, index =>
                {
                    selectedTarget = targets[index].Id;
                    RefreshTarget();
                    RefreshJob();
                });
                SetLiteralDropdown(builder.Last);
                builder.Last.SetFlexible(1, 0);
                builder.AddButton("翻译当前模组", () => Start(selectedTarget));
                startTarget = builder.Last;
                builder.End();
            }
            AddLiteralLabel(builder, "");
            previewStats = builder.Last;
            builder.BeginRow().AddInput("搜索键名、原文或译文", previewSearch, onTyping: value =>
            {
                previewSearch = value;
                if (preview != null)
                    RenderRows(manager, window, preview, selectedTarget, 0);
            });
            builder.Last.SetFlexible(1, 0);
            builder.AddButton("刷新", RefreshTarget).End();
            preview = builder.BeginColumn().CurrentContainer;
            builder.End().End();

            builder.BeginTab("术语库");
            var glossary = builder.CurrentContainer;
            RenderGlossary(manager, window, glossary);
            builder.End();

            builder.BeginTab("状态");
            BuildFiles(builder, RefreshTarget);
            builder.End().EndTabs();

            RefreshTarget();
            RefreshJob();
            builder.AddButton("关闭", window.Close).Show();
        }

        private void BuildTask(CustomUIBuilder builder, Action refreshPreview)
        {
            var codes = TranslationLanguages.Codes.ToList();
            var names = codes.Select(TranslationLanguages.Name).ToList();
            builder.BeginRow().AddLabel("待翻译语言");
            builder.AddDropdown(names, codes.IndexOf(mod.SourceLanguage));
            var input = builder.Last;
            builder.AddLabel("目标语言");
            builder.AddDropdown(names, codes.IndexOf(mod.TargetLanguage));
            var output = builder.Last;
            CustomUIElement languageStatus = null;
            builder.AddButton("应用语言选择", () =>
            {
                string error = mod.SetLanguages(codes[input.GetIndex()], codes[output.GetIndex()]);
                if (error != null)
                {
                    languageStatus.SetText(error);
                    return;
                }
                languagesDirty = false;
                startError = null;
                languageStatus.SetText("已应用语言选择。");
                refreshPreview();
                RefreshJob();
            });
            applyLanguages = builder.Last;
            builder.End();
            AddLiteralLabel(builder, "");
            languageStatus = builder.Last;

            void LanguageDraftChanged(int _)
            {
                languagesDirty = codes[input.GetIndex()] != mod.SourceLanguage || codes[output.GetIndex()] != mod.TargetLanguage;
                languageStatus.SetText(languagesDirty ? "语言选择尚未应用。" : "");
                RefreshJob();
            }

            input.OnDropdown(LanguageDraftChanged);
            output.OnDropdown(LanguageDraftChanged);

            builder.AddLabel("非英语语言之间通过英语中转。原文取自模组提供的对应语言表。");
            builder.AddLabel("在「模组」页勾选并应用待译模组后开始任务。");
            builder.BeginRow().AddButton("翻译勾选模组", () => Start(null));
            startAll = builder.Last;
            builder.AddButton("取消任务", mod.CancelTranslation).End();
            cancel = builder.Last;
        }

        private void BuildTargets(CustomUIBuilder builder, CustomUIManager manager, CustomUIWindow window,
            List<(string Id, string Name)> targets, float height)
        {
            var selected = new HashSet<string>(targets.Where(target => mod.IsTargetSelected(target.Id)).Select(target => target.Id),
                StringComparer.Ordinal);
            RectTransform content = null;
            CustomUIElement summary = null;

            IEnumerable<(string Id, string Name)> Results()
            {
                string query = targetSearch.Trim();
                return targets.Where(target => Contains(target.Name, query) || Contains(target.Id, query));
            }

            void UpdateSummary(string message = null)
            {
                selectionDirty = targets.Any(target => selected.Contains(target.Id) != mod.IsTargetSelected(target.Id));
                summary.SetText(message ?? $"已勾选 {selected.Count} / {targets.Count} 个模组"
                    + (selectionDirty ? "，尚未应用。" : "。"));
                RefreshJob();
            }

            void RenderMatches()
            {
                if (content == null)
                    return;

                CustomUIBuilder.ClearContainer(content);
                var list = new CustomUIBuilder(manager, window, content).UseMetaPrefabs();
                var matches = Results().ToList();
                if (matches.Count == 0)
                    list.AddLabel(targets.Count == 0 ? "没有启用且提供受支持文本的模组。" : "没有匹配的模组。");

                foreach (var target in matches)
                {
                    string label = target.Name == target.Id ? target.Name : $"{target.Name} ({target.Id})";
                    list.AddToggle(label, selected.Contains(target.Id), value =>
                    {
                        if (value) selected.Add(target.Id);
                        else selected.Remove(target.Id);
                        UpdateSummary();
                    });
                    if (list.Last.text != null)
                        list.Last.text.richText = false;
                }

                CustomUIBuilder.RebuildLayout(content);
            }

            void SetMatches(bool value)
            {
                var ids = Results().Select(target => target.Id);
                if (value) selected.UnionWith(ids);
                else selected.ExceptWith(ids);
                RenderMatches();
                UpdateSummary();
            }

            builder.AddInput("搜索模组名称或 ID", targetSearch, onTyping: value =>
            {
                targetSearch = value ?? "";
                RenderMatches();
            });
            builder.BeginRow().AddButton("勾选搜索结果", () => SetMatches(true));
            builder.AddButton("取消勾选结果", () => SetMatches(false));
            builder.AddButton("应用选择", () =>
            {
                string error = mod.SaveTargetSelection(selected);
                if (error == null)
                    startError = null;
                UpdateSummary(error ?? $"已应用 {selected.Count} 个待译模组。");
            });
            applyTargets = builder.Last;
            builder.End();
            AddLiteralLabel(builder, "");
            summary = builder.Last;
            content = builder.BeginScroll(Mathf.Clamp(height - 300f, 90f, 420f)).CurrentContainer;
            builder.End();
            RenderMatches();
            UpdateSummary();
        }

        private void Start(string target)
        {
            startError = null;
            startError = languagesDirty ? "请先在「任务」页应用语言选择。"
                : selectionDirty ? "请先在「模组」页应用待译模组选择。" : mod.StartTranslation(target);
            RefreshJob();
        }

        private void RefreshJob()
        {
            var job = mod.Job;
            string counts = $"已处理 {job.Completed} / {job.Total}，已保存 {job.Saved}，失败 {job.Failed}";
            string message = startError ?? job.Message;
            if (taskStatus?.IsAlive == true) taskStatus.SetText($"{(job.Running ? "运行中 · " : "")}{counts}\n{message}");
            if (statusDetails?.IsAlive == true) statusDetails.SetText($"{counts}\n{message}");
            if (startTarget?.IsAlive == true) startTarget.SetInteractable(!job.Running);
            if (startAll?.IsAlive == true) startAll.SetInteractable(!job.Running);
            if (cancel?.IsAlive == true) cancel.SetInteractable(job.Running);
            if (applyTargets?.IsAlive == true) applyTargets.SetInteractable(selectionDirty && !job.Running);
            if (applyLanguages?.IsAlive == true) applyLanguages.SetInteractable(languagesDirty && !job.Running);
        }

        private void BuildProvider(CustomUIBuilder builder)
        {
            var current = mod.Provider;
            int index = Math.Max(0, Array.IndexOf(ProviderKinds, current.Kind));
            builder.AddLabel("翻译服务");
            builder.AddDropdown(ProviderNames, index);
            var kind = builder.Last;
            builder.AddLabel("完整请求地址");
            builder.AddInput("请输入完整 API 地址", current.Endpoint);
            var endpoint = builder.Last;
            builder.AddLabel("模型名称（OpenAI 兼容服务）");
            builder.AddInput("模型名", current.Model);
            var model = builder.Last;
            builder.AddLabel("每批条目数");
            builder.AddInput("每批条目数", current.BatchSize.ToString());
            var batch = builder.Last;
            builder.AddLabel("API 密钥（仅本次游戏会话）");
            builder.AddInput("本地服务可留空", mod.SessionKey ?? "");
            var key = builder.Last;
            if (key.input != null)
            {
                key.input.contentType = TMP_InputField.ContentType.Password;
                key.input.ForceLabelUpdate();
            }
            endpoint.OnInputChanged(_ => key.SetString(""));

            AddLiteralLabel(builder, ProviderPath(ProviderKinds[index]));
            var hint = builder.Last;
            kind.OnDropdown(value =>
            {
                bool original = value == index;
                string provider = ProviderKinds[value];
                string address = provider == ProviderOptions.LocalKind ? ProviderOptions.LocalEndpoint : "";
                endpoint.SetString(original ? current.Endpoint : address);
                model.SetString(original ? current.Model : "");
                key.SetString(original ? mod.SessionKey ?? "" : "");
                hint.SetText(ProviderPath(provider));
            });

            ProviderOptions ReadOptions(int batchSize) => new ProviderOptions
            {
                Kind = ProviderKinds[kind.GetIndex()],
                Endpoint = endpoint.GetString().Trim(),
                Model = model.GetString().Trim(),
                BatchSize = batchSize
            };

            CustomUIElement status = null;
            CustomUIElement testButton = null;
            builder.BeginRow().AddButton("保存服务设置", () =>
            {
                if (!int.TryParse(batch.GetString(), out int batchSize))
                {
                    status.SetText("每批条目数须为整数。");
                    return;
                }

                string error = mod.SaveProvider(ReadOptions(batchSize), key.GetString());
                status.SetText(error ?? "服务设置已保存。");
                if (error == null)
                {
                    current = mod.Provider;
                    index = kind.GetIndex();
                }
            });
            builder.AddButton("测试连接", () =>
            {
                var options = ReadOptions(1);
                string testKey = key.GetString();
                testButton.SetInteractable(false);
                status.SetText("正在发送测试句…");
                string error = mod.TestProvider(options, testKey, message =>
                {
                    if (status?.IsAlive != true || testButton?.IsAlive != true)
                        return;

                    var displayed = ReadOptions(1);
                    bool changed = options.Kind != displayed.Kind || options.Endpoint != displayed.Endpoint
                        || options.Model != displayed.Model || testKey != key.GetString();
                    status.SetText(changed ? "服务参数已修改，请重新测试当前设置。" : message);
                    testButton.SetInteractable(true);
                });
                if (error != null)
                {
                    status.SetText(error);
                    testButton.SetInteractable(true);
                }
            });
            testButton = builder.Last;
            builder.End();
            AddLiteralLabel(builder, "");
            status = builder.Last;
            status.SetPreferredSize(-1, 44);
        }

        private static string ProviderPath(string provider)
        {
            switch (provider)
            {
                case "libre": return "自有 LibreTranslate 服务通常使用以 /translate 结尾的地址。";
                case ProviderOptions.LocalKind: return "先运行游戏目录下的 GesvdTranslationEngine\\Start-LocalEngine.cmd，再开始翻译。";
                default: return "OpenAI 兼容服务使用以 /chat/completions 结尾的地址。";
            }
        }

        private void RenderGlossary(CustomUIManager manager, CustomUIWindow window, RectTransform content, string selected = null, string message = null)
        {
            CustomUIBuilder.ClearContainer(content);
            var builder = new CustomUIBuilder(manager, window, content).UseMetaPrefabs();
            var words = mod.Glossary.Keys.OrderBy(word => word, StringComparer.OrdinalIgnoreCase).ToList();
            int index = selected == null ? 0 : words.FindIndex(word => word == selected) + 1;
            string current = index > 0 ? words[index - 1] : "";
            builder.AddLabel($"{words.Count} 个术语，用于英译简中任务。");
            var choices = new List<string> { "新建术语" };
            choices.AddRange(words);
            builder.AddDropdown(choices, index, value => RenderGlossary(manager, window, content, value == 0 ? null : words[value - 1]));
            SetLiteralDropdown(builder.Last);
            builder.AddLabel("英文术语");
            builder.AddInput("英文术语", current);
            var source = builder.Last;
            builder.AddLabel("简中译法");
            builder.AddInput("简中译法", index > 0 ? mod.Glossary[current] : "");
            var text = builder.Last;
            CustomUIElement status = null;
            builder.BeginRow().AddButton("保存术语", () =>
            {
                string term = source.GetString().Trim();
                string error = mod.SaveTerm(term, text.GetString().Trim());
                if (error != null)
                    status.SetText(error);
                else
                    RenderGlossary(manager, window, content, term, "术语已保存。");
            });
            if (index > 0)
            {
                builder.AddButton("删除所选术语", () =>
                {
                    string error = mod.SaveTerm(current, null);
                    if (error != null)
                        status.SetText(error);
                    else
                        RenderGlossary(manager, window, content, message: "已删除所选术语。");
                });
            }

            builder.End();
            AddLiteralLabel(builder, message ?? "");
            status = builder.Last;
            CustomUIBuilder.RebuildLayout(content);
        }

        private void BuildFiles(CustomUIBuilder builder, Action refresh)
        {
            AddLiteralLabel(builder, "");
            statusDetails = builder.Last;
            builder.AddHeader("译文交换");
            AddLiteralLabel(builder, mod.DataFolder ?? "译文目录尚不可用。");
            builder.AddLabel("导出写入 translations.export.json。将待导入文件命名为 translations.import.json 后放入同一目录。");
            CustomUIElement status = null;
            builder.BeginRow().AddButton("导出已保存译文", () =>
            {
                string error = mod.Export(out int count);
                status.SetText(error ?? $"已导出 {count} 条译文。");
            }).AddButton("导入译文", () =>
            {
                string error = mod.Import(out int count);
                status.SetText(error ?? $"已导入 {count} 条新译文。");
                if (error == null)
                    refresh();
            }).End();
            AddLiteralLabel(builder, "");
            status = builder.Last;
        }

        private void RenderRows(CustomUIManager manager, CustomUIWindow window, RectTransform content, string target,
            int index, string message = null)
        {
            CustomUIBuilder.ClearContainer(content);
            var builder = new CustomUIBuilder(manager, window, content).UseMetaPrefabs();
            var rows = target == null ? new List<TranslationRow>() : mod.Scan(target);
            string query = previewSearch.Trim();
            if (query.Length > 0)
                rows.RemoveAll(row => !Contains(row.Key, query) && !Contains(row.Source, query) && !Contains(row.Text, query));
            if (rows.Count == 0)
            {
                builder.AddLabel(message ?? (query.Length > 0 ? "没有匹配的条目。" : "当前模组没有这个语言对的待补译条目。"));
                CustomUIBuilder.RebuildLayout(content);
                return;
            }

            index = Math.Max(0, Math.Min(index, rows.Count - 1));
            var row = rows[index];
            var identity = (mod.SourceLanguage, mod.TargetLanguage, target, row.Key, row.Source);
            string initial = row.Text ?? string.Empty;
            string draft = drafts.TryGetValue(identity, out var previousDraft) ? previousDraft : initial;

            builder.BeginRow().AddButton("上一条", () => RenderRows(manager, window, content, target, index - 1));
            builder.Last.SetInteractable(index > 0);
            builder.AddLabel($"{index + 1} / {rows.Count}");
            builder.AddButton("下一条", () => RenderRows(manager, window, content, target, index + 1));
            builder.Last.SetInteractable(index + 1 < rows.Count);
            builder.End();

            AddLiteralLabel(builder, row.Key);
            builder.BeginScroll(115);
            AddLiteralLabel(builder, row.Source);
            builder.End();

            string origin = row.HasCustom ? (row.Automatic ? "机器译文" : "人工译文") : (initial.Length == 0 ? "待翻译" : "预置译文");
            builder.AddLabel($"{TranslationLanguages.Name(mod.TargetLanguage)}译文 · {origin}");
            CustomUIElement status = null;
            builder.AddInput("输入译文", draft, null, onTyping: value =>
            {
                if (value == initial)
                    drafts.Remove(identity);
                else
                    drafts[identity] = value;
                status?.SetText(value == initial ? "" : "有未保存的修改");
            });
            var input = builder.Last;
            if (input.input != null)
            {
                input.input.lineType = TMP_InputField.LineType.MultiLineNewline;
                input.input.richText = false;
            }
            input.SetPreferredSize(-1, 74);

            builder.BeginRow().AddButton("保存译文", () =>
            {
                string error = mod.SaveTranslation(target, row.Key, row.Source, input.GetString());
                if (error != null)
                {
                    status.SetText(error);
                    return;
                }

                drafts.Remove(identity);
                RenderRows(manager, window, content, target, index, "译文已保存。");
            }).AddButton("放弃编辑", () =>
            {
                drafts.Remove(identity);
                input.SetString(initial);
                status.SetText("");
            });
            if (row.HasCustom)
            {
                builder.AddButton("恢复默认译文", () =>
                {
                    string error = mod.ResetTranslation(target, row.Key, row.Source);
                    if (error != null)
                    {
                        status.SetText(error);
                        return;
                    }

                    drafts.Remove(identity);
                    RenderRows(manager, window, content, target, index, "已恢复默认显示。");
                });
            }

            builder.End().AddLabel(message ?? (draft != initial ? "有未保存的修改" : ""));
            status = builder.Last;
            CustomUIBuilder.RebuildLayout(content);
        }

        private static bool Contains(string text, string value) => text?.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

        private static void SetLiteralDropdown(CustomUIElement element)
        {
            if (element.dropdown?.captionText != null)
                element.dropdown.captionText.richText = false;
            if (element.dropdown?.itemText != null)
                element.dropdown.itemText.richText = false;
        }

        private static void AddLiteralLabel(CustomUIBuilder builder, string label)
        {
            builder.AddLabel(label);
            var text = builder.Last.text;
            if (text != null)
            {
                text.richText = false;
                text.enableWordWrapping = true;
            }
        }
    }
}
