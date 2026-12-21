using System;
using System.Collections.Generic;
using System.Text;
using MROToolkit.Hardware;

namespace MROToolkit.Diagnostics;

/// <summary>
/// 性能键接管记录：每次按键记下按键前档位、本程序目标档、固件随按键自切的档位与 AP 位状态。
/// <para>「目标」与「固件自切」不同，就说明固件也动了这一档，排查时不用再去翻 Info 级日志。</para>
/// </summary>
internal static class DiagnosticPerfKeyTrace
{
	private const int Capacity = 24;

	private static readonly Queue<string> Events = new();

	private static readonly object Gate = new();

	internal static void Record(string line)
	{
		try
		{
			lock (Gate)
			{
				Events.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line);
				while (Events.Count > Capacity)
				{
					Events.Dequeue();
				}
			}
		}
		catch
		{
		}
	}

	internal static string Build()
	{
		// 只有走同方 EC 通道的机型才有这一位可读，其它机型不追加、也不碰 0x1857。
		bool applicable;
		bool intelNuc = false;
		try
		{
			MachineIdentity identity = BackendRouter.CurrentIdentity;
			intelNuc = identity.IsIntelNuc;
			applicable = TongfangControlModeService.IsEcMode
				&& (identity.TongfangFamily || identity.IsIntelNuc);
		}
		catch
		{
			applicable = false;
		}
		if (!applicable)
		{
			return string.Empty;
		}

		StringBuilder builder = new StringBuilder();
		builder.AppendLine();
		builder.AppendLine("[性能键接管]");
		bool readOk;
		bool apActive;
		try
		{
			TongfangEcControl.TryGetApNotifyState(out readOk, out apActive);
		}
		catch
		{
			readOk = false;
			apActive = false;
		}
		builder.AppendLine("  AP 位=" + (readOk ? (apActive ? "在位（按键归本程序）" : "不在位（跟随固件）") : "读取失败"));
		// 0x7C7 只读记录：NUC 上 bit6 是极致狂暴的标志线索，其它同方机型只记原始值。
		string oemText = "读取失败";
		if (AcpiDriverEc.TryReadByte(0x7C7, out byte oemByte7))
		{
			oemText = "0x" + oemByte7.ToString("X2");
			if (intelNuc)
			{
				oemText += "（bit6=" + ((oemByte7 & 0x40) != 0 ? "1" : "0") + "）";
			}
		}
		builder.AppendLine("  0x7C7=" + oemText);
		lock (Gate)
		{
			if (Events.Count == 0)
			{
				builder.AppendLine("  本次运行没有性能键记录。");
			}
			foreach (string item in Events)
			{
				builder.AppendLine("  " + item);
			}
		}
		builder.AppendLine("  说明：目标=按本机档位顺序算出的下一档；固件自切=按键后回读到的档位，与目标不同即说明固件也改了档。");
		return builder.ToString();
	}
}
