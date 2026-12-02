using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace QuietTranslate;

internal static class StartupRegistration
{
    private const string LegacyRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string Argument = "--startup";

    internal static string ShortcutPath(string directory) => Path.Combine(directory, Edition.AppId + ".lnk");
    private static string UserStartupDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    internal static bool IsEnabled()
    {
        string directory = UserStartupDirectory;
        if (directory.Length > 0 && File.Exists(ShortcutPath(directory))) return true;
        return ReadLegacy() == true;
    }

    internal static string SetEnabled(bool enabled)
    {
        string directory = UserStartupDirectory;
        if (directory.Length == 0) throw new InvalidOperationException("找不到 Windows 的当前用户启动文件夹。");
        string path = ShortcutPath(directory);
        if (enabled)
        {
            string executable = Path.Combine(AppContext.BaseDirectory, "QuietTranslate.exe");
            if (!File.Exists(executable))
                throw new InvalidOperationException("找不到 QuietTranslate.exe，请从解压后的文件夹启动轻译。");
            WriteShortcut(directory, executable);
        }
        else File.Delete(path);

        var legacy = ReadLegacy();
        if (legacy != false)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, writable: true);
                key?.DeleteValue(Edition.AppId, throwOnMissingValue: false);
            }
            catch (Exception ex) when (Unavailable(ex))
            {
                if (!enabled && legacy == true)
                    throw new InvalidOperationException("旧版启动项仍在，请在 Windows 设置 → 应用 → 启动中关闭轻译。", ex);
                if (!enabled)
                    return "已关闭轻译的启动快捷方式。旧版启动项状态未知，可在 Windows 设置 → 应用 → 启动中查看。";
            }
        }
        return enabled ? "已开启。下次登录 Windows 后，轻译直接进入托盘。" : "已关闭登录启动。";
    }

    internal static void WriteShortcut(string directory, string executable)
    {
        Directory.CreateDirectory(directory);
        string staged = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".lnk");
        object? shortcut = null;
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(staged);
            dynamic link = shortcut;
            link.TargetPath = executable;
            link.Arguments = Argument;
            link.WorkingDirectory = Path.GetDirectoryName(executable)!;
            link.Description = "轻译 · " + Edition.Label;
            link.Save();
            File.Move(staged, ShortcutPath(directory), overwrite: true);
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
            File.Delete(staged);
        }
    }

    private static bool? ReadLegacy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey);
            return key?.GetValue(Edition.AppId) is string;
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool Unavailable(Exception error) =>
        error is UnauthorizedAccessException or System.Security.SecurityException or IOException;
}
