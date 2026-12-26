using Microsoft.Win32;
using System;

// Custom Theme detector from checking the Windows Registry.
// WindowsThemeHelper.GetCurrentWindowsTheme and MicaWPFServiceUtility.ThemeService.CurrentTheme will return the wrong value
// for custom themes (ie. Windows mode = dark and App mode = light and vice versa).
// App and shell preferences can be absent independently on older Windows builds.

// Usage:
// WindowsThemeDetector.GetWindowsTheme(out var appTheme, out var systemTheme);
// Console.WriteLine($"App Theme: {appTheme}");
// Console.WriteLine($"System Theme: {systemTheme}");

/// <summary>
/// 从 Windows 个性化注册表读取应用和系统主题。
/// Reads application and system themes from the Windows personalization registry.
/// </summary>
public class WindowsThemeDetector
{
    private const string RegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppThemeValueName = "AppsUseLightTheme";
    private const string SystemThemeValueName = "SystemUsesLightTheme";

    /// <summary>主题模式。/ Theme mode.</summary>
    public enum ThemeMode
    {
        Light,
        Dark,
        Unknown
    }

    /// <summary>
    /// 获取当前应用和系统主题。
    /// Gets the current theme for applications and the system.
    /// </summary>
    public static void GetWindowsTheme(out ThemeMode appTheme, out ThemeMode systemTheme)
    {
        appTheme = GetThemeFromRegistry(AppThemeValueName);
        systemTheme = ReadTaskbarTheme();
    }

    // A failed read must not look like a switch to light mode and evict a valid sample.
    internal static ThemeMode ReadTaskbarTheme() => ResolveTaskbarTheme(
        Environment.OSVersion.Version.Build, GetThemeFromRegistry(SystemThemeValueName, ThemeMode.Unknown));

    // Windows 10 1809 shipped with a dark taskbar. The light shell first appeared in build 18282.
    // Keep this fallback specific to the taskbar so application windows still follow their own preference.
    internal static ThemeMode ResolveTaskbarTheme(int build, ThemeMode preference) =>
        preference == ThemeMode.Unknown && build < 18282 ? ThemeMode.Dark : preference;

    private static ThemeMode GetThemeFromRegistry(string valueName, ThemeMode fallback = ThemeMode.Light)
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
            {
                object? registryValue = key?.GetValue(valueName);

                return registryValue switch
                {
                    1 => ThemeMode.Light,
                    0 => ThemeMode.Dark,
                    _ => fallback
                };
            }
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
