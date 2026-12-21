using System;
using System.Collections.Generic;
using System.Text;

namespace MROToolkit.Hardware;

/// <summary>
/// EC 写入拦截：在本机验证读取与流程时，把命中地址的写入拦在真正下发之前。
/// <para>由环境变量 <c>MRT_EC_WRITE_GUARD</c> 启用，取值为 <c>all</c> 或地址/区间列表，例如
/// <c>0x7C7</c>、<c>0x7A0-0x7AF,0x7C7</c>。没设置时完全不介入，行为和平时一致。</para>
/// </summary>
internal static class EcWriteGuard
{
	private const string EnvironmentVariable = "MRT_EC_WRITE_GUARD";

	private static readonly object Gate = new();
	private static readonly bool Enabled;
	private static readonly bool BlockAll;
	private static readonly string Spec;
	private static readonly List<(int Low, int High)> Ranges = new();

	private static int _blockedCount;
	private static string _lastBlocked = string.Empty;

	static EcWriteGuard()
	{
		string spec = string.Empty;
		bool enabled = false;
		bool blockAll = false;
		List<(int Low, int High)> ranges = new();
		try
		{
			spec = (Environment.GetEnvironmentVariable(EnvironmentVariable) ?? string.Empty).Trim();
			if (spec.Length > 0 && TryParseSpec(spec, out blockAll, out ranges))
			{
				enabled = true;
			}
			else
			{
				blockAll = false;
				ranges = new List<(int, int)>();
			}
		}
		catch
		{
			enabled = false;
			blockAll = false;
			ranges.Clear();
		}
		Spec = spec;
		Enabled = enabled;
		BlockAll = blockAll;
		Ranges = ranges;
	}

	internal static bool Active => Enabled;

	internal static bool Blocks(int address) => Enabled && Matches(BlockAll, Ranges, address);

	/// <summary>解析 <c>MRT_EC_WRITE_GUARD</c> 的取值。空串或无法识别时返回 false（不启用）。</summary>
	internal static bool TryParseSpec(string? spec, out bool blockAll, out List<(int Low, int High)> ranges)
	{
		blockAll = false;
		ranges = new List<(int, int)>();
		string value = (spec ?? string.Empty).Trim();
		if (value.Length == 0)
		{
			return false;
		}
		if (string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
		{
			blockAll = true;
			return true;
		}
		foreach (string part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
		{
			string[] bounds = part.Split('-');
			if (!TryParseAddress(bounds[0], out int low))
			{
				ranges.Clear();
				return false;
			}
			int high = low;
			if (bounds.Length > 1 && !TryParseAddress(bounds[1], out high))
			{
				ranges.Clear();
				return false;
			}
			if (high < low)
			{
				ranges.Clear();
				return false;
			}
			ranges.Add((low, high));
		}
		return ranges.Count > 0;
	}

	internal static bool Matches(bool blockAll, List<(int Low, int High)> ranges, int address)
	{
		if (blockAll)
		{
			return true;
		}
		foreach ((int low, int high) in ranges)
		{
			if (address >= low && address <= high)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>记一次被拦下的写入，只记日志，不接触硬件。</summary>
	internal static void Report(int address, int value)
	{
		string detail = "0x" + address.ToString("X3") + " ← 0x" + value.ToString("X2");
		lock (Gate)
		{
			_blockedCount++;
			_lastBlocked = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + detail;
		}
		// 同一地址重复拦截只记一次，避免周期写入把日志刷满。
		Logger.WriteErrorIfChanged("ec-guard-" + address, "[ec-guard] 已拦截 EC 写入 " + detail);
	}

	internal static string BuildSection()
	{
		if (!Enabled)
		{
			// 取值写了但解析不了时也要报出来，否则拼错会被当成「没启用」而静默放过。
			return Spec.Length == 0
				? string.Empty
				: Environment.NewLine + "[EC 写入拦截]" + Environment.NewLine
					+ "  状态: 未启用（取值无法识别：" + Spec + "）" + Environment.NewLine;
		}
		StringBuilder builder = new StringBuilder();
		builder.AppendLine();
		builder.AppendLine("[EC 写入拦截]");
		builder.AppendLine("  状态: 已启用（" + Spec + "）");
		int count;
		string last;
		lock (Gate)
		{
			count = _blockedCount;
			last = _lastBlocked;
		}
		builder.AppendLine("  已拦截: " + count + " 次" + (count == 0 ? "（本次运行没有写入命中拦截范围）" : string.Empty));
		if (last.Length > 0)
		{
			builder.AppendLine("  最近: " + last);
		}
		builder.AppendLine("  说明: 拦截只影响写入，读取照常；取消环境变量后重新启动即恢复正常下发。");
		return builder.ToString();
	}

	private static bool TryParseAddress(string text, out int address)
	{
		address = 0;
		string value = text.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			return int.TryParse(value.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out address);
		}
		return int.TryParse(value, out address);
	}
}
