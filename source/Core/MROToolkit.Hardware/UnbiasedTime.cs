using System;
using System.Runtime.InteropServices;

namespace MROToolkit.Hardware;

/// <summary>不包含系统睡眠/休眠时长的单调毫秒时钟，用于超时和界面卡顿判定。</summary>
internal static class UnbiasedTime
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    internal static long NowMs()
    {
        if (QueryUnbiasedInterruptTime(out ulong value))
        {
            return (long)(value / 10_000UL);
        }
        return Environment.TickCount64;
    }
}
