using System;
using System.IO;
using Microsoft.Win32;

namespace QuietTranslate;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string Argument = "--startup";

    internal static bool? IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Edition.AppId) is string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static void SaveWith(bool? enabled, Action save)
    {
        if (!enabled.HasValue) { save(); return; }
        string? command = enabled.Value ? CommandFor(Path.Combine(AppContext.BaseDirectory, "QuietTranslate.exe")) : null;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey) ??
            throw new InvalidOperationException("无法修改开机启动。请检查 Windows 启动项权限。");
        var previous = key.GetValue(Edition.AppId, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (Equals(previous, command)) { save(); return; }
        var previousKind = previous == null ? RegistryValueKind.None : key.GetValueKind(Edition.AppId);
        if (command == null) key.DeleteValue(Edition.AppId, false);
        else key.SetValue(Edition.AppId, command, RegistryValueKind.String);
        try { save(); }
        catch
        {
            if (previous == null) key.DeleteValue(Edition.AppId, false);
            else key.SetValue(Edition.AppId, previous, previousKind);
            throw;
        }
    }

    internal static string CommandFor(string executable)
    {
        if (!File.Exists(executable))
            throw new InvalidOperationException("找不到 QuietTranslate.exe。请从解压后的应用目录运行轻译。");
        return $"\"{executable}\" {Argument}";
    }
}
