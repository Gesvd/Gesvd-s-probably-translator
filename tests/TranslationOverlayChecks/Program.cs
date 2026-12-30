using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DeepSpaceTranslation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

const string ModId = "gesvd.deep-space-translation.fixture";
const string Name = "widget_name";
const string Description = "widget_description";
const string Existing = "existing";

var fixture = Path.Combine(args[0], "TranslationFixture", "Localization");
var pack = Path.Combine(args[0], "TranslationPilot", "Localization");
var targetTables = new Dictionary<string, Dictionary<string, string>>
{
    ["en"] = Load(Path.Combine(fixture, "en.csv")),
    ["zh"] = Load(Path.Combine(fixture, "zh.csv"))
};
var sources = Load(Path.Combine(pack, "en.csv"));
var translations = Load(Path.Combine(pack, "zh.csv"));
var overlay = new TranslationOverlay();
var chinese = targetTables["zh"];
string original = chinese[Existing];

Require(!overlay.TryApply(targetTables, Description, "Changed source: {0}", "新原文：{0}"), "stale source is skipped");
Require(!overlay.TryApply(targetTables, Description, sources[$"{ModId}:{Description}"], "参数：{1}"), "renumbered placeholder is skipped");
Require(!overlay.TryApply(targetTables, Name, sources[$"{ModId}:{Name}"], "残缺大括号{"), "malformed format is skipped");
Require(Apply(Name), "plain entry is applied");
Require(Apply(Description), "formatted entry is applied");
Require(!Apply(Existing) && chinese[Existing] == original, "native Chinese takes precedence");
Require(!Apply(Description), "applying twice is harmless");
Require(string.Format(chinese[Description], 7) == "已检查物品：7 件", "formatted Chinese is correct");
Require(targetTables["en"][Name] == sources[$"{ModId}:{Name}"], "English is untouched");

chinese[Name] = "其他模组后来添加的翻译";
overlay.Restore();
Require(chinese.Count == 2 && chinese[Existing] == original && chinese[Name] == "其他模组后来添加的翻译",
    "restore removes only entries still owned by the overlay");

targetTables.Remove("zh");
Require(Apply(Name) && targetTables["zh"][Name] == "回收柜台", "missing target language is created");
overlay.Restore();
Require(targetTables["zh"].Count == 0, "restore removes entries from a newly created table");
Console.WriteLine("PASS: staged CSVs, source matches, placeholders, existing translations and restore.");

const string PilotId = "gesvd.deep-space-translation.pilot";
const string TargetSetting = "target." + ModId;
var pilot = new TranslationMod();
var loadedPack = new LoadedMod { Manifest = new ModManifest { ID = PilotId } };
var loadedTarget = new LoadedMod { Manifest = new ModManifest { ID = ModId, Name = "Fixture" } };
loadedPack.Localization["en"] = sources;
loadedPack.Localization["zh"] = translations;
loadedTarget.Localization["en"] = targetTables["en"];
loadedTarget.Localization["zh"] = new Dictionary<string, string> { [Existing] = original };
ModLoader.Mods = new List<LoadedMod> { loadedTarget, loadedPack };
ModHelper.Config = new ModConfig();
ModHelper.Config.Saved[TargetSetting] = false;
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedTarget);
ModHook.AssetsLoaded(loadedPack);
var entries = ModHelper.Config.Entries;
chinese = loadedTarget.Localization["zh"];
Require(entries.Count == 2 && entries[TargetSetting].Label == "Fixture", "gear page registers the pack target once");
Require(!chinese.ContainsKey(Name), "saved target opt-out takes effect before initial apply");

entries[TargetSetting].Set(true);
ModHook.ConfigApplied(ModId);
Require(!chinese.ContainsKey(Name), "unrelated settings do not trigger reapplication");
ModHook.ConfigApplied(PilotId);
Require(chinese.Count == 3, "target opt-in applies translations from the gear page");
entries["enabled"].Set(false);
ModHook.ConfigApplied(PilotId);
Require(chinese.Count == 1 && chinese[Existing] == original, "global opt-out removes only added entries");
entries["enabled"].Set(true);
ModHook.ConfigApplied(PilotId);
Require(chinese.Count == 3, "global opt-in reapplies selected translations");
entries[TargetSetting].Set(false);
ModHook.ConfigApplied(PilotId);
Require(chinese.Count == 1, "target opt-out takes effect while the global option stays enabled");
Require(!pilot.IsTargetSelected(ModId), "workbench reads the current native target selection");
Require(pilot.SaveTargetSelection(new[] { ModId }) == null && ModHelper.Config.Saved[TargetSetting]
    && entries[TargetSetting].Value && chinese.Count == 3, "workbench selection saves to native settings and reapplies translations");
Require(pilot.SaveTargetSelection(Array.Empty<string>()) == null && !ModHelper.Config.Saved[TargetSetting]
    && !pilot.IsTargetSelected(ModId) && chinese.Count == 1 && chinese[Existing] == original,
    "workbench can clear the active targets without altering native Chinese");
pilot.OnDisable();
entries[TargetSetting].Set(true);
ModHook.ConfigApplied(PilotId);
Require(chinese.Count == 1, "disable unregisters the settings callback");
Console.WriteLine("PASS: native configuration registration, saved target selection and Apply behavior.");

const string Spare = "spare_parts";
string spareSource = loadedTarget.Localization["en"][Spare];
ModHelper.Config = new ModConfig();
pilot = new TranslationMod();
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedPack);
var rows = pilot.Scan(ModId);
Require(pilot.GetTargets().Select(target => target.Id).SequenceEqual(new[] { ModId }), "scan lists enabled targets with English tables");
Require(rows.Count == 3 && rows.All(row => row.Key != Existing), "scan excludes native Chinese and includes editable preset rows");
Require(rows.Single(row => row.Key == Spare).Text == "", "missing row starts empty");
Require(pilot.SaveTranslation(ModId, Spare, "Old source: {0}", "旧译文：{0}") != null, "edit rejects a stale source");
Require(pilot.SaveTranslation(ModId, Spare, spareSource, "备件") != null, "edit rejects a missing placeholder");
Require(pilot.SaveTranslation(ModId, Existing, loadedTarget.Localization["en"][Existing], "不应覆盖") != null, "edit protects native Chinese");
Require(!TranslationOverlay.IsCompatible("<b>Stock</b>", "库存")
    && TranslationOverlay.IsCompatible("<b>Stock</b>", "<b>库存</b>"), "edit preserves rich-text tags");
Require(pilot.SaveTranslation(ModId, Spare, spareSource, "备用零件：{0}") == null, "save stores a new translation");
Require(string.Format(chinese[Spare], 2) == "备用零件：2", "new translation applies immediately");

ModHelper.InterruptNextWrite = true;
Require(pilot.SaveTranslation(ModId, Spare, spareSource, "写入失败：{0}") != null
    && chinese[Spare] == "备用零件：{0}", "interrupted save keeps the last visible translation");

pilot.OnDisable();
ModHelper.Config = new ModConfig();
pilot = new TranslationMod();
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedPack);
Require(chinese[Spare] == "备用零件：{0}" && pilot.Scan(ModId).Single(row => row.Key == Spare).HasCustom,
    "restart recovers the last good record after a torn write");
Require(pilot.SaveTranslation(ModId, Name, sources[$"{ModId}:{Name}"], "玩家校订名称") == null && chinese[Name] == "玩家校订名称",
    "player translation takes precedence over the preset");
Require(pilot.ResetTranslation(ModId, Name, sources[$"{ModId}:{Name}"]) == null && chinese[Name] == translations[$"{ModId}:{Name}"],
    "reset restores the preset");
loadedTarget.Localization["en"][Spare] = "Updated spare parts: {0}";
ModHook.ConfigApplied(PilotId);
Require(!chinese.ContainsKey(Spare) && !pilot.Scan(ModId).Single(row => row.Key == Spare).HasCustom,
    "stored translation is ignored after its English source changes");
pilot.OnDisable();
Console.WriteLine("PASS: missing-text scan, manual save, restart recovery, reset, and stale-source protection.");

const string Auto = "auto_check";
loadedTarget.Localization["en"][Auto] = "Select scrap: {0}";
ModHelper.Config = new ModConfig();
pilot = new TranslationMod();
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedPack);

Require(pilot.SaveTerm("scrap", "废料") == null && pilot.Glossary["scrap"] == "废料", "glossary term saves");
Require(pilot.Provider.Kind == ProviderOptions.LocalKind
    && pilot.Provider.Endpoint == "http://127.0.0.1:17861/runtime-translator/translate",
    "a fresh snapshot defaults to the bundled LibreTranslate engine");
ModHelper.WriteModDataFileText("checks.legacy-default", "translations.0.json", "{\"Revision\":1,\"Entries\":{}}");
Require(new TranslationStore("checks.legacy-default").Provider.Endpoint == ProviderOptions.LocalEndpoint,
    "a snapshot without provider settings picks up the bundled engine default");
var options = new ProviderOptions { Kind = "libre", Endpoint = "http://127.0.0.1:5000/translate", BatchSize = 2 };
Require(pilot.SaveProvider(options, "temporary-test-key") == null, "provider preferences save");
var savedProvider = new TranslationStore(PilotId).Provider;
Require(pilot.SessionKey == "temporary-test-key" && savedProvider.BatchSize == 2 && savedProvider.Kind == "libre"
    && Enumerable.Range(0, 2).All(slot => !ModHelper.ReadModDataFileText(PilotId, $"translations.{slot}.json").Contains("temporary-test-key")),
    "key is kept out of persisted settings");

int requests = 0;
UnityWebRequest.OnSend = request =>
{
    requests++;
    var payload = JObject.Parse(Encoding.UTF8.GetString(request.uploadHandler.data));
    string[] items = payload["q"] is JArray array ? array.ToObject<string[]>() : new[] { (string)payload["q"] };
    Require(items.Length == 1 && items[0].Contains("__RT_TOKEN_") && !items[0].Contains("scrap") && !items[0].Contains("{0}"),
        "provider receives only the queued text with protected formatting and terminology");
    Require(request.redirectLimit == 0 && request.timeout > 0, "request does not forward credentials through redirects");
    request.result = UnityWebRequest.Result.Success;
    request.responseCode = 200;
    request.downloadHandler.text = JsonConvert.SerializeObject(new { translatedText = items.Select(item => item.Replace("Select ", "选择")) });
};

Require(pilot.StartTranslation(ModId) == null, "batch translation starts from the normal entry point");
Require(pilot.SaveTargetSelection(Array.Empty<string>()) != null && pilot.IsTargetSelected(ModId),
    "workbench cannot change task targets mid-run");
DrainRoutine();
Require(requests == 1 && !pilot.Job.Running && pilot.Job.Completed == 1 && pilot.Job.Saved == 1 && pilot.Job.Failed == 0,
    "the job completes with saved counts and skips the stale manual record");
Require(chinese[Auto] == "选择废料: {0}" && pilot.Scan(ModId).Single(row => row.Key == Auto).Automatic,
    "automatic result restores its protected tokens and applies to Chinese");
Require(new TranslationStore(PilotId).Find($"{ModId}:{Auto}", "Select scrap: {0}", out bool automatic) == "选择废料: {0}" && automatic,
    "automatic origin and output survive reload");

Require(pilot.Export(out int exported) == null && exported >= 2, "export writes automatic and manual translations");
string exchange = ModHelper.ReadModDataFileText(PilotId, TranslationStore.ExportFile);
Require(!exchange.Contains("temporary-test-key") && !exchange.Contains("5000/translate"), "exchange data omits service settings and credentials");
var importedStore = new TranslationStore("checks.import");
Require(importedStore.Save($"{ModId}:{Auto}", "Select scrap: {0}", "已有校订：{0}") == null, "import target has its own translation");
ModHelper.WriteModDataFileText("checks.import", TranslationStore.ImportFile, exchange);
Require(importedStore.Import(out int imported) == null && imported == exported - 1
    && importedStore.Find($"{ModId}:{Auto}", "Select scrap: {0}") == "已有校订：{0}", "import merges while preserving existing keys");

loadedTarget.Localization["en"]["cancel_check"] = "Cancel this request";
Require(pilot.StartTranslation(ModId) == null, "a subsequent task can start");
pilot.CancelTranslation();
DrainRoutine();
Require(requests == 1 && !pilot.Job.Running && !chinese.ContainsKey("cancel_check"), "cancel before send preserves data");

UnityWebRequest.OnSend = request =>
{
    request.result = UnityWebRequest.Result.ProtocolError;
    request.responseCode = 429;
};
Require(pilot.StartTranslation(ModId) == null, "partial or failed service runs can be retried");
DrainRoutine();
Require(!pilot.Job.Running && pilot.Job.Failed == 1 && !chinese.ContainsKey("cancel_check"), "HTTP failure stops the batch without saving output");

UnityWebRequest pending = null;
UnityWebRequest.OnSend = request => pending = request;
Require(pilot.StartTranslation(ModId) == null && ModHelper.Routine.MoveNext() && ModHelper.Routine.MoveNext() && pending != null,
    "request can be cancelled while it is waiting for the service");
pilot.CancelTranslation();
DrainRoutine();
Require(pending.result == UnityWebRequest.Result.ConnectionError && !pilot.Job.Running && !chinese.ContainsKey("cancel_check"),
    "cancel aborts the in-flight request without accepting its result");

Require(new TranslationText("Use {0}", new Dictionary<string, string>()).Restore("使用了一份") == null,
    "model output missing a marker is rejected");
var openAi = new ProviderOptions { Kind = "openai", Endpoint = "https://example.test/v1", Model = "translation-model" };
Require(TranslationProvider.ResolveAddress(openAi) == "https://example.test/v1/chat/completions", "OpenAI base resolves to the chat route");
string reply = JsonConvert.SerializeObject(new
{
    choices = new[] { new { message = new { content = "[{\"id\":1,\"text\":\"乙\"},{\"id\":0,\"text\":\"甲\"}]" } } }
});
Require(TranslationProvider.ReadResult("openai", reply, 2).SequenceEqual(new[] { "甲", "乙" }), "OpenAI result matches explicit input IDs");
Require(TranslationProvider.ReadResult("rimlingo", "{\"translatedTexts\":[\"甲\",null],\"errors\":[null,null],\"preserved\":[null,\"source unchanged\"]}", 2)
    .SequenceEqual(new string[] { "甲", null }), "local engine preserves partial successes");
openAi.Endpoint = "http://example.test/v1";
Require(TranslationProvider.ValidateOptions(openAi, "secret") != null, "remote credentials cannot be sent over HTTP");

openAi.Endpoint = "https://example.test/v1";
string connectionStatus = null;
int savedBeforeTest = pilot.Job.Saved;
UnityWebRequest.OnSend = request =>
{
    var payload = JObject.Parse(Encoding.UTF8.GetString(request.uploadHandler.data));
    var probe = JObject.Parse((string)payload["messages"][1]["content"]);
    Require(request.url == "https://example.test/v1/chat/completions" && request.timeout == 20
        && request.Headers["Authorization"] == "Bearer draft-key" && (string)payload["model"] == openAi.Model
        && (string)probe["items"][0]["text"] == "Hello world.", "test sends only a fixed probe using the unsaved service settings");
    request.result = UnityWebRequest.Result.Success;
    request.responseCode = 200;
    request.downloadHandler.text = JsonConvert.SerializeObject(new
    {
        choices = new[] { new { message = new { content = "[{\"id\":0,\"text\":\"你好，世界。\"}]" } } }
    });
};
Require(pilot.TestProvider(openAi, "draft-key", message => connectionStatus = message) == null
    && pilot.TestProvider(openAi, "draft-key", _ => { }) != null, "only one connection test runs at a time");
DrainRoutine();
Require(connectionStatus.StartsWith("连接成功", StringComparison.Ordinal) && pilot.Provider.Kind == "libre"
    && pilot.SessionKey == "temporary-test-key" && pilot.Job.Saved == savedBeforeTest && !pilot.Job.Running,
    "valid response succeeds without saving inputs or changing the translation job");

UnityWebRequest.OnSend = request =>
{
    request.result = UnityWebRequest.Result.ProtocolError;
    request.responseCode = 401;
};
Require(pilot.TestProvider(openAi, "draft-key", message => connectionStatus = message) == null, "test can retry after completion");
DrainRoutine();
Require(connectionStatus.Contains("HTTP 401") && !connectionStatus.Contains("draft-key"), "authentication error is reported without credentials");

UnityWebRequest.OnSend = request =>
{
    request.result = UnityWebRequest.Result.Success;
    request.responseCode = 200;
    request.downloadHandler.text = "<html>Website homepage</html>";
};
Require(pilot.TestProvider(openAi, "draft-key", message => connectionStatus = message) == null, "an HTTP website response is checked for the translation protocol");
DrainRoutine();
Require(connectionStatus.Contains("API 地址"), "an ordinary website is not reported as successful");

UnityWebRequest.OnSend = request => pending = request;
Require(pilot.TestProvider(openAi, "draft-key", _ => throw new InvalidOperationException("unexpected callback after disabling")) == null,
    "test can be pending during disable");
pilot.OnDisable();
DrainRoutine();
Require(pending.result == UnityWebRequest.Result.ConnectionError, "disable aborts the pending test");
Console.WriteLine("PASS: automatic job, glossary, protected tokens, service protocols, credential handling, exchange, cancellation, HTTP failure.");
Console.WriteLine("PASS: connection test, draft settings, authentication and protocol errors, and cleanup.");

loadedTarget.Localization["fr"] = new Dictionary<string, string>
{
    [Auto] = "Choisir les pièces : {0}",
    [Existing] = "Note manuscrite"
};
loadedTarget.Localization["de"] = new Dictionary<string, string> { [Existing] = "Handschriftliche Notiz" };
ModHelper.Config = new ModConfig();
pilot = new TranslationMod();
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedPack);
Require(pilot.SetLanguages("fr", "de") == null && pilot.SetLanguages("de", "de") != null, "distinct language choices persist");
Require(pilot.Scan(ModId).Select(row => row.Key).SequenceEqual(new[] { Auto }), "scan uses the selected source and excludes authored target text");

var hops = new List<string>();
UnityWebRequest.OnSend = request =>
{
    var payload = JObject.Parse(Encoding.UTF8.GetString(request.uploadHandler.data));
    string source = (string)payload["source"];
    string target = (string)payload["target"];
    hops.Add($"{source}>{target}");
    string text = (string)payload["q"];
    Require(text.Contains("__RT_TOKEN_0__") && !text.Contains("{0}"), "pivot requests preserve the protected placeholder");
    if (target == "de") Require(text.StartsWith("Select", StringComparison.Ordinal), "second hop receives the English response");
    request.result = UnityWebRequest.Result.Success;
    request.responseCode = 200;
    request.downloadHandler.text = JsonConvert.SerializeObject(new { translatedText = target == "en" ? "Select: __RT_TOKEN_0__" : "Wählen: __RT_TOKEN_0__" });
};
Require(pilot.StartTranslation(ModId) == null, "French to German job starts");
DrainRoutine();
Require(hops.SequenceEqual(new[] { "fr>en", "en>de" }) && pilot.Job.Saved == 1
    && loadedTarget.Localization["de"][Auto] == "Wählen: {0}" && chinese[Auto] == "选择废料: {0}",
    "external jobs pivot through English and preserve existing Chinese and authored German");

Require(pilot.SetLanguages("fr", "pt") == null && pilot.SaveProvider(new ProviderOptions(), "") == null, "switch to bundled provider and Portuguese");
UnityWebRequest.OnSend = request =>
{
    var payload = JObject.Parse(Encoding.UTF8.GetString(request.uploadHandler.data));
    Require((string)payload["source"] == "fr" && (string)payload["target"] == "pt" && payload["q"] is JArray,
        "bundled engine receives both endpoint languages in one request");
    request.result = UnityWebRequest.Result.Success;
    request.responseCode = 200;
    request.downloadHandler.text = "{\"translatedTexts\":[\"Escolher: __RT_TOKEN_0__\",null],\"errors\":[null,\"test\"],\"preserved\":[null,null]}";
};
Require(pilot.StartTranslation(ModId) == null, "bundled cross-language job starts");
DrainRoutine();
Require(loadedTarget.Localization["ptBR"][Auto] == "Escolher: {0}" && pilot.Job.Saved == 1 && pilot.Job.Failed == 1,
    "Portuguese uses the game's ptBR locale and keeps successful results from a partial response");
Require(pilot.Export(out _) == null && (int)JObject.Parse(ModHelper.ReadModDataFileText(PilotId, TranslationStore.ExportFile))["Version"] == 2,
    "exchange files include the language pairs");
Require(new TranslationText("日本語: {0}", new Dictionary<string, string>()).NeedsTranslation, "non-Latin sources are queued");
pilot.OnDisable();
ModHelper.Config = new ModConfig();
pilot = new TranslationMod();
pilot.Init(loadedPack.Manifest);
pilot.OnEnable();
ModHook.AssetsLoaded(loadedPack);
Require(pilot.SourceLanguage == "fr" && pilot.TargetLanguage == "pt" && loadedTarget.Localization["ptBR"][Auto] == "Escolher: {0}"
    && loadedTarget.Localization["de"][Auto] == "Wählen: {0}" && chinese[Auto] == "选择废料: {0}",
    "language selection and all target locales survive restart");
pilot.OnDisable();
Console.WriteLine("PASS: language selection, external English pivot, bundled routing, locale aliases, and multilingual reload.");

bool Apply(string key) => overlay.TryApply(targetTables, key, sources[$"{ModId}:{key}"], translations[$"{ModId}:{key}"]);

static Dictionary<string, string> Load(string path) => File.ReadLines(path)
    .Select(line => line.Split(',', 2)).ToDictionary(fields => fields[0], fields => fields[1], StringComparer.Ordinal);

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
}

static void DrainRoutine()
{
    for (int ticks = 0; ticks < 50; ticks++)
        if (!ModHelper.Routine.MoveNext())
            return;
    throw new InvalidOperationException("Translation routine did not complete.");
}
