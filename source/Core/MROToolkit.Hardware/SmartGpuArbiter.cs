using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

/// <summary>按源独立的时间常数指数滑动平均（EMA）滤波器；无效输入（null/负值/NaN）保持上一平滑值。</summary>
internal sealed class GpuSourceEma
{
	private readonly double _tauSeconds;
	private double _value;
	private long _lastTick;
	private bool _hasValue;

	internal GpuSourceEma(double tauSeconds) => _tauSeconds = tauSeconds > 0 ? tauSeconds : 0.001;

	internal bool HasValue => _hasValue;

	internal double Update(double? sample, long nowTickMs)
	{
		if (!sample.HasValue || double.IsNaN(sample.Value) || sample.Value < 0)
			return _hasValue ? _value : 0.0;

		if (!_hasValue)
		{
			_value = sample.Value;
			_hasValue = true;
			_lastTick = nowTickMs;
			return _value;
		}

		double dt = Math.Max(0.001, (nowTickMs - _lastTick) / 1000.0);
		_lastTick = nowTickMs;
		double alpha = 1.0 - Math.Exp(-dt / _tauSeconds);
		_value = alpha * sample.Value + (1.0 - alpha) * _value;
		return _value;
	}
}

/// <summary>
/// GPU 显示源切换策略（纯逻辑，无硬件访问，可单元测试）：
/// 独显非 D0 立即切核显；切入独显需负载 >= EnterLoad 且不低于核显并驻留 EnterHoldMs；
/// 切回核显需独显负载低于 HoldLoad 或核显负载高出独显 HysteresisPercent 以上并驻留 ExitHoldMs。
/// </summary>
internal sealed class GpuSourceSwitchPolicy
{
	private readonly int _enterLoad;
	private readonly int _holdLoad;
	private readonly int _hysteresisPercent;
	private readonly long _enterHoldMs;
	private readonly long _exitHoldMs;
	private long _candidateSinceTick;
	private bool _candidateTarget;
	private bool _hasCandidate;

	internal GpuSourceSwitchPolicy(
		int enterLoad = 10, int holdLoad = 5, int hysteresisPercent = 3,
		long enterHoldMs = 2500, long exitHoldMs = 5000)
	{
		_enterLoad = enterLoad;
		_holdLoad = holdLoad;
		_hysteresisPercent = hysteresisPercent;
		_enterHoldMs = enterHoldMs;
		_exitHoldMs = exitHoldMs;
	}

	internal bool UseDgpu { get; private set; }

	internal bool Decide(bool dgpuAwake, int? dgpuLoad, int? igpuLoad, long nowTickMs)
	{
		if (!dgpuAwake)
		{
			UseDgpu = false;
			_hasCandidate = false;
			return false;
		}

		int d = Math.Max(0, dgpuLoad ?? 0);
		bool wantDgpu = !UseDgpu
			? d >= _enterLoad && (!igpuLoad.HasValue || d > igpuLoad.Value)
			: d >= _holdLoad && !(igpuLoad.HasValue && igpuLoad.Value > d + _hysteresisPercent);

		if (wantDgpu == UseDgpu)
		{
			_hasCandidate = false;
			return UseDgpu;
		}

		if (!_hasCandidate || wantDgpu != _candidateTarget)
		{
			_candidateSinceTick = nowTickMs;
			_candidateTarget = wantDgpu;
			_hasCandidate = true;
		}
		long holdMs = wantDgpu ? _enterHoldMs : _exitHoldMs;
		if (nowTickMs - _candidateSinceTick >= holdMs)
		{
			UseDgpu = wantDgpu;
			_hasCandidate = false;
		}
		return UseDgpu;
	}
}

/// <summary>
/// 混合显卡机型（Intel CPU + 独显）的 GPU 显示源智能仲裁：按两侧负载高低选择展示哪一块 GPU，
/// 替代原先仅按独显 D0 电源态切换并清空字段的行为，避免独显被其它程序短暂唤醒时读数在独显值与「—」之间跳动。
///
/// 适用范围与硬约束：
///  - 仅在 Intel CPU、存在独显、且配置 gpu_smart_source_switch 未设为 0 时生效；其它平台返回 null，完全走原逻辑。
///  - 绝不调用任何会唤醒独显的接口；独显占用只读取 NvmlHelper 已缓存/已确认 D0 的快照（NvmlHelper 自身先用 PnP 电源态判断 D0）。
///  - 核显占用来自 Windows GPU Engine 的核显 LUID 3D 引擎计数器，频率来自 Level Zero；
///    核显功耗取 RAPL PP1 域（Windows 自带 Energy Meter 的 *_PP1 功率计数器，mW 换算为 W）——PP1 专属于处理器核显，
///    不用 L0/IGCL 功耗域是因为 L0 功耗域在多数混合显卡 Intel 平台上覆盖整个 CPU 封装而非纯核显；
///    闲时 PP1 物理值较小（0.05~0.6W 级）属正常，负载上升时随之爬升；若本机无 PP1 计数器则显示空值而不伪造。
///    核显温度优先取 L0 温度传感器（部分 Core Ultra/Arc 核显提供），缺失时退回同片封装 CPU 温度作物理代理并明确注释；
///    核显显存占用取 Windows GPU Adapter Memory 的核显共享显存占用。
///  - 占用/频率/功耗/温度/显存按源分别做 EMA 平滑，切换数据源时不跨卡混算。
/// </summary>
internal static class SmartGpuArbiter
{
	private static readonly IntegratedGpuUsageSampler IgpuUsageSampler = new();
	private static int? _lastIgpuUsage;
	private static readonly GpuSourceSwitchPolicy Policy = new();

	// 按源独立的滤波序列（切换数据源时不重置，避免预热丢值）
	private static readonly GpuSourceEma IgpuLoadEma = new(1.5);
	private static readonly GpuSourceEma IgpuFreqEma = new(2.0);
	private static readonly GpuSourceEma IgpuPowerEma = new(1.8);
	private static readonly GpuSourceEma IgpuTempEma = new(2.5);
	private static readonly GpuSourceEma IgpuVramEma = new(2.0);

	private static readonly GpuSourceEma DgpuLoadEma = new(1.5);
	private static readonly GpuSourceEma DgpuFreqEma = new(1.8);
	private static readonly GpuSourceEma DgpuPowerEma = new(1.8);
	private static readonly GpuSourceEma DgpuTempEma = new(2.5);
	private static readonly GpuSourceEma DgpuVramEma = new(2.0);

	private static bool _loggedInitial;
	private static string _lastLoggedSource = "";

	private static readonly PerformanceCounterCategory GpuMemCategory = new("GPU Adapter Memory");
	private static string? _igpuPrefix;
	private static long _nextPrefixProbe;

	internal static bool IsApplicable(NvmlHelper.TelemetrySnapshot nvidia)
	{
		if (!AppConfig.IsNotFalse("gpu_smart_source_switch")) return false;
		if (!CpuVendor.IsIntel) return false;
		bool hasDgpu = nvidia.Presence != DgpuPresence.Absent
			|| (Program.hw != null && (Program.hw.DgpuEverPresent || Program.hw.DgpuGeneration != DgpuGenerationKind.NoDgpu));
		return hasDgpu;
	}

	/// <summary>返回应写入快照 PreferIntegratedGpu 的值；返回 null 表示本机不适用，调用方沿用原逻辑。</summary>
	internal static bool? Apply(NvmlHelper.TelemetrySnapshot nvidia)
	{
		if (!IsApplicable(nvidia)) return null;

		long now = Environment.TickCount64;
		int rawDgpuTemp = HardwareControl.gpuTemp;
		int rawDgpuFreq = HardwareControl.gpuCoreFreq;
		float? rawDgpuPower = HardwareControl.gpuPower;
		int? rawDgpuVram = HardwareControl.vramUsedMb;

		int? dLoad = nvidia.Awake ? nvidia.Utilization : null;
		int dEff = dLoad ?? (nvidia.Awake ? HardwareControl.gpuUsage : 0) ?? 0;

		double dLoadS = DgpuLoadEma.Update(nvidia.Awake ? dEff : null, now);
		double dTempS = DgpuTempEma.Update(rawDgpuTemp > 0 ? rawDgpuTemp : null, now);
		double dFreqS = DgpuFreqEma.Update(rawDgpuFreq > 0 ? rawDgpuFreq : null, now);
		double dPwrS = DgpuPowerEma.Update(rawDgpuPower is > 0 ? rawDgpuPower.Value : null, now);
		long? smiVramMb = nvidia.Awake ? nvidia.MemoryUsedMb : null;
		double? dVramInput = smiVramMb is >= 0 ? (double)smiVramMb.Value : (rawDgpuVram is >= 0 ? rawDgpuVram.Value : null);
		double dVramS = DgpuVramEma.Update(dVramInput, now);

		int? igpuLoad = null;
		try { igpuLoad = IgpuUsageSampler.Sample(); } catch { }
		if (igpuLoad.HasValue) _lastIgpuUsage = igpuLoad;
		int iEff = igpuLoad ?? _lastIgpuUsage ?? 0;

		// L0 只取频率与可选温度；其功耗域在多数平台上覆盖整个 CPU 封装，不能当作纯核显功耗显示。
		double? l0Freq = null, l0Temp = null;
		try
		{
			if (IntelLevelZeroTelemetry.TryRead(out var f, out _, out var t, out _))
			{
				l0Freq = f;
				l0Temp = t;
			}
		}
		catch { }
		float? igpuPp1Power = TryReadIgpuPp1PowerWatts();

		bool iUseL0Temp = l0Temp is > 0 and < 150;
		double iLoadS = IgpuLoadEma.Update(igpuLoad ?? (double?)iEff, now);
		double iFreqS = IgpuFreqEma.Update(l0Freq is > 0 and < 6000 ? l0Freq : null, now);
		double iPwrS = IgpuPowerEma.Update(igpuPp1Power is >= 0 and <= 200 ? (double)igpuPp1Power.Value : null, now);
		double iTempS = IgpuTempEma.Update(iUseL0Temp ? l0Temp : (HardwareControl.cpuTemp > 0 ? HardwareControl.cpuTemp : (double?)null), now);
		int? vramMb = SampleIgpuSharedVramMb();
		double iVramS = IgpuVramEma.Update(vramMb is >= 0 ? vramMb.Value : null, now);

		bool useDgpu = Policy.Decide(nvidia.Awake, dEff, igpuLoad, now);

		string source = useDgpu ? "dGPU" : "iGPU";
		if (!_loggedInitial || source != _lastLoggedSource)
		{
			_loggedInitial = true;
			_lastLoggedSource = source;
			Logger.WriteLineThrottled("smart-gpu-source",
				$"[gpu-smart] 当前展示 GPU 数据源={source} · 核显负载={iEff}% · 独显负载={(nvidia.Awake ? dEff.ToString() : "休眠/无")} · 独显D0={nvidia.Awake}",
				10000);
		}

		if (useDgpu)
		{
			if (DgpuLoadEma.HasValue) HardwareControl.gpuUsage = (int)Math.Round(dLoadS);
			if (DgpuTempEma.HasValue) HardwareControl.gpuTemp = (int)Math.Round(dTempS);
			if (DgpuFreqEma.HasValue) HardwareControl.gpuCoreFreq = (int)Math.Round(dFreqS);
			if (DgpuPowerEma.HasValue) HardwareControl.gpuPower = (float)Math.Round(dPwrS, 1);
			if (DgpuVramEma.HasValue) HardwareControl.vramUsedMb = (int)Math.Round(dVramS);
			return false;
		}

		HardwareControl.gpuUsage = (int)Math.Round(iLoadS);
		if (IgpuFreqEma.HasValue) HardwareControl.gpuCoreFreq = (int)Math.Round(iFreqS);
		HardwareControl.gpuPower = IgpuPowerEma.HasValue ? (float)Math.Round(iPwrS, 2) : (float?)null;
		if (IgpuTempEma.HasValue) HardwareControl.gpuTemp = (int)Math.Round(iTempS);
		HardwareControl.gpuMemoryClockMhz = 0;
		HardwareControl.vramUsedMb = IgpuVramEma.HasValue ? (int)Math.Round(iVramS) : (int?)null;
		HardwareControl.vramUsage = null;
		return true;
	}


	private static readonly object EnergyMeterGate = new();
	private static List<PerformanceCounter>? _pp1Counters;

	internal static bool IsPp1RailName(string instanceName) =>
		!string.IsNullOrEmpty(instanceName)
		&& !instanceName.Equals("_Total", StringComparison.OrdinalIgnoreCase)
		&& instanceName.EndsWith("_PP1", StringComparison.OrdinalIgnoreCase);

	internal static double SumValidPowerMilliwatts(IEnumerable<float> values)
	{
		double sum = 0;
		foreach (float v in values)
		{
			if (float.IsNaN(v) || float.IsInfinity(v) || v < 0) continue;
			sum += v;
		}
		return sum;
	}

	/// <summary>
	/// 读取 Windows 自带 Energy Meter 的 RAPL PP1 功率计数器（NextValue() 返回 PDH 格式化的 mW 值，除以 1000 得 W）。
	/// 纯性能计数器，不加载内核驱动、不访问 NVML，绝不唤醒独显。首次调用用于建立计数基线，下一轮返回数值。
	/// </summary>
	private static float? TryReadIgpuPp1PowerWatts()
	{
		lock (EnergyMeterGate)
		{
			try
			{
				if (_pp1Counters == null)
				{
					var list = new List<PerformanceCounter>();
					try
					{
						var cat = new PerformanceCounterCategory("Energy Meter");
						foreach (string inst in cat.GetInstanceNames())
						{
							if (!IsPp1RailName(inst)) continue;
							var pc = new PerformanceCounter("Energy Meter", "Power", inst, true);
							pc.NextValue();
							list.Add(pc);
						}
					}
					catch
					{
						foreach (var c in list) c.Dispose();
						return null;
					}
					_pp1Counters = list;
					return null;
				}
				if (_pp1Counters.Count == 0) return null;
				var values = new List<float>(_pp1Counters.Count);
				foreach (var c in _pp1Counters) values.Add(c.NextValue());
				double watts = SumValidPowerMilliwatts(values) / 1000.0;
				return watts >= 0 && watts <= 200 ? (float)watts : null;
			}
			catch
			{
				try { if (_pp1Counters != null) foreach (var c in _pp1Counters) c.Dispose(); } catch { }
				_pp1Counters = null;
				return null;
			}
		}
	}

	private static int? SampleIgpuSharedVramMb()
	{
		try
		{
			long now = Environment.TickCount64;
			if (now >= _nextPrefixProbe)
			{
				_nextPrefixProbe = now + 15000;
				_igpuPrefix = GpuRouteProbe.ReadIntegratedAdapterCounterPrefix()?.TrimStart('_');
			}
			if (string.IsNullOrEmpty(_igpuPrefix)) return null;
			var counters = GpuMemCategory.ReadCategory()["Shared Usage"];
			if (counters == null) return null;
			float total = 0f;
			bool any = false;
			foreach (string key in counters.Keys)
			{
				if (key.IndexOf(_igpuPrefix, StringComparison.OrdinalIgnoreCase) < 0) continue;
				any = true;
				float v = counters[key].Sample.RawValue;
				if (v > 0) total += v;
			}
			if (!any) return null;
			return (int)Math.Clamp(Math.Round(total / (1024f * 1024f)), 0f, int.MaxValue);
		}
		catch
		{
			return null;
		}
	}
}
