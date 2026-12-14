using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Flux;

/// <summary>The hub's own settings: settings.json next to Flux.exe.</summary>
public sealed class HubSettings
{
    public bool StartMinimized { get; set; } = true;
    public bool StartEnabledApps { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool MinimizeToTray { get; set; }
    public bool RestartCrashedApps { get; set; } = true;
    public bool OneScreenAppAtATime { get; set; } = true;
    public bool AutoApplySettings { get; set; } = true;
    public string? AppsFolder { get; set; }
    /// <summary>Exe names (without .exe) of apps the user turned on.</summary>
    public List<string> EnabledApps { get; set; } = new();
    public bool TrayHintShown { get; set; }
    /// <summary>The title bar's pin: keep the window above other windows.</summary>
    public bool AlwaysOnTop { get; set; }
    /// <summary>The key editor's Loop button: the preview plays over and over.</summary>
    public bool PreviewLoop { get; set; } = true;
    /// <summary>
    /// Apps from Flux's releases that this Flux has already had (installed, or offered and installed). Check for
    /// updates adds a release's other apps automatically; one you deleted is in this list, so it isn't added back.
    /// Null until the first scan fills it with what's installed.
    /// </summary>
    public List<string>? KnownApps { get; set; }
    /// <summary>Repository updates come from ("owner/name"); null = the public one.</summary>
    public string? UpdateSource { get; set; }
    /// <summary>Access token for that repository, encrypted for this Windows user.</summary>
    public string? UpdateToken { get; set; }

    static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static HubSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<HubSettings>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch (Exception ex) { Log.Write("Could not read settings.json, using defaults: " + ex.Message); }
        return new();
    }

    public void Save()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write("Could not save settings.json: " + ex.Message); }
    }
}

/// <summary>"Start with Windows": a value under HKCU\...\Run pointing at this exe with --autostart.</summary>
static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "Flux";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Write(on ? "Start with Windows: on" : "Start with Windows: off");
        }
        catch (Exception ex) { Log.Write("Could not change Start with Windows: " + ex.Message); }
    }
}
