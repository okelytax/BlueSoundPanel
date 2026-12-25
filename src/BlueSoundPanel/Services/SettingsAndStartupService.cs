using System.IO;
using System.Text.Json;
using BlueSoundPanel.Models;
using Microsoft.Win32;

namespace BlueSoundPanel.Services;

public sealed class SettingsAndStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "BlueSoundPanel";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;

    public SettingsAndStartupService(string? customSettingsPath = null)
    {
        _settingsPath = customSettingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueSoundPanel",
            "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            string json = File.ReadAllText(_settingsPath);
            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (parsed is null)
                return new AppSettings();

            // Re-wrap with case-insensitive comparer after JSON deserialization.
            parsed.FavoriteMacAddresses = new HashSet<string>(
                parsed.FavoriteMacAddresses.Select(BluetoothDeviceInfo.NormalizeMacAddress).Where(m => !string.IsNullOrEmpty(m)),
                StringComparer.OrdinalIgnoreCase);

            return parsed;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = _settingsPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        catch
        {
            // Non-fatal persistence failure; keep runtime responsive.
        }
    }

    public bool IsStartWithWindowsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            object? value = key?.GetValue(RunValueName);
            return value is string str && !string.IsNullOrWhiteSpace(str);
        }
        catch
        {
            return false;
        }
    }

    public bool SetStartWithWindows(bool enabled, out string? error)
    {
        error = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                                     ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                error = "Could not open HKCU Run registry key.";
                return false;
            }

            if (!enabled)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
                return true;
            }

            string? processPath = Environment.ProcessPath;
            if (!TryFormatQuotedExecutableCommand(processPath, out string quotedCommand, out error))
                return false;

            key.SetValue(RunValueName, quotedCommand, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Validates that the startup target is an existing .exe and wraps it in quotes
    /// to prevent unquoted-path execution vulnerabilities in HKCU\...\Run.
    /// </summary>
    public static bool TryFormatQuotedExecutableCommand(
        string? executablePath,
        out string quotedCommand,
        out string? error)
    {
        quotedCommand = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            error = "Unable to resolve current executable path.";
            return false;
        }

        string fullPath = Path.GetFullPath(executablePath);
        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "Startup path must point to a Windows executable (.exe).";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            error = "Executable file does not exist on disk.";
            return false;
        }

        if (fullPath.Contains('"'))
        {
            error = "Executable path contains invalid quote characters.";
            return false;
        }

        quotedCommand = $"\"{fullPath}\" --minimized";
        return true;
    }
}
