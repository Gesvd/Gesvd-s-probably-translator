using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using DeepSpaceTranslation;

public interface IMod
{
    void Init(ModManifest manifest);
    void OnEnable();
    void OnDisable();
}

public sealed class ModManifest
{
    public string ID;
    public string Name;
}

public sealed class LoadedMod
{
    public ModManifest Manifest;
    public bool IsEnabled = true;
    public Dictionary<string, Dictionary<string, string>> Localization = new();
}

public static class ModLoader
{
    public static List<LoadedMod> Mods { get; set; }
}

public static class ModHelper
{
    public static ModConfig Config { get; set; }
    public static bool InterruptNextWrite { get; set; }
    private static readonly Dictionary<(string ModId, string File), string> Data = new();
    public static IEnumerator Routine { get; private set; }

    public static ModConfig GetConfig(string modId) => Config;
    public static string GetModDataFolder(string modId) => $"ModData/{modId}";
    public static object StartCoroutine(string modId, IEnumerator routine) => Routine = routine;
    public static string ReadModDataFileText(string modId, string file) => Data.GetValueOrDefault((modId, file));

    public static void WriteModDataFileText(string modId, string file, string text)
    {
        if (InterruptNextWrite)
        {
            InterruptNextWrite = false;
            Data[(modId, file)] = text.Substring(0, text.Length / 2);
            throw new IOException();
        }

        Data[(modId, file)] = text;
    }
}

internal static class TranslationWorkbench
{
    internal static void Bind(TranslationMod mod) { }
    internal static void Unbind(TranslationMod mod) { }
}

public sealed class ModConfig
{
    public readonly Dictionary<string, ConfigEntry<bool>> Entries = new();
    public readonly Dictionary<string, bool> Saved = new();

    public ConfigEntry<bool> Define(string key, bool defaultValue, string section, Func<string> label,
        Func<string> tooltip = null, bool requiresRestart = false)
    {
        var entry = new ConfigEntry<bool>(Saved.GetValueOrDefault(key, defaultValue), label);
        Entries.Add(key, entry);
        return entry;
    }

    public void Save()
    {
        foreach (var entry in Entries)
            Saved[entry.Key] = entry.Value.Value;
    }
}

public sealed class ConfigEntry<T>(T value, Func<string> label)
{
    public T Value { get; private set; } = value;
    public string Label => label();
    public void Set(T value) => Value = value;
}

public static class ModHook
{
    public static event Action<LoadedMod> OnModAssetsLoaded;
    public static event Action<string> OnModConfigApplied;

    public static void AssetsLoaded(LoadedMod mod) => OnModAssetsLoaded?.Invoke(mod);
    public static void ConfigApplied(string modId) => OnModConfigApplied?.Invoke(modId);
}

public sealed class ModLog(ModManifest manifest)
{
    public void Log(object message) => Console.WriteLine($"[{manifest.ID}] {message}");
}
