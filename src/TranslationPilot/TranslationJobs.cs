using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine.Networking;

namespace DeepSpaceTranslation
{
    internal sealed class TranslationJobStatus
    {
        internal bool Running { get; set; }
        internal int Completed { get; set; }
        internal int Total { get; set; }
        internal int Saved { get; set; }
        internal int Failed { get; set; }
        internal string Message { get; set; } = "还没有运行翻译任务。";
    }

    public sealed partial class TranslationMod
    {
        private const int BatchCharacterBudget = 5000;
        private static readonly IReadOnlyDictionary<string, string> EmptyGlossary = new Dictionary<string, string>();
        private bool cancelRequested;
        private UnityWebRequest inFlight;
        private UnityWebRequest connectionTest;

        internal TranslationJobStatus Job { get; } = new TranslationJobStatus();
        internal event Action JobChanged;

        internal ProviderOptions Provider => store?.Provider ?? new ProviderOptions();
        internal string SessionKey { get; private set; } = "";
        internal IReadOnlyDictionary<string, string> Glossary => store?.Glossary ?? EmptyGlossary;
        internal string DataFolder => store == null ? "" : ModHelper.GetModDataFolder(modId);

        internal string SaveProvider(ProviderOptions options, string key)
        {
            if (store == null)
                return "正在加载翻译器。";
            if (Job.Running)
                return "任务结束后可以更改服务设置。";

            key = key?.Trim() ?? "";
            string error = TranslationProvider.ValidateOptions(options, key) ?? store.SaveProvider(options);
            if (error == null)
                SessionKey = key;
            return error;
        }

        internal string TestProvider(ProviderOptions options, string key, Action<string> completed)
        {
            if (store == null)
                return "正在加载翻译器。";
            if (connectionTest != null)
                return "已有连接测试正在运行。";

            key = key?.Trim() ?? "";
            string error = TranslationProvider.ValidateOptions(options, key);
            if (error != null)
                return error;

            error = BeginRequest(options, key, new List<string> { "Hello world." }, out var request, out var operation, 20);
            if (error != null)
                return error;

            connectionTest = request;
            if (ModHelper.StartCoroutine(modId, ReadConnectionTest(options.Kind, request, operation, completed)) != null)
                return null;

            StopConnectionTest();
            return "游戏未能启动连接测试。";
        }

        private IEnumerator ReadConnectionTest(string kind, UnityWebRequest request, UnityWebRequestAsyncOperation operation,
            Action<string> completed)
        {
            string message;
            try
            {
                yield return operation;
                if (connectionTest != request)
                    yield break;

                message = ReadBatch(kind, request, 1, out var results);
                if (message == null)
                    message = results[0]?.Any(character => character >= '\u3400' && character <= '\u9fff') == true
                        ? "连接成功，已收到简中测试译文。"
                        : "服务已响应，但未返回可用的简中测试译文。";
            }
            finally
            {
                if (connectionTest == request)
                {
                    connectionTest = null;
                    request.Dispose();
                }
            }

            completed(message);
        }

        private void StopConnectionTest()
        {
            var request = connectionTest;
            connectionTest = null;
            if (request != null)
            {
                request.Abort();
                request.Dispose();
            }
        }

        internal string SaveTerm(string source, string text) => store == null ? "正在加载翻译器。" : store.SaveTerm(source, text);

        internal string Export(out int count)
        {
            count = 0;
            return store == null ? "正在加载翻译器。" : store.Export(out count);
        }

        internal string Import(out int count)
        {
            count = 0;
            if (store == null)
                return "正在加载翻译器。";
            string error = store.Import(out count);
            if (error == null && count > 0)
                Reapply();
            return error;
        }

        internal string StartTranslation(string targetId)
        {
            if (store == null)
                return "正在加载翻译器。";
            if (Job.Running)
                return "已有任务正在运行。";
            if (targetId != null && !IsTargetSelected(targetId))
                return "请先在工作台的「模组」页勾选并应用这个模组。";

            string sourceLanguage = SourceLanguage;
            string targetLanguage = TargetLanguage;
            var work = new List<(string Target, TranslationRow Row)>();
            foreach (var target in GetTargets().Where(target => (targetId == null || target.Id == targetId) && IsTargetSelected(target.Id)))
            {
                foreach (var row in Scan(target.Id))
                {
                    if (row.Text.Length == 0 && !store.HasManualRecord(TranslationLanguages.RecordKey(target.Id, row.Key, sourceLanguage, targetLanguage))
                        && TranslationOverlay.IsCompatible(row.Source, row.Source))
                        work.Add((target.Id, row));
                }
            }

            if (work.Count == 0)
                return "所选模组没有可以批量补译的条目。";

            var options = Provider;
            string key = SessionKey;
            string error = TranslationProvider.ValidateOptions(options, key);
            if (error != null)
                return error;

            cancelRequested = false;
            Job.Running = true;
            Job.Total = work.Count;
            Job.Completed = Job.Saved = Job.Failed = 0;
            SetJobMessage("正在准备翻译任务。");
            var glossary = sourceLanguage == "en" && targetLanguage == "zh"
                ? new Dictionary<string, string>(Glossary, StringComparer.Ordinal) : EmptyGlossary;
            if (ModHelper.StartCoroutine(modId, TranslateWork(options, key, glossary, work, sourceLanguage, targetLanguage)) != null)
                return null;

            Job.Running = false;
            SetJobMessage("游戏未能启动翻译任务。");
            return Job.Message;
        }

        internal void CancelTranslation()
        {
            if (!Job.Running || cancelRequested)
                return;
            cancelRequested = true;
            inFlight?.Abort();
            SetJobMessage("正在取消翻译任务。");
        }

        private IEnumerator TranslateWork(ProviderOptions options, string key, IReadOnlyDictionary<string, string> glossary,
            List<(string Target, TranslationRow Row)> work, string source, string target)
        {
            string finalMessage = "翻译任务完成。";
            bool pivot = source != "en" && target != "en";
            var route = pivot && options.Kind != ProviderOptions.LocalKind
                ? new[] { (Source: source, Target: "en"), (Source: "en", Target: target) }
                : new[] { (Source: source, Target: target) };
            try
            {
                yield return null;
                for (int offset = 0; offset < work.Count && !cancelRequested;)
                {
                    int length = GetBatchLength(work, offset, options.BatchSize);
                    var batch = work.GetRange(offset, length);
                    var texts = batch.Select(item => new TranslationText(item.Row.Source, glossary)).ToList();
                    var inputs = Enumerable.Range(0, length).Where(index => texts[index].NeedsTranslation)
                        .Select(index => (Index: index, Text: texts[index].RequestText)).ToList();
                    string[] results = texts.Select(text => text.NeedsTranslation ? null : text.RequestText).ToArray();
                    string failure = null;

                    for (int stage = 0; stage < route.Length && inputs.Count > 0; stage++)
                    {
                        var hop = route[stage];
                        string direction = TranslationLanguages.Name(hop.Source) + " → "
                            + (pivot && route.Length == 1 ? "英语 → " : "") + TranslationLanguages.Name(hop.Target);
                        SetJobMessage($"正在翻译 {offset + 1}–{offset + length} / {work.Count}（{direction}）。");
                        failure = BeginRequest(options, key, inputs.Select(item => item.Text).ToList(), out var request,
                            out var operation, source: hop.Source, target: hop.Target);
                        if (failure != null)
                            break;

                        string[] response;
                        using (request)
                        {
                            inFlight = request;
                            yield return operation;
                            inFlight = null;
                            if (cancelRequested)
                                break;

                            failure = ReadBatch(options.Kind, request, inputs.Count, out response);
                        }

                        if (failure != null) break;
                        if (stage == route.Length - 1)
                        {
                            for (int i = 0; i < inputs.Count; i++)
                                results[inputs[i].Index] = response[i];
                        }
                        else
                        {
                            inputs = inputs.Select((item, i) => (item.Index, Text: response[i]))
                                .Where(item => texts[item.Index].HasIntactMarkers(item.Text)).ToList();
                        }
                    }

                    if (cancelRequested) break;
                    if (failure != null)
                    {
                        CountBatchFailure(length);
                        finalMessage = failure;
                        break;
                    }

                    string saveError = CommitBatch(batch, texts, results, source, target);
                    Job.Completed += length;
                    offset += length;
                    if (saveError != null)
                    {
                        finalMessage = saveError;
                        break;
                    }

                    SetJobMessage($"已处理 {Job.Completed} / {work.Count}。");
                    yield return null;
                }
            }
            finally
            {
                inFlight = null;
                Job.Running = false;
                SetJobMessage(cancelRequested ? "已取消。已保存的译文会保留。" : finalMessage);
            }
        }

        private string CommitBatch(List<(string Target, TranslationRow Row)> batch, List<TranslationText> texts,
            string[] results, string sourceLanguage, string targetLanguage)
        {
            var records = new List<TranslationRecord>();
            for (int i = 0; i < batch.Count; i++)
            {
                var (targetId, row) = batch[i];
                string translated = texts[i].Restore(results[i]);
                if (translated == null)
                {
                    if (texts[i].NeedsTranslation)
                        Job.Failed++;
                    continue;
                }

                string key = TranslationLanguages.RecordKey(targetId, row.Key, sourceLanguage, targetLanguage);
                var target = FindTarget(targetId);
                if (target == null || !IsTargetSelected(targetId) || !TryGetSource(target, row.Key, sourceLanguage, out _, out string source)
                    || !string.Equals(source, row.Source, StringComparison.Ordinal) || HasNativeTranslation(target, row.Key, targetLanguage)
                    || store.HasManualRecord(key) || store.Find(key, source) != null || GetPreset(key, source) != null)
                    continue;

                records.Add(new TranslationRecord { Key = key, Source = source, Text = translated, Automatic = true });
            }

            if (records.Count == 0)
                return null;

            string error = store.SaveBatch(records);
            if (error != null)
            {
                Job.Failed += records.Count;
                return error;
            }

            Job.Saved += records.Count;
            if (enabled.Value)
            {
                foreach (var record in records)
                {
                    if (!TranslationLanguages.TryDecode(record.Key, out var entry)) continue;
                    var target = FindTarget(entry.ModId);
                    if (target != null && TryGetSource(target, entry.Key, entry.Source, out string locale, out _))
                    {
                        foreach (string alias in TranslationLanguages.Locales(entry.Target))
                            if (target.Localization.TryGetValue(alias, out var table))
                                overlay.RestoreEntry(table, entry.Key);
                        ApplyLocalized(target, entry.Key, record.Source, record.Text, locale, entry.Target);
                    }
                }
            }
            return null;
        }

        private static string BeginRequest(ProviderOptions options, string key, List<string> texts,
            out UnityWebRequest request, out UnityWebRequestAsyncOperation operation, int timeoutSeconds = 0,
            string source = "en", string target = "zh")
        {
            request = null;
            operation = null;
            try
            {
                request = TranslationProvider.CreateRequest(options, key, texts, source: source, target: target);
                if (timeoutSeconds > 0)
                    request.timeout = timeoutSeconds;
                operation = request.SendWebRequest();
                return null;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is JsonException)
            {
                request?.Dispose();
                return "无法发起翻译请求，请检查服务设置。";
            }
        }

        private static string ReadBatch(string kind, UnityWebRequest request, int count, out string[] results)
        {
            results = Array.Empty<string>();
            if (request.result != UnityWebRequest.Result.Success)
            {
                if (request.responseCode == 401 || request.responseCode == 403)
                    return $"翻译服务拒绝访问（HTTP {request.responseCode}）。请检查密钥和模型权限。";
                if (request.responseCode == 404)
                    return "找不到翻译接口或模型（HTTP 404）。请检查地址和模型名。";
                if (request.responseCode == 429)
                    return "翻译服务限流或额度不足（HTTP 429）。";
                if (request.responseCode > 0)
                    return $"翻译服务返回 HTTP {request.responseCode}。";
                if (kind == ProviderOptions.LocalKind)
                    return "本地引擎连接失败或超时。请检查 Start-LocalEngine 窗口后重试。";
                return "连接翻译服务失败或请求超时。";
            }

            try
            {
                results = TranslationProvider.ReadResult(kind, request.downloadHandler.text, count);
                return results.Length == count ? null : "服务返回的条目数与请求不一致。";
            }
            catch (Exception error) when (error is JsonException || error is FormatException || error is InvalidOperationException || error is ArgumentException)
            {
                return "服务已响应，但返回的数据无法用于翻译。请检查 API 地址和服务类型。";
            }
        }

        private static int GetBatchLength(List<(string Target, TranslationRow Row)> work, int offset, int maximum)
        {
            int count = 0;
            int characters = 0;
            while (offset + count < work.Count && count < maximum)
            {
                int next = work[offset + count].Row.Source.Length;
                if (count > 0 && characters + next > BatchCharacterBudget)
                    break;
                characters += next;
                count++;
            }
            return count;
        }

        private void CountBatchFailure(int count)
        {
            Job.Completed += count;
            Job.Failed += count;
        }

        private void SetJobMessage(string message)
        {
            Job.Message = message;
            JobChanged?.Invoke();
        }
    }
}
