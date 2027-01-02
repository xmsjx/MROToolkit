using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Gpu;

namespace MROToolkit.Monitoring;

/// <summary>按需启动 PresentMon，后台消费帧事件，界面只读取统计快照。</summary>
public static class FrameRateMonitor
{
    private static readonly object Gate = new();
    private static CancellationTokenSource _cancellation;
    private static Task _run = Task.CompletedTask;
    private static FrameRateSnapshot _snapshot = new(null, null, null, "", "帧率采集未启用");
    private static bool _closed;

    public static FrameRateSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public static void SetEnabled(bool enabled)
    {
        lock (Gate)
        {
            if (_closed || enabled == (_cancellation != null)) return;
            _cancellation?.Cancel();
            _cancellation = null;
            Volatile.Write(ref _snapshot, new(null, null, null, "", enabled ? "正在启动帧率采集" : "帧率采集未启用"));
            if (!enabled) return;
            var cancellation = _cancellation = new CancellationTokenSource();
            Task previous = _run;
            _run = Task.Run(async () =>
            {
                try
                {
                    await previous.ConfigureAwait(false);
                    await RunAsync(cancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Logger.WriteError("[fps] 采集失败：" + ex.Message);
                    Volatile.Write(ref _snapshot, new(null, null, null, "", "帧率采集失败，请重新开启悬浮窗"));
                }
                finally
                {
                    lock (Gate)
                    {
                        if (ReferenceEquals(_cancellation, cancellation)) _cancellation = null;
                        cancellation.Dispose();
                    }
                }
            });
        }
    }

    public static void Shutdown()
    {
        Task run;
        lock (Gate)
        {
            _closed = true;
            _cancellation?.Cancel();
            _cancellation = null;
            run = _run;
        }
        try { run.Wait(4000); } catch (AggregateException) { }
    }

    private static async Task RunAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string executable = Path.Combine(AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");
        if (!File.Exists(executable))
        {
            Volatile.Write(ref _snapshot, new(null, null, null, "", "缺少 PresentMon 帧率采集组件"));
            Logger.WriteError("[fps] 缺少采集组件：" + executable);
            return;
        }
        int attempt = 0;
        while (!cancellation.IsCancellationRequested)
        {
            // MRT 非正常退出（崩溃 / 断电 / 被结束进程）时 PresentMon 来不及注销 ETW 会话，
            // 残留会话会持续占缓冲并让新实例采集不到数据。每次启动前清掉其它 MRT 进程遗留的会话。
            PruneOrphanSessions(Environment.ProcessId);
            string session = "MROToolkit-FPS-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
            var statistics = new FrameRateStatistics();
            using var process = new Process { StartInfo = StartInfo(executable) };
            WorkerProcessJob job = null;
            Thread output = null;
            string error = "";
            int target = 0;
            bool started = false;
            try
            {
                job = new WorkerProcessJob();
                foreach (string argument in new[] { "--output_stdout", "--no_console_stats", "--v2_metrics", "--track_frame_type",
                    "--no_track_gpu", "--no_track_input", "--session_name", session,
                    "--exclude", Path.GetFileName(Environment.ProcessPath), "--set_circular_buffer_size", "8192" })
                    process.StartInfo.ArgumentList.Add(argument);
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.ErrorDataReceived += (_, args) =>
                {
                    if (!string.IsNullOrWhiteSpace(args.Data))
                        Volatile.Write(ref error, args.Data.Length > 512 ? args.Data[..512] : args.Data);
                };
                cancellation.ThrowIfCancellationRequested();
                process.Start();
                started = true;
                job.Assign(process);
                process.BeginErrorReadLine();
                output = new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = process.StandardOutput.ReadLine()) != null)
                            statistics.Accept(line, Environment.TickCount64);
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
                }) { IsBackground = true, Name = "MRT FPS CSV" };
                output.Start();
                Logger.WriteInfo("[fps] 帧率采集已启动 · 会话=" + session);
                while (!process.HasExited)
                {
                    cancellation.ThrowIfCancellationRequested();
                    GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
                    if (foreground > 0 && foreground != Environment.ProcessId && foreground != target)
                    {
                        try
                        {
                            using var foregroundProcess = Process.GetProcessById((int)foreground);
                            statistics.SetTarget((int)foreground, foregroundProcess.ProcessName);
                            target = (int)foreground;
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    }
                    FrameRateSnapshot snapshot = statistics.Read(Environment.TickCount64);
                    if (!string.IsNullOrEmpty(Volatile.Read(ref error)) && snapshot.Fps == null)
                        snapshot = snapshot with { Status = "帧率采集暂不可用 · " + Volatile.Read(ref error) };
                    Volatile.Write(ref _snapshot, snapshot);
                    await Task.Delay(500, cancellation).ConfigureAwait(false);
                }
                throw new IOException("采集器退出，代码=" + process.ExitCode + " · " + Volatile.Read(ref error));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.WriteLineThrottled("fps-capture", "[fps] 采集失败：" + ex.Message, 60000);
                string reason = Volatile.Read(ref error).Contains("access denied", StringComparison.OrdinalIgnoreCase)
                    ? "帧率采集权限不足，请以管理员身份运行 MRT" : "帧率采集失败，稍后重试";
                Volatile.Write(ref _snapshot, new(null, null, null, "", reason));
            }
            finally
            {
                if (started)
                {
                    // 仅停止本次创建的会话，再回收进程树。
                    StopSession(executable, session);
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        Logger.WriteError("[fps] 采集进程回收失败：" + ex.Message);
                    }
                    output?.Join(500);
                    Logger.WriteInfo("[fps] 帧率采集已停止 · 会话=" + session);
                }
                job?.Dispose();
            }
            await Task.Delay(Math.Min(30000, 3000 * ++attempt), cancellation).ConfigureAwait(false);
        }
    }

    private const string SessionPrefix = "MROToolkit-FPS-";

    /// <summary>停止其它（已退出）MRT 进程遗留的帧率采集 ETW 会话，避免与新实例冲突。</summary>
    private static void PruneOrphanSessions(int currentPid)
    {
        try
        {
            string output = RunTool("logman", "query -ets", 4000);
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                int start = line.IndexOf(SessionPrefix, StringComparison.Ordinal);
                if (start < 0) continue;
                string session = line[start..].Split(' ', '\t')[0].Trim();
                if (session.Length <= SessionPrefix.Length || !session.StartsWith(SessionPrefix, StringComparison.Ordinal)) continue;
                if (session.StartsWith(SessionPrefix + currentPid + "-", StringComparison.Ordinal)) continue;
                RunTool("logman", "stop \"" + session + "\" -ets", 3000);
                Logger.WriteInfo("[fps] 已清理残留会话 · " + session);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[fps] 清理残留会话失败：" + ex.Message);
        }
    }

    private static string RunTool(string file, string arguments, int timeoutMs)
    {
        using var tool = new Process
        {
            StartInfo = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            }
        };
        tool.Start();
        string text = tool.StandardOutput.ReadToEnd() + tool.StandardError.ReadToEnd();
        if (!tool.WaitForExit(timeoutMs)) { try { tool.Kill(); } catch { } }
        return text;
    }

    private static ProcessStartInfo StartInfo(string executable) => new(executable)
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)
    };

    private static void StopSession(string executable, string session)
    {
        try
        {
            using var cleanup = new Process { StartInfo = StartInfo(executable) };
            foreach (string argument in new[] { "--session_name", session, "--terminate_existing_session", "--no_csv", "--no_console_stats" })
                cleanup.StartInfo.ArgumentList.Add(argument);
            cleanup.Start();
            if (!cleanup.WaitForExit(1500)) cleanup.Kill(entireProcessTree: true);
        }
        catch (Exception ex) { Logger.WriteError("[fps] 会话回收失败：" + ex.Message); }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
