using System;
using System.Buffers.Binary;
using System.IO;

namespace MROToolkit.Display;

/// <summary>
/// 从 ICC 配置文件里取 vcgt（显卡 gamma 表）并归一成 256 点 16 位 ramp，可直接推给显示器的硬件 LUT。
/// 没有 vcgt 段或格式不认识时返回空，调用方按「不做 gamma 校正」处理。
/// </summary>
internal static class IccGammaRamp
{
	private const int RampSize = 256;
	private const int HeaderSize = 128;

	/// <summary>线性 ramp，用于取消校色时把 LUT 还原。</summary>
	internal static ushort[] Linear()
	{
		ushort[] ramp = new ushort[RampSize * 3];
		for (int i = 0; i < RampSize; i++)
		{
			ushort value = (ushort)(i * 65535 / (RampSize - 1));
			ramp[i] = value;
			ramp[RampSize + i] = value;
			ramp[RampSize * 2 + i] = value;
		}
		return ramp;
	}

	internal static ushort[]? TryRead(string path)
	{
		try
		{
			byte[] data = File.ReadAllBytes(path);
			int offset = FindTagOffset(data, "vcgt");
			return offset < 0 ? null : ParseElement(data, offset);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("ICC vcgt 解析失败：" + ex.Message);
			return null;
		}
	}

	private static int FindTagOffset(byte[] data, string signature)
	{
		if (data.Length < HeaderSize + 4) return -1;
		uint count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(HeaderSize, 4));
		if (count == 0 || count > 4096 || HeaderSize + 4 + (int)count * 12 > data.Length) return -1;
		byte[] wanted = System.Text.Encoding.ASCII.GetBytes(signature);
		for (int i = 0; i < count; i++)
		{
			int entry = HeaderSize + 4 + i * 12;
			if (data[entry] != wanted[0] || data[entry + 1] != wanted[1]
				|| data[entry + 2] != wanted[2] || data[entry + 3] != wanted[3])
			{
				continue;
			}
			uint offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entry + 4, 4));
			return offset < data.Length ? (int)offset : -1;
		}
		return -1;
	}

	private static ushort[]? ParseElement(byte[] data, int offset)
	{
		if (offset + 8 > data.Length) return null;
		uint type = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
		if (type == 0)
		{
			return ParseTable(data, offset + 8);
		}
		if (type == 1)
		{
			return ParseFormula(data, offset + 8);
		}
		return null;
	}

	/// <summary>表类型：每通道 count 个采样点，每点 entrySize 字节，按大端存放。</summary>
	private static ushort[]? ParseTable(byte[] data, int header)
	{
		if (header + 6 > data.Length) return null;
		int channels = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(header, 2));
		int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(header + 2, 2));
		int entrySize = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(header + 4, 2));
		if (channels != 3 || count < 2 || entrySize is not (1 or 2)) return null;
		int dataStart = header + 6;
		if (dataStart + channels * count * entrySize > data.Length) return null;

		ushort[] ramp = new ushort[RampSize * 3];
		for (int channel = 0; channel < 3; channel++)
		{
			int baseIndex = dataStart + channel * count * entrySize;
			for (int i = 0; i < RampSize; i++)
			{
				double position = (double)i * (count - 1) / (RampSize - 1);
				int low = (int)Math.Floor(position);
				int high = Math.Min(low + 1, count - 1);
				double fraction = position - low;
				ushort lowValue = ReadSample(data, baseIndex + low * entrySize, entrySize);
				ushort highValue = ReadSample(data, baseIndex + high * entrySize, entrySize);
				ramp[channel * RampSize + i] = (ushort)Math.Round(lowValue + (highValue - lowValue) * fraction);
			}
		}
		return ramp;
	}

	private static ushort ReadSample(byte[] data, int offset, int entrySize) =>
		entrySize == 2
			? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2))
			: (ushort)(data[offset] * 257);

	/// <summary>公式类型：三个 gamma 值（8.8 定点），按 1/gamma 生成曲线。</summary>
	private static ushort[]? ParseFormula(byte[] data, int header)
	{
		if (header + 6 > data.Length) return null;
		ushort[] ramp = new ushort[RampSize * 3];
		for (int channel = 0; channel < 3; channel++)
		{
			double gamma = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(header + channel * 2, 2)) / 256.0;
			if (gamma < 0.1) return null;
			for (int i = 0; i < RampSize; i++)
			{
				double value = Math.Pow((double)i / (RampSize - 1), 1.0 / gamma) * 65535.0;
				ramp[channel * RampSize + i] = (ushort)Math.Clamp((int)Math.Round(value), 0, 65535);
			}
		}
		return ramp;
	}
}
