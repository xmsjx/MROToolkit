using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

/// <summary>
/// 同方控制模式：<see cref="TongfangControlMode.TongfangEC" /> 为本地 EC 接管，
/// <see cref="TongfangControlMode.TongfangGCU" /> 为使用兼容官方后台 GCUBridge/GCUService 的模式。
/// </summary>
public enum TongfangControlMode
{
    TongfangEC,
    TongfangGCU
}

/// <summary>
/// 同方控制模式策略（单一判据入口）：大类范围、是否提供 TongfangGCU、默认/固定模式与是否允许切换。
/// <para>只读机型事实；实际功能通道仍由声明表与探测门控决定。</para>
/// </summary>
internal readonly record struct TongfangControlModePolicy(bool InScope, bool SupportsGcu)
{
    /// <summary>固定 TongfangEC：在同方控制体系内，但不提供 TongfangGCU 选择。</summary>
    internal bool FixedEc => InScope && !SupportsGcu;

    /// <summary>是否允许在 TongfangEC / TongfangGCU 之间切换。</summary>
    internal bool AllowsSwitch => SupportsGcu;
}

/// <summary>同方控制模式（TongfangEC / TongfangGCU）：策略判定、模式切换与配置读写。</summary>
public static class TongfangControlModeService
{
    internal const string ControlModeKey = "tongfang_control_mode";
    internal const string LegacyDirectKey = "gcu_ec_direct";
    internal const string LegacyExperimentKey = "gcu_ec_experiment";
    internal const string ControlModeEnvVar = "MRT_TONGFANG_CONTROL_MODE";
    internal const string LegacyDirectEnvVar = "LM_GCU_EC_DIRECT";

    private static int _active;

    /// <summary>机型声明表（一次加载，策略判定复用；不在每次查询时重读 JSON）。</summary>
    private static readonly Lazy<ModelRegistryData> Registry = new(
        ModelRegistryData.Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>统一策略入口：是否在同方控制模式体系内 / 是否支持 TongfangGCU。</summary>
    internal static TongfangControlModePolicy PolicyFor(MachineIdentity identity)
    {
        if (identity == null)
        {
            return new TongfangControlModePolicy(false, false);
        }
        // 同方大类（含 Intel NUC/UMI）；无界 LNL（含亿道）与无界 16 Pro 不属于这套控制模式。
        bool inScope = identity.TongfangFamily && !identity.WujieLnlFamily && !identity.Wujie16ProFamily;
        if (!inScope)
        {
            return new TongfangControlModePolicy(false, false);
        }
        // 机型声明里 controlMode = none ⇒ 固定 TongfangEC（10/16/20 系、NUC X15、Intel UMI）；
        // 其余同方大类（含 AMD UMI）提供 TongfangGCU。
        return new TongfangControlModePolicy(true, !DeclaresNoControlModeSwitch(identity));
    }

    /// <summary>
    /// 机型声明是否明确写了 <c>controlMode = none</c>（不提供 TongfangEC / TongfangGCU 切换）。
    /// <para>只做纯匹配：读 <see cref="MachineIdentity" /> 字段，不触发声明运行期、也不回读本策略。</para>
    /// </summary>
    private static bool DeclaresNoControlModeSwitch(MachineIdentity identity)
    {
        try
        {
            MachineManifest? manifest = Registry.Value.MatchManifest(identity, out _);
            return manifest != null && manifest.IsNone("controlMode");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[tongfang-mode] 机控声明匹配失败，按未声明控制模式处理：" + ex.Message);
            return false;
        }
    }

    /// <summary>该机型是否提供 TongfangGCU 控制模式。</summary>
    internal static bool IsGcuSupported(MachineIdentity identity) => PolicyFor(identity).SupportsGcu;

    /// <summary>是否在同方控制模式体系内（本地 EC 接管配置只对这些机型生效）。</summary>
    internal static bool IsTongfangEcModeScope(MachineIdentity identity) => PolicyFor(identity).InScope;

    /// <summary>固定 TongfangEC、不提供 TongfangGCU 选择的平台。</summary>
    internal static bool UsesDirectControlByDefault(MachineIdentity identity) => PolicyFor(identity).FixedEc;

    /// <summary>模式名：配置、界面、日志、诊断统一使用这一组名称。</summary>
    internal static string ToName(TongfangControlMode mode) =>
        mode == TongfangControlMode.TongfangEC ? "TongfangEC" : "TongfangGCU";

    /// <summary>解析模式名（纯函数）：TongfangEC / TongfangGCU，兼容 ec / gcu 简写。</summary>
    internal static bool TryParseMode(string? text, out TongfangControlMode mode)
    {
        mode = default;
        string value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }
        if (string.Equals(value, "TongfangEC", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "ec", StringComparison.OrdinalIgnoreCase))
        {
            mode = TongfangControlMode.TongfangEC;
            return true;
        }
        if (string.Equals(value, "TongfangGCU", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "gcu", StringComparison.OrdinalIgnoreCase))
        {
            mode = TongfangControlMode.TongfangGCU;
            return true;
        }
        return false;
    }

    /// <summary>配置里明确选择的控制模式；未配置返回 null。新键优先，旧键只在迁移路径上兜底读取。</summary>
    private static TongfangControlMode? ConfiguredMode
    {
        get
        {
            string? configured = MROToolkit.AppConfig.GetString(ControlModeKey);
            if (TryParseMode(configured, out TongfangControlMode mode))
            {
                return mode;
            }
            // 新键缺失时兼容旧键（静态迁移已把旧键搬到新键；这里兜住迁移前写入或迁移失败的情况）。
            if (MROToolkit.AppConfig.Exists(LegacyDirectKey))
            {
                return MROToolkit.AppConfig.Get(LegacyDirectKey, 0) != 0
                    ? TongfangControlMode.TongfangEC
                    : TongfangControlMode.TongfangGCU;
            }
            return null;
        }
    }

    private static bool HasExplicitModeConfigured() => ConfiguredMode.HasValue;

    /// <summary>环境变量显式指定的控制模式：MRT_TONGFANG_CONTROL_MODE 优先，兼容旧 LM_GCU_EC_DIRECT=1（TongfangEC）。</summary>
    private static TongfangControlMode? EnvironmentMode
    {
        get
        {
            if (TryParseMode(Environment.GetEnvironmentVariable(ControlModeEnvVar), out TongfangControlMode mode))
            {
                return mode;
            }
            if (string.Equals(Environment.GetEnvironmentVariable(LegacyDirectEnvVar), "1", StringComparison.Ordinal))
            {
                return TongfangControlMode.TongfangEC;
            }
            return null;
        }
    }

    /// <summary>生效的显式模式请求：环境变量优先于配置；都没有返回 null。</summary>
    internal static TongfangControlMode? RequestedMode => ResolveRequestedMode(EnvironmentMode, ConfiguredMode);

    /// <summary>纯函数：显式模式请求的优先级（环境变量优先于配置）。</summary>
    internal static TongfangControlMode? ResolveRequestedMode(TongfangControlMode? environmentMode, TongfangControlMode? configuredMode) =>
        environmentMode ?? configuredMode;

    /// <summary>纯函数：按策略、运行期状态和显式请求解析是否处于 TongfangEC。</summary>
    internal static bool ResolveIsEcMode(TongfangControlModePolicy policy, bool runtimeActive, TongfangControlMode? requestedMode)
    {
        if (policy.FixedEc)
        {
            return true;
        }
        if (!policy.AllowsSwitch)
        {
            return false;
        }
        return runtimeActive || requestedMode == TongfangControlMode.TongfangEC;
    }

    /// <summary>运行时已进入 TongfangEC 后端。</summary>
    public static bool IsRuntimeActive =>
        System.Threading.Volatile.Read(ref _active) != 0;

    /// <summary>用户在配置里明确选择 TongfangEC（只对可切换模式的机型有意义）。</summary>
    public static bool IsDirectConfigured
    {
        get
        {
            TongfangControlModePolicy policy = PolicyFor(BackendRouter.CurrentIdentity);
            return policy.AllowsSwitch && ConfiguredMode == TongfangControlMode.TongfangEC;
        }
    }

    /// <summary>生效的显式请求是 TongfangEC（环境变量优先于配置；只对可切换模式的机型有意义）。</summary>
    internal static bool IsEcRequestedExplicitly
    {
        get
        {
            TongfangControlModePolicy policy = PolicyFor(BackendRouter.CurrentIdentity);
            return policy.AllowsSwitch && RequestedMode == TongfangControlMode.TongfangEC;
        }
    }

    private static bool GcuServiceInstalled => Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup("GCUBridge")
        || Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup("GCUService");

    internal static bool GcuServiceKeyExists(string name)
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                "SYSTEM\\CurrentControlSet\\Services\\" + name);
            return key != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>当前控制模式；不属于同方控制模式体系时返回 null。</summary>
    public static TongfangControlMode? CurrentMode =>
        PolicyFor(BackendRouter.CurrentIdentity).InScope
            ? (IsEcMode ? TongfangControlMode.TongfangEC : TongfangControlMode.TongfangGCU)
            : (TongfangControlMode?)null;

    /// <summary>当前控制模式名：TongfangEC / TongfangGCU；不适用时为 none。</summary>
    public static string CurrentModeName =>
        CurrentMode is { } mode ? ToName(mode) : "none";

    public static bool IsEcMode
    {
        get
        {
            TongfangControlModePolicy policy = PolicyFor(BackendRouter.CurrentIdentity);
            return ResolveIsEcMode(policy, IsRuntimeActive, policy.AllowsSwitch ? RequestedMode : null);
        }
    }

    /// <summary>控制模式来源，供日志/诊断区分“固定 EC”“已接管”和“用户选择”。</summary>
    public static string Reason
    {
        get
        {
            MachineIdentity identity = BackendRouter.CurrentIdentity;
            TongfangControlModePolicy policy = PolicyFor(identity);
            if (policy.FixedEc)
            {
                return "TongfangEC(controlMode=none)";
            }
            if (!policy.AllowsSwitch)
            {
                return "none";
            }
            bool requestedEc = RequestedMode == TongfangControlMode.TongfangEC;
            if (IsRuntimeActive)
            {
                return requestedEc ? "TongfangEC(运行期+显式请求)" : "TongfangEC(运行期)";
            }
            if (requestedEc)
            {
                return EnvironmentMode == TongfangControlMode.TongfangEC
                    ? "TongfangEC(环境变量)" : "TongfangEC(配置选择)";
            }
            return "TongfangGCU";
        }
    }

    /// <summary>进入 EC 后端时标记，供灯光/校准/风扇等本地通道判断。</summary>
    public static void MarkActive()
    {
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        if (!PolicyFor(identity).InScope) return;
        System.Threading.Volatile.Write(ref _active, 1);
        Helpers.OfficialConsoleIsolation.NotifyEcTakeoverStateChanged();
        // EC 模式下把「GCU 又起来了」的守护一并挂上（开机就是 EC 模式时也走这里）。
        RefreshIsolationGuard();
    }

    public static void ClearActive()
    {
        System.Threading.Volatile.Write(ref _active, 0);
        Helpers.OfficialConsoleIsolation.NotifyEcTakeoverStateChanged();
    }

    internal static bool ShouldOfferGcuImport(MechrevoHw? hw) => hw != null
        && !hw.IsIp3Mold
        && hw.ActiveBackend != MechrevoBackendKind.Baolongda
        && hw.ActiveBackend != MechrevoBackendKind.LegacyMifs
        && !hw.SmuCustomApu
        && IsGcuSupported(BackendRouter.CurrentIdentity)
        && !MechrevoHw.IsGcuServiceInstalled;

    private static int _connectRetrySuppressed;

    /// <summary>本次运行是否已放弃重试连接 GCU（重启程序后自动恢复）。</summary>
    internal static bool ConnectRetrySuppressed => System.Threading.Volatile.Read(ref _connectRetrySuppressed) != 0;

    /// <summary>用户选择保持 TongfangGCU但不再重试：本次运行不再发起连接，直到下次启动。</summary>
    internal static void SuppressConnectRetryForRun(string reason)
    {
        if (System.Threading.Interlocked.Exchange(ref _connectRetrySuppressed, 1) == 0)
        {
            Logger.WriteLine("[gcu-svc] 本次运行不再重试连接 GCU（" + reason + "）");
        }
    }

    /// <summary>
    /// GCU 不可用（服务没装 / 连不上 / 端口不通）时落到 TongfangEC，并把这次选择<b>记住</b>：
    /// 下次启动 <see cref="IsDirectConfigured" /> 直接成立，开机就是 TongfangEC 就绪，不用再等一轮探测。
    /// <para>幂等：已切过就只补运行时状态，不重复写配置、不重复记日志。</para>
    /// </summary>
    /// <returns>本次是否真的改变了状态（用于调用方决定要不要记日志）。</returns>
    public static bool AutoEnterEcModeWhenGcuMissing(string reason)
    {
        if (!IsGcuSupported(BackendRouter.CurrentIdentity)) return false;
        bool alreadyDirect = ConfiguredMode == TongfangControlMode.TongfangEC;
        bool alreadyActive = IsRuntimeActive;
        if (alreadyDirect && alreadyActive)
        {
            return false;
        }
        MarkActive();
        if (!alreadyDirect)
        {
            WriteConfiguredMode(TongfangControlMode.TongfangEC);
        }
        Logger.WriteError("[gcu-svc] GCU 不可用（" + reason + "）⇒ 已切 TongfangEC"
            + (alreadyDirect ? "（配置已是 TongfangEC，仅补运行时状态）" : "并记住选择，下次启动直接 TongfangEC 就绪"));
        return true;
    }

    private static void WriteConfiguredMode(TongfangControlMode mode)
    {
        MROToolkit.AppConfig.Remove(LegacyExperimentKey);
        MROToolkit.AppConfig.Set(ControlModeKey, ToName(mode));
        // 旧键只在迁移时读取；写入新值后清掉旧键，避免两份配置分叉。
        MROToolkit.AppConfig.Remove(LegacyDirectKey);
        MROToolkit.AppConfig.Flush();
    }

    public static Task<(bool Ok, string Detail)> SetModeAsync(TongfangControlMode mode) =>
        Task.Run(() => SetMode(mode));

    private static (bool Ok, string Detail) SetMode(TongfangControlMode mode)
    {
        if (!FeatureVisibility.ControlModeCard(MROToolkit.Program.hw))
            return (false, "此机型不支持切换控制模式");
        try
        {
            if (mode == TongfangControlMode.TongfangEC)
            {
                // 先停 GCU 服务端，避免它继续覆盖 EC；停完必须核实，停不掉要如实说明。
                MarkActive();
                WriteConfiguredMode(TongfangControlMode.TongfangEC);
                IteLightingLocal.RefreshFromHid();
                // TongfangEC 下 GCU 服务停机并把启动类型改为禁用，开机不再自启。
                var takeover = Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation();
                try { bool notify = TongfangEcControl.TryEnableHotkeyNotify(); Logger.WriteLine("[hotkey] 切 TongfangEC ⇒ AP 位调用结果=" + notify); } catch { }
                return (true, "已切换 TongfangEC · " + takeover.Detail);
            }

            ClearActive();
            StopGcuGuard();
            // 刚切回 TongfangGCU：服务端才拉起，开预热窗口避免误判「GCU 不可用」。
            GcuWarmup.BeginAfterEcSwitchBack();
            WriteConfiguredMode(TongfangControlMode.TongfangGCU);
            bool autoStartReady = StartConfiguredServices();
            // 等 GCU 端口就绪再返回：否则紧随其后的自动重启可能过早判定 GCU 不可用，落回 TongfangEC-only。
            bool ready = false;
            for (int i = 0; i < 20; i++)
            {
                if (ProbeGcuPort())
                {
                    ready = true;
                    break;
                }
                System.Threading.Thread.Sleep(500);
            }
            Logger.WriteLine("[gcu-svc] GCU 端口 13688 就绪=" + ready);
            IteLightingLocal.Invalidate();
            // 回 TongfangGCU：已开启隔离时只关官方界面进程，服务保持运行。
            try { MROToolkit.Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation(); } catch { }
            RefreshIsolationGuard();
            if (!autoStartReady) return (false, "已选择 TongfangGCU，但未能将 GCU 服务设为自动启动。");
            if (!ready) return (false, "已选择 TongfangGCU，GCU 服务已设为自动启动，但端口尚未就绪。");
            return (true, "TongfangGCU 的 GCU 服务已自动启动并就绪");
        }
        catch (Exception ex)
        {
            return (false, ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>
    /// 停 GCU 服务/进程并核实：sc 停服务（服务名可能不存在，返回码记进日志）→ taskkill 补刀 → 复查进程。
    /// <para> 不再像旧实现那样"发完命令就当成功"：GCU 是手动启动的服务，会被别的程序按需拉起。</para>
    /// </summary>
    internal static (bool Ok, string Detail) StopGcuNow()
    {
        List<string> steps = new();
        steps.Add("sc stop GCUBridge=" + RunCapture("sc", "stop GCUBridge").Code);
        steps.Add("sc stop GCUService=" + RunCapture("sc", "stop GCUService").Code);
        System.Threading.Thread.Sleep(600);
        steps.Add("kill GCUService=" + RunCapture("taskkill", "/IM GCUService.exe /F").Code);
        steps.Add("kill GCUBridge=" + RunCapture("taskkill", "/IM GCUBridge.exe /F").Code);
        System.Threading.Thread.Sleep(300);
        bool running = MROToolkit.Helpers.OfficialConsoleIsolation.GcuRuntimeRunning();
        string detail = (running ? "仍在运行" : "已停止") + " · " + string.Join(" ", steps);
        Logger.WriteLine("[gcu-svc] 停 GCU ⇒ " + detail);
        return (!running, detail);
    }

    private static (int Code, string Output) RunCapture(string file, string arguments)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null)
            {
                return (-1, "启动失败");
            }
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(true); } catch { }
                return (-2, "超时");
            }
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.GetType().Name);
        }
    }

    private static readonly object GuardLock = new();
    private static System.Threading.Timer? _guard;
    private static long _fastUntil;
    private static bool _guardEc;

    public static void RefreshIsolationGuard()
    {
        lock (GuardLock)
        {
            bool ec = Helpers.OfficialConsoleIsolation.UsesLocalControl;
            if (!Helpers.OfficialConsoleIsolation.CanIsolate || Helpers.OfficialConsoleIsolation.EcTakeoverChanging
                || (ec ? !Helpers.OfficialConsoleIsolation.EcTakeoverRequested : !Helpers.OfficialConsoleIsolation.IsIsolated))
            {
                StopGcuGuard();
                return;
            }
            if (_guard != null && _guardEc == ec) return;
            StopGcuGuard();
            _guardEc = ec;
            _fastUntil = ec ? Environment.TickCount64 + 120000 : 0;
            _guard = new System.Threading.Timer(GuardTick, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            ScheduleGuard();
        }
    }

    public static void EnsureGuardIfEcMode()
    {
        if (Helpers.OfficialConsoleIsolation.UsesLocalControl && _guard == null) RefreshIsolationGuard();
    }

    private static void StopGcuGuard()
    {
        lock (GuardLock)
        {
            _guard?.Dispose();
            _guard = null;
        }
    }

    internal static void StopIsolationGuard()
    {
        StopGcuGuard();
        Helpers.OfficialConsoleIsolation.StopGuard();
    }

    internal static int GuardDelay(bool fast, bool onBattery) => fast ? 8000 : onBattery ? 60000 : 30000;

    private static void ScheduleGuard()
    {
        bool battery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
        _guard?.Change(GuardDelay(_guardEc && Environment.TickCount64 < _fastUntil, battery), System.Threading.Timeout.Infinite);
    }

    private static void GuardTick(object? state)
    {
        lock (GuardLock)
        {
            if (_guard == null) return;
            try
            {
                var found = Helpers.OfficialConsoleIsolation.ProbeConsoleProcesses(_guardEc);
                if (!found.Ui && !found.Gcu && !(_guardEc && Helpers.OfficialConsoleIsolation.EcReadOnly)) return;
                var result = _guardEc ? Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation()
                    : Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation();
                if (result.Detail.Length > 0) Logger.WriteLine("[official-console] " + result.Detail);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[official-console] 守卫检查失败 " + ex.Message);
            }
            finally { ScheduleGuard(); }
        }
    }

    internal static bool StartConfiguredServices()
    {
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        if (IsEcMode || !IsGcuSupported(identity) || !GcuServiceInstalled) return false;
        var restored = MROToolkit.Helpers.OfficialConsoleIsolation.ResumeGcuServicesForEcMode();
        Logger.WriteLine("[gcu-svc] 服务启动类型恢复：" + restored.Detail);
        bool autoStartReady = restored.Ok;
        bool startNow = !ProbeGcuPort();
        bool explicitGcu = HasExplicitModeConfigured();

        foreach (string name in new[] { "GCUService", "GCUBridge" })
        {
            if (!Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup(name)) continue;
            if (explicitGcu)
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    "SYSTEM\\CurrentControlSet\\Services\\" + name);
                if (key?.GetValue("Start") is not 2)
                {
                    var configure = RunCapture("sc.exe", $"config {name} start= auto");
                    autoStartReady &= configure.Code == 0;
                    Logger.WriteLine($"[gcu-svc] 自动启动 {name}：{configure.Code} {configure.Output}");
                }
            }
            if (!startNow) continue;
            var result = RunCapture("sc.exe", "start " + name);
            Logger.WriteLine($"[gcu-svc] 启动 {name}：{result.Code} {result.Output}");
        }
        return autoStartReady;
    }

    private static bool ProbeGcuPort()
    {
        System.Net.Sockets.TcpClient? client = null;
        try
        {
            client = new System.Net.Sockets.TcpClient();
            Task task = client.ConnectAsync("127.0.0.1", 13688);
            if (task.Wait(300) && client.Connected)
            {
                return true;
            }
            // 超时释放 client 会让在途连接以 SocketError 995 失败，必须接住以免成为未观察异常。
            _ = task.ContinueWith(static t => _ = t.Exception, System.Threading.CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            client?.Dispose();
        }
    }
}
