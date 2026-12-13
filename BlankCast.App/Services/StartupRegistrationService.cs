using System;
using Microsoft.Win32;

namespace BlankCast.App.Services;

public static class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BlankCast";

    public static void Apply(bool enable, string? exePath = null)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                                  ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enable)
            {
                string resolved = !string.IsNullOrWhiteSpace(exePath)
                    ? exePath
                    : (Environment.ProcessPath ?? string.Empty);

                if (string.IsNullOrWhiteSpace(resolved) || !resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                key.SetValue(ValueName, $"\"{resolved}\" --background", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            App.WriteLog($"[STARTUP] Failed to update Windows Run key: {ex.Message}");
        }
    }
}
