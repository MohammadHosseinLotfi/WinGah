using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using WinGah.Models;

namespace WinGah.Services;

public sealed class SettingsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppRunValueName = "WinGah";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }

    public SettingsService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinGah");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = Load();
        // Keep StartWithWindows synced with actual registry state
        Current.StartWithWindows = IsStartupEnabledInRegistry();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // Fall back to clean defaults
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Current, JsonOpts);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Best-effort persistence
        }
    }

    public bool IsStartupEnabledInRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppRunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public bool SetStartWithWindows(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null) return false;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(AppRunValueName, $"\"{exePath}\"");
            }
            else
            {
                if (key.GetValue(AppRunValueName) is not null)
                    key.DeleteValue(AppRunValueName, false);
            }

            Current.StartWithWindows = enabled;
            Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// True if Windows 11 apps use light theme (AppsUseLightTheme == 1).
    /// </summary>
    public static bool IsWindowsAppsLightTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, false);
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false; // Default to modern dark
    }

    /// <summary>
    /// True if Windows 11 taskbar/system uses light theme (SystemUsesLightTheme == 1).
    /// </summary>
    public static bool IsWindowsTaskbarLightTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, false);
            if (key?.GetValue("SystemUsesLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false;
    }
}
