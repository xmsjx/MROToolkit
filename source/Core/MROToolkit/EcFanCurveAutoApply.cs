using System;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Hardware;
using MROToolkit.Hardware.FanCurve;
using MROToolkit.Mode;

namespace MROToolkit;

/// <summary>曲线重放结果：跳过（该档没开曲线）与失败（写了但没成功）要区别对待。</summary>
internal enum SavedCurveOutcome
{
	Skipped,
	Applied,
	Failed
}

/// <summary>
/// TongfangEC下的自定义风扇曲线开机恢复。
/// <para>EC 的 16 段风扇表放在 HDRAM 里，重启后回到固件默认，因此需要在开机后按上次保存的点位重写一次。</para>
/// <para>触发条件：走同方 EC 通道（非无界/非宝龙达，含 NUC/UMI）、当前档位是自定义档、该档曲线开关未关闭、
/// 且该档保存过占空比点位；温度轴优先用该档保存的温度轴，没有则读 EC 当前表。</para>
/// </summary>
internal static class EcFanCurveAutoApply
{
	private static int _scheduled;

	internal static void Schedule()
	{
		if (!TongfangControlModeService.IsEcMode)
		{
			return;
		}
		if (Program.hw?.WujieSmuApu == true || Program.hw?.UsesBaolongda == true)
		{
			// 这两类各有自己的风扇曲线通道，不走本路径。
			return;
		}
		if (Interlocked.Exchange(ref _scheduled, 1) != 0)
		{
			return;
		}
		_ = Task.Run(async delegate
		{
			try
			{
				// 等档位回读/模式重放稳定（与无界那条一致）。
				await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(continueOnCapturedContext: false);
				ApplyIfNeeded();
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[fan] EC 开机自动曲线失败（已吞掉）：" + ex.GetType().Name + " " + ex.Message);
			}
		});
	}

	private static void ApplyIfNeeded()
	{
		PerfModeService? perf = PerfModeService.Instance;
		PerfModeDefinition? active = perf?.Active;
		if (active == null)
		{
			Logger.WriteLine("[fan] EC 开机自动曲线：当前没有活动档位，跳过");
			return;
		}
		if (!active.IsCustom)
		{
			Logger.WriteLine("[fan] EC 开机自动曲线：当前档位=" + active.Id + "（非自定义），跳过");
			return;
		}
		ApplySavedCurve(active);
	}

	/// <summary>
	/// 按某个档位存档重写一次 EC 风扇表。开机重放与切档共用这条路径：
	/// EC 直连没有固件槽，切到自定义档不会自己把曲线带出来。
	/// </summary>
	internal static SavedCurveOutcome ApplySavedCurve(PerfModeDefinition mode)
	{
		PerfModeSettings settings = PerfModeStore.LoadSettings(mode.Id);
		if (settings.FanCurveOn == false)
		{
			Logger.WriteLine("[fan] EC 自动曲线：档位 " + mode.Id + " 的曲线下发开关=关，跳过");
			return SavedCurveOutcome.Skipped;
		}
		if (settings.CpuFanDuty is not { Length: >= 2 })
		{
			Logger.WriteLine("[fan] EC 自动曲线：档位 " + mode.Id + " 没有保存过曲线点位，跳过");
			return SavedCurveOutcome.Skipped;
		}
		int[] cpuDuty = PadTo16(settings.CpuFanDuty);
		int[] gpuDuty = PadTo16(settings.GpuFanDuty is { Length: >= 2 } savedGpu ? savedGpu : settings.CpuFanDuty);
		string key = string.IsNullOrWhiteSpace(mode.Id) ? "active" : mode.Id;
		byte[]? cpuTemps = ResolveAxis(settings.CpuCurveTemps, "ec_fan_cputemps_" + key);
		byte[]? gpuTemps = ResolveAxis(settings.GpuCurveTemps, "ec_fan_gputemps_" + key);
		if (cpuTemps == null || gpuTemps == null)
		{
			// 没存过温度轴：用 EC 当前表的温度轴（重启后是固件默认轴），只在拿到时才继续。
			if (NucFanTable.TryReadCurrent(out byte[] curCpuTemp, out _, out byte[] curGpuTemp, out _))
			{
				cpuTemps ??= PadTempsTo16(curCpuTemp, FanCurveDefaults.CpuTemperatures);
				gpuTemps ??= PadTempsTo16(curGpuTemp, FanCurveDefaults.GpuTemperatures);
			}
		}
		if (cpuTemps == null || gpuTemps == null)
		{
			Logger.WriteLine("[fan] EC 自动曲线：拿不到温度轴（既未保存也读不到当前表），跳过");
			return SavedCurveOutcome.Failed;
		}
		bool ok = NucFanTable.TryApply(cpuTemps, cpuDuty, gpuTemps, gpuDuty, "自动重放", out string detail,
			NucFanTable.GpuCurveSupported);
		if (!ok)
		{
			// 表没写进去就别动隔离位与斜坡，避免留下"表是旧的、风扇已隔离"的半截状态。
			Logger.WriteLine("[fan] EC 自动曲线（档位=" + mode.Id + "）⇒ 未应用 · " + detail
				+ " · 隔离位与斜坡保持原样");
			return SavedCurveOutcome.Failed;
		}
		bool isolated = NucFanTable.TrySetFanIsolated(true, out string isoDetail);
		bool ramp = NucFanTable.TrySetFanRamp(settings.FanSwitchSpeedOn == true,
			settings.FanSwitchSpeedMs ?? 300, out string rampDetail);
		Logger.WriteLine("[fan] EC 自动曲线（档位=" + mode.Id + "）⇒ "
			+ (isolated && ramp ? "已应用 · " : "曲线已写入，隔离位/斜坡未生效 · ")
			+ detail + " " + isoDetail + " " + rampDetail);
		return isolated && ramp ? SavedCurveOutcome.Applied : SavedCurveOutcome.Failed;
	}

	/// <summary>温度轴优先用该档存档里的轴，其次旧版 CSV，都没有返回 null。</summary>
	private static byte[]? ResolveAxis(byte[]? savedAxis, string legacyKey)
	{
		if (savedAxis is { Length: >= 2 })
		{
			return PadTempsTo16(savedAxis, FanCurveDefaults.CpuTemperatures);
		}
		return PadTempsTo16(ParseTemps(AppConfig.GetString(legacyKey)), null);
	}

	/// <summary>温度轴补满 16 段：短轴按最后一点补齐，取不到有效值时改用兜底轴。</summary>
	private static byte[]? PadTempsTo16(byte[]? temps, byte[]? fallback)
	{
		if (temps == null || temps.Length == 0)
		{
			return fallback;
		}
		byte[] result = new byte[16];
		for (int i = 0; i < result.Length; i++)
		{
			result[i] = i < temps.Length ? temps[i] : temps[temps.Length - 1];
		}
		return result;
	}

	/// <summary>占空比补满 16 段：短表按最后一点补齐，写表接口只收 16 段。</summary>
	private static int[] PadTo16(int[] duties)
	{
		int[] result = new int[16];
		for (int i = 0; i < result.Length; i++)
		{
			result[i] = i < duties.Length ? duties[i] : duties[duties.Length - 1];
		}
		return result;
	}

	/// <summary>解析保存的温度轴（逗号分隔，最多 16 点，值 0..120）；无效返回 null。</summary>
	private static byte[]? ParseTemps(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		string[] parts = text.Split(',');
		if (parts.Length < 2)
		{
			return null;
		}
		byte[] temps = new byte[Math.Min(16, parts.Length)];
		for (int i = 0; i < temps.Length; i++)
		{
			if (!byte.TryParse(parts[i].Trim(), out temps[i]) || temps[i] > 120)
			{
				return null;
			}
		}
		return temps;
	}
}
