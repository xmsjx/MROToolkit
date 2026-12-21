using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace MROToolkit.Desktop.Services;

/// <summary>按 TopLapRGB 的 openInAppWindow 设置打开控制台：优先 Edge/Chrome 无地址栏窗口，失败回退默认浏览器。</summary>
internal static class TopLapRgbConsoleLauncher
{
    private static readonly (string ExeName, string[] FallbackRelativePaths)[] AppWindowBrowsers =
    [
        ("msedge.exe", [@"Microsoft\Edge\Application\msedge.exe"]),
        ("chrome.exe", [@"Google\Chrome\Application\chrome.exe"]),
    ];

    internal static bool Open(string url, bool openInAppWindow, Action<string>? log = null)
    {
        if (openInAppWindow && TryOpenInAppWindow(url, log)) return true;
        return OpenDefaultBrowser(url, log);
    }

    private static bool TryOpenInAppWindow(string url, Action<string>? log)
    {
        foreach (var (exeName, relativePaths) in AppWindowBrowsers)
        {
            string? exePath = FindBrowserExecutable(exeName, relativePaths);
            if (string.IsNullOrEmpty(exePath)) continue;
            try
            {
                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add($"--app={url}");
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"独立窗口启动失败（{exeName}）：{ex.Message}，将尝试其他浏览器或回退默认浏览器");
            }
        }
        return false;
    }

    private static bool OpenDefaultBrowser(string url, Action<string>? log)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"无法自动打开浏览器：{ex.Message}");
            return false;
        }
    }

    private static string? FindBrowserExecutable(string exeName, string[] relativePaths)
    {
        string registrySubKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(registrySubKey);
                string? value = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    string candidate = value.Trim().Trim('"');
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // 注册表不可读时继续尝试常见安装路径
            }
        }

        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];
        foreach (string baseDir in roots)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            foreach (string rel in relativePaths)
            {
                string candidate = Path.Combine(baseDir, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
