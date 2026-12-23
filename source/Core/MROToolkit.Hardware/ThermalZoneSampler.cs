using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

/// <summary>
/// ACPI 热区温度（PDH 计数器 <c>\Thermal Zone Information(*)\Temperature</c>）。
///
/// <para>PDH 查询要经系统性能计数器宿主去评估 ACPI 热区，平时几十毫秒；遇到 ACPI/EC 忙或
/// 性能计数器宿主卡住时，一次调用可能几十秒不返回。这段等待原来发生在本地采样链里（还持有
/// lhmLock），会把整条采样链一起拖死。</para>
///
/// <para>现在查询放在后台线程，调用方最多等 <see cref="DefaultWaitMs"/>；超时就沿用上次的值。
/// 同一时刻只允许一次查询在途，上一次没返回时后续调用直接复用旧值，不排队、不阻塞。
/// 每次查询自行打开/关闭 PDH 句柄，实例上不缓存句柄，避免卡住的旧线程与后续查询互相干扰。</para>
/// </summary>
internal sealed class ThermalZoneSampler : IDisposable
{
    private const string CounterPath = @"\Thermal Zone Information(*)\Temperature";
    private const uint FormatDouble = 0x00000200;
    private const uint MoreData = 0x800007D2;
    private const uint ValidData = 0;
    private const uint NewData = 1;

    /// <summary>打开计数器失败（如本机没有该计数器）后的重试间隔（ms）。</summary>
    private const long OpenFailureRetryMs = 30000L;

    /// <summary>在途查询超过该时间未返回视为卡死，放弃该次令牌允许重新发起（ms）。</summary>
    private const long InflightTimeoutMs = 30000L;

    /// <summary>上次有效值超过该时间未更新按无值处理（ms）。</summary>
    private const long LatestMaxAgeMs = 60000L;

    private static readonly int CounterItemSize = Marshal.SizeOf<CounterItem>();

    /// <summary>调用方等待上限（ms）。</summary>
    internal const int DefaultWaitMs = 250;

    private int _inflight;
    private int _nextTicket;
    private long _inflightSince;
    private int _latest;
    private long _latestAt;
    private int _timeoutLogged;
    private long _retryAt;
    private int _generation;

    internal int Sample(int waitMs = DefaultWaitMs)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _retryAt))
        {
            return Latest();
        }
        // 上一次查询还没回来（慢/卡住）⇒ 本轮直接复用旧值，不排队。
        int inFlight = Volatile.Read(ref _inflight);
        if (inFlight != 0)
        {
            long since = Volatile.Read(ref _inflightSince);
            if (since == 0L || UnbiasedTime.NowMs() - since < InflightTimeoutMs)
            {
                return Latest();
            }
            // 超过阈值仍未返回：放弃旧的在途令牌，允许重新发起；旧线程返回后不会再清掉新令牌。
            if (Interlocked.CompareExchange(ref _inflight, 0, inFlight) == inFlight)
            {
                // 先把起始时间清零，避免并发调用者把“新令牌 + 旧起始时间”误判成已超时。
                Volatile.Write(ref _inflightSince, 0L);
                if (Interlocked.Exchange(ref _timeoutLogged, 1) == 0)
                {
                    Logger.WriteError("[cpu-temp] ACPI 热区（PDH）查询超过 "
                        + (InflightTimeoutMs / 1000) + " s 未返回 ⇒ 放弃该次查询并重新发起");
                }
            }
        }

        int ticket = Interlocked.Increment(ref _nextTicket);
        if (Interlocked.CompareExchange(ref _inflight, ticket, 0) != 0)
        {
            return Latest();
        }
        Volatile.Write(ref _inflightSince, UnbiasedTime.NowMs());
        int generation = Volatile.Read(ref _generation);
        Task task;
        try
        {
            task = Task.Run(() => SampleOnce(generation, ticket));
        }
        catch
        {
            Interlocked.CompareExchange(ref _inflight, 0, ticket);
            return Latest();
        }

        if (waitMs <= 0)
        {
            // 不等待：本轮先返回上次完成的结果，查询在后台完成后写入。
            return Latest();
        }

        bool finished;
        try
        {
            finished = task.Wait(waitMs);
        }
        catch
        {
            finished = true;
        }
        if (!finished && Interlocked.Exchange(ref _timeoutLogged, 1) == 0)
        {
            Logger.WriteError("[cpu-temp] ACPI 热区（PDH）查询超过 " + waitMs
                + " ms 未返回 ⇒ 本次沿用上次值，不再阻塞本地采样链");
        }
        return Latest();
    }

    private int Latest()
    {
        long at = Volatile.Read(ref _latestAt);
        if (at == 0L || Environment.TickCount64 - at > LatestMaxAgeMs)
        {
            return 0;
        }
        return Volatile.Read(ref _latest);
    }

    private void SampleOnce(int generation, int ticket)
    {
        try
        {
            int value = ReadThermalZone(out bool openFailed);
            if (openFailed)
            {
                // 已失效（Dispose/重开）的那一代查询不允许再写退避时间。
                if (generation == Volatile.Read(ref _generation))
                {
                    Volatile.Write(ref _retryAt, Environment.TickCount64 + OpenFailureRetryMs);
                }
            }
            else if (value > 0 && generation == Volatile.Read(ref _generation))
            {
                Volatile.Write(ref _latest, value);
                Volatile.Write(ref _latestAt, Environment.TickCount64);
                Interlocked.Exchange(ref _timeoutLogged, 0);
            }
        }
        catch
        {
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _inflight, 0, ticket) == ticket)
            {
                Volatile.Write(ref _inflightSince, 0L);
            }
        }
    }

    private static int ReadThermalZone(out bool openFailed)
    {
        openFailed = false;
        if (PdhOpenQueryW(null, UIntPtr.Zero, out IntPtr query) != 0)
        {
            openFailed = true;
            return 0;
        }
        try
        {
            if (PdhAddEnglishCounterW(query, CounterPath, UIntPtr.Zero, out IntPtr counter) != 0)
            {
                openFailed = true;
                return 0;
            }
            if (PdhCollectQueryData(query) != 0)
            {
                return 0;
            }

            uint size = 0;
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData || size == 0)
            {
                return 0;
            }
            IntPtr buffer = Marshal.AllocHGlobal((IntPtr)checked((int)size));
            try
            {
                uint count = 0;
                if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out count, buffer) != 0
                    || count > size / CounterItemSize)
                {
                    return 0;
                }
                int highest = 0;
                for (int i = 0; i < count; i++)
                {
                    CounterItem item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i * CounterItemSize));
                    if (item.Value.Status is not (ValidData or NewData))
                    {
                        continue;
                    }
                    double celsius = Math.Round(item.Value.Kelvin - 273.15);
                    if (celsius > highest && celsius < 120)
                    {
                        highest = (int)celsius;
                    }
                }
                return highest;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            PdhCloseQuery(query);
        }
    }

    public void Dispose()
    {
        // 查询在后台线程里自带句柄：这里只把结果失效，并让在途查询的写回作废。
        Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _inflight, 0);
        Volatile.Write(ref _inflightSince, 0L);
        Volatile.Write(ref _latest, 0);
        Volatile.Write(ref _latestAt, 0L);
        Volatile.Write(ref _retryAt, 0L);
        Interlocked.Exchange(ref _timeoutLogged, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Kelvin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? dataSource, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(IntPtr query);
}
