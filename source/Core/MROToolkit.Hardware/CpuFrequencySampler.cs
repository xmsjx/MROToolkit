using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

internal enum CpuFrequencySource
{
	None,
	IntelAperfMperf,
	PdhPerCore,
	PdhActualFrequency
}

/// <summary>
/// 全核 CPU 频率采样。优先读取 Windows 整体频率，缺失时按平台回退硬件计数或 PDH 换算。
/// </summary>
internal sealed class CpuFrequencySampler : IDisposable
{
	private const string CategoryName = "Processor Information";
	private const string CounterName = "% Processor Performance";
	private const long AperfFreshMs = 8000;
	private const long PdhFreshMs = 8000;
	private const double FallbackMaximumFrequencyMultiplier = 2.0;

	private sealed record PdhCoreCounter(
		PerformanceCounter Counter,
		int BaseMhz,
		int MaximumMhz,
		string Instance)
	{
		internal long LastSampleTick { get; set; } = Environment.TickCount64;
	}

	private readonly object _sync = new();
	private readonly IntelAperfFrequencyReader _aperfReader = new();
	private readonly int _packageBaseMhz;
	private readonly int _packageMaximumMhz;
	private List<PdhCoreCounter>? _pdhCounters;
	private PdhCoreCounter? _pdhActualCounter;
	private int _initializingPdh;
	private long _nextPdhInitializationTick;
	private int _measuringAperf;
	private long _nextAperfMeasurementTick;
	private double _aperfMhz;
	private long _aperfSampledAtTick;
	private CpuFrequencySource _source;
	private bool _disposed;

	internal CpuFrequencySampler()
	{
		(int baseMhz, int maximumMhz) = ReadIntelFrequencyInfo();
		if (baseMhz <= 0)
		{
			baseMhz = ReadRegistryBaseMhz();
		}
		_packageBaseMhz = baseMhz;
		_packageMaximumMhz = maximumMhz > 0
			? maximumMhz
			: (baseMhz > 0 ? (int)Math.Round(baseMhz * FallbackMaximumFrequencyMultiplier) : 0);
	}

	internal CpuFrequencySource Source
	{
		get
		{
			lock (_sync)
			{
				return _source;
			}
		}
	}

	internal string SourceLabel => Source switch
	{
		CpuFrequencySource.IntelAperfMperf => "Intel APERF/MPERF",
		CpuFrequencySource.PdhPerCore => "分核心性能计数器",
		CpuFrequencySource.PdhActualFrequency => "Windows Actual Frequency",
		_ => "CPU 频率"
	};

	/// <summary>返回全核平均有效频率；null 表示等待采样，0 表示本轮值不可信。</summary>
	public int? Sample()
	{
		lock (_sync)
		{
			if (_disposed)
			{
				return null;
			}
		}

		StartPdhInitialization();
		int? actualMhz = SamplePdhActualFrequency();
		if (actualMhz.HasValue)
		{
			SetSource(CpuFrequencySource.PdhActualFrequency);
			return actualMhz;
		}

		if (CpuVendor.IsIntel)
		{
			ScheduleAperfMeasurement();
			if (TryGetFreshAperf(out int aperfMhz))
			{
				SetSource(CpuFrequencySource.IntelAperfMperf);
				return aperfMhz;
			}
		}

		int? pdhMhz = SamplePdhPerCore();
		if (pdhMhz.HasValue)
		{
			SetSource(CpuFrequencySource.PdhPerCore);
		}
		else
		{
			SetSource(CpuFrequencySource.None);
		}
		return pdhMhz;
	}

	private bool TryGetFreshAperf(out int mhz)
	{
		lock (_sync)
		{
			long age = Environment.TickCount64 - _aperfSampledAtTick;
			if (!_disposed && _aperfMhz > 0 && age >= 0 && age <= AperfFreshMs)
			{
				mhz = (int)Math.Round(_aperfMhz);
				return true;
			}
		}
		mhz = 0;
		return false;
	}

	private void ScheduleAperfMeasurement()
	{
		if (!CpuVendor.IsIntel)
		{
			return;
		}
		long now = Environment.TickCount64;
		lock (_sync)
		{
			if (_disposed
				|| now < _nextAperfMeasurementTick
				|| Interlocked.CompareExchange(ref _measuringAperf, 1, 0) != 0)
			{
				return;
			}
			_nextAperfMeasurementTick = now + 1500;
		}
		Task.Run(() =>
		{
			bool ok = false;
			long startedAt = Environment.TickCount64;
			try
			{
				ok = _aperfReader.TrySample(_packageBaseMhz, out int mhz, out _);
				lock (_sync)
				{
					if (ok && !_disposed && mhz > 0)
					{
						_aperfMhz = mhz;
						_aperfSampledAtTick = startedAt;
					}
					_nextAperfMeasurementTick = Environment.TickCount64 + (ok ? 1000 : 5000);
				}
			}
			finally
			{
				Interlocked.Exchange(ref _measuringAperf, 0);
			}
		}).ContinueWith(
			_ =>
			{
				lock (_sync)
				{
					_nextAperfMeasurementTick = Environment.TickCount64 + 5000;
				}
			},
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnFaulted,
			TaskScheduler.Default);
	}

	private void StartPdhInitialization()
	{
		long now = Environment.TickCount64;
		lock (_sync)
		{
			if (_disposed
				|| _pdhCounters != null
				|| now < _nextPdhInitializationTick
				|| Interlocked.CompareExchange(ref _initializingPdh, 1, 0) != 0)
			{
				return;
			}
		}
		Task.Run(InitializePdhCounters);
	}

	private void InitializePdhCounters()
	{
		List<PdhCoreCounter>? created = null;
		PdhCoreCounter? actual = null;
		try
		{
			actual = TryCreatePdhCounter("Actual Frequency", "_Total", 0, 0);
			PerformanceCounterCategory category = new(CategoryName);
			string[] names = category.GetInstanceNames();
			Array.Sort(names, StringComparer.OrdinalIgnoreCase);
			created = new List<PdhCoreCounter>();
			foreach (string instance in names)
			{
				if (string.Equals(instance, "_Total", StringComparison.OrdinalIgnoreCase)
					|| !TryParseProcessorInstance(instance, out ProcessorTarget target))
				{
					continue;
				}
				int baseMhz = _packageBaseMhz;
				int maximumMhz = _packageMaximumMhz;
				if (CpuVendor.IsIntel)
				{
					ProcessorAffinity.RunOn(target, () =>
					{
						(int coreBase, int coreMaximum) = ReadIntelFrequencyInfo();
						if (coreBase > 0)
						{
							baseMhz = coreBase;
						}
						if (coreMaximum > 0)
						{
							maximumMhz = coreMaximum;
						}
						return true;
					});
				}
				if (baseMhz <= 0)
				{
					continue;
				}
				PdhCoreCounter? counter = TryCreatePdhCounter(CounterName, instance, baseMhz, maximumMhz);
				if (counter != null) created.Add(counter);
			}
			lock (_sync)
			{
				if (_disposed)
				{
					DisposePdhCounters(created);
					created = null;
				}
				else if (created.Count > 0 || actual != null)
				{
					_pdhCounters = created;
					_pdhActualCounter = actual;
					actual = null;
					created = null;
				}
				else
				{
					_nextPdhInitializationTick = Environment.TickCount64 + 30000;
				}
			}
		}
		catch
		{
			DisposePdhCounters(created);
			lock (_sync)
			{
				_nextPdhInitializationTick = Environment.TickCount64 + 30000;
			}
		}
		finally
		{
			actual?.Counter.Dispose();
			Interlocked.Exchange(ref _initializingPdh, 0);
		}
	}

	private static PdhCoreCounter? TryCreatePdhCounter(string name, string instance, int baseMhz, int maximumMhz)
	{
		PerformanceCounter? counter = null;
		try
		{
			counter = new PerformanceCounter(CategoryName, name, instance, readOnly: true);
			counter.NextValue();
			return new PdhCoreCounter(counter, baseMhz, maximumMhz, instance);
		}
		catch
		{
			counter?.Dispose();
			return null;
		}
	}

	private int? SamplePdhActualFrequency()
	{
		PdhCoreCounter? counter;
		lock (_sync)
		{
			counter = _disposed ? null : _pdhActualCounter;
		}
		if (counter == null) return null;
		try
		{
			float? value = ReadPdhValue(counter);
			return value.HasValue ? ValidateActualMhz(value.Value) : null;
		}
		catch
		{
			return null;
		}
	}

	private static float? ReadPdhValue(PdhCoreCounter item)
	{
		long sampledAt = Environment.TickCount64;
		long previousTick = item.LastSampleTick;
		item.LastSampleTick = 0;
		float value = item.Counter.NextValue();
		item.LastSampleTick = sampledAt;
		// 长时间停读后的首份差分只用于重建基线。
		return IsFreshInterval(previousTick, sampledAt, PdhFreshMs) ? value : null;
	}

	internal static int? ValidateActualMhz(double mhz) =>
		double.IsFinite(mhz) && mhz >= 1 && mhz <= 12000 ? (int)Math.Round(mhz) : null;

	private int? SamplePdhPerCore()
	{
		List<PdhCoreCounter>? counters;
		lock (_sync)
		{
			counters = _disposed ? null : _pdhCounters;
		}
		if (counters == null || counters.Count == 0)
		{
			return null;
		}

		long total = 0;
		int valid = 0;
		foreach (PdhCoreCounter item in counters)
		{
			try
			{
				float percent = ReadPdhValue(item) ?? float.NaN;
				if (!float.IsFinite(percent) || percent <= 0f)
				{
					continue;
				}
				double mhz = percent * item.BaseMhz / 100.0;
				if (!IsWithinPlausibleRange(mhz, item.BaseMhz, item.MaximumMhz))
				{
					continue;
				}
				total += (long)Math.Round(mhz);
				valid++;
			}
			catch
			{
			}
		}
		if (valid == 0)
		{
			return null;
		}
		return (int)Math.Round((double)total / valid);
	}

	private static bool TryParseProcessorInstance(string instance, out ProcessorTarget target)
	{
		target = default;
		string[] parts = instance.Split(',', StringSplitOptions.TrimEntries);
		if (parts.Length == 1 && ushort.TryParse(parts[0], out ushort single))
		{
			if (single >= Environment.ProcessorCount)
			{
				return false;
			}
			target = new ProcessorTarget(0, (byte)single);
			return true;
		}
		if (parts.Length != 2
			|| !ushort.TryParse(parts[0], out ushort group)
			|| !byte.TryParse(parts[1], out byte number)
			|| number >= 64)
		{
			return false;
		}
		target = new ProcessorTarget(group, number);
		return true;
	}

	private void SetSource(CpuFrequencySource source)
	{
		lock (_sync)
		{
			_source = source;
		}
	}

	internal static bool IsFreshInterval(long previousTick, long now, long maximumAgeMs) =>
		previousTick > 0 && now > previousTick && now - previousTick <= maximumAgeMs;

	internal static bool IsWithinPlausibleRange(double mhz, int baseMhz, int reportedMaxMhz)
	{
		if (!double.IsFinite(mhz) || mhz <= 0 || baseMhz <= 0)
		{
			return false;
		}
		double maximum = reportedMaxMhz > 0
			? reportedMaxMhz * 1.1
			: baseMhz * FallbackMaximumFrequencyMultiplier;
		return mhz <= maximum;
	}

	private static readonly int MaximumValidatedMhz = ReadValidatedMaximumMhz();

	internal static int ValidatedMhz(int value)
	{
		if (value <= 0)
		{
			return 0;
		}
		// 13900HX 等处理器短时单核睿频可略超 CPUID 标称最大值；上限至少放到 6.5GHz，
		// 避免真实睿频读数被判越界清零后在控制台/悬浮窗闪「—」。
		int maxAllowed = MaximumValidatedMhz > 0 ? Math.Max((int)Math.Round(MaximumValidatedMhz * 1.25), 6500) : 6500;
		return value < 100 || value > maxAllowed ? 0 : value;
	}

	private static int ReadValidatedMaximumMhz()
	{
		(int baseMhz, int maximumMhz) = ReadIntelFrequencyInfo();
		if (baseMhz <= 0)
		{
			baseMhz = ReadRegistryBaseMhz();
		}
		if (maximumMhz > 0)
		{
			return maximumMhz;
		}
		return baseMhz > 0 ? (int)Math.Round(baseMhz * FallbackMaximumFrequencyMultiplier) : 0;
	}

	private static (int BaseMhz, int MaxMhz) ReadIntelFrequencyInfo()
	{
		if (!CpuVendor.IsIntel || !X86Base.IsSupported || X86Base.CpuId(0, 0).Eax < 0x16)
		{
			return (0, 0);
		}
		var frequency = X86Base.CpuId(0x16, 0);
		int baseMhz = frequency.Eax & 0xFFFF;
		int maxMhz = frequency.Ebx & 0xFFFF;
		return baseMhz > 0 && maxMhz >= baseMhz ? (baseMhz, maxMhz) : (baseMhz, 0);
	}

	private static int ReadRegistryBaseMhz()
	{
		try
		{
			using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
				@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
			object? value = key?.GetValue("~MHz");
			if (value != null)
			{
				int mhz = Convert.ToInt32(value);
				if (mhz > 0)
				{
					return mhz;
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("cpu-freq", "Registry ~MHz read failed: " + ex.Message, 60000);
		}
		return 0;
	}

	private static void DisposePdhCounters(IEnumerable<PdhCoreCounter>? counters)
	{
		if (counters == null)
		{
			return;
		}
		foreach (PdhCoreCounter item in counters)
		{
			try
			{
				item.Counter.Dispose();
			}
			catch
			{
			}
		}
	}

	public void Dispose()
	{
		List<PdhCoreCounter>? counters;
		PdhCoreCounter? actual;
		lock (_sync)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			counters = _pdhCounters;
			_pdhCounters = null;
			actual = _pdhActualCounter;
			_pdhActualCounter = null;
		}
		_aperfReader.Dispose();
		DisposePdhCounters(counters);
		actual?.Counter.Dispose();
	}
}
