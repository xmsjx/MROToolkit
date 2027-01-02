using Xunit;
using MROToolkit.Hardware;

namespace MROToolkit.Tests;

public class GpuSmartSourceTests
{
    [Fact]
    public void SleepsImmediatelySwitchesToIntegratedEvenAtZeroElapsed()
    {
        var p = new GpuSourceSwitchPolicy();
        Assert.False(p.Decide(false, null, 5, 0));
        Assert.True(p.Decide(true, 80, 5, 0) == false);
        Assert.False(p.Decide(false, null, 5, 1000));
    }

    [Fact]
    public void EntersDiscreteOnlyAfterSustainedHighLoadAndNotLowerThanIgpu()
    {
        var p = new GpuSourceSwitchPolicy(enterLoad: 10, holdLoad: 5, hysteresisPercent: 3, enterHoldMs: 2500, exitHoldMs: 5000);
        Assert.False(p.Decide(true, 80, 90, 0)); // lower than iGPU: do not enter
        Assert.False(p.Decide(true, 80, 5, 0)); // start candidate at t=0
        Assert.False(p.Decide(true, 80, 5, 2000)); // dwell not reached
        Assert.False(p.Decide(true, 5, 5, 1000)); // gap resets candidate
        Assert.True(p.Decide(true, 80, 5, 1000) == false);
        Assert.True(p.Decide(true, 80, 5, 3500));
    }

    [Fact]
    public void BriefDipDoesNotBounceBackToIntegrated()
    {
        var p = new GpuSourceSwitchPolicy();
        p.Decide(true, 85, 5, 0);
        Assert.True(p.Decide(true, 85, 5, 3000)); // now on dGPU
        Assert.True(p.Decide(true, 4, 20, 3500)); // brief dip starts exit timer
        Assert.True(p.Decide(true, 4, 20, 8000)); // not yet 5s (elapsed 4500)
        Assert.True(p.Decide(true, 80, 5, 8200)); // load recovers -> candidate cancelled
        Assert.True(p.Decide(true, 80, 5, 12000));
    }

    [Fact]
    public void SustainedLowLoadReturnsToIntegratedAfterHoldWindow()
    {
        var p = new GpuSourceSwitchPolicy();
        p.Decide(true, 85, 5, 0);
        p.Decide(true, 85, 5, 3000);
        Assert.True(p.Decide(true, 3, 10, 3000));
        Assert.True(p.Decide(true, 3, 10, 7900));
        Assert.False(p.Decide(true, 3, 10, 8000));
    }

    [Fact]
    public void IgpuHigherLoadTriggersExitEvenIfAboveHoldLoad()
    {
        var p = new GpuSourceSwitchPolicy();
        p.Decide(true, 60, 5, 0);
        p.Decide(true, 60, 5, 3000);
        // dGPU 30%, iGPU 40% (> 30+3): exit candidate starts
        Assert.True(p.Decide(true, 30, 40, 4000));
        Assert.False(p.Decide(true, 30, 40, 9000));
    }

    [Fact]
    public void EmaIgnoresInvalidInputsAndConvergesOverTau()
    {
        var ema = new GpuSourceEma(tauSeconds: 2.0);
        Assert.False(ema.HasValue);
        ema.Update(20.0, 0);
        Assert.True(ema.HasValue);
        ema.Update(null, 1000);      // null ignored
        ema.Update(-5.0, 1500);      // negative ignored
        ema.Update(double.NaN, 2000); // NaN ignored
        double unchanged = ema.Update(null, 2500);
        Assert.Equal(20.0, unchanged, 3);
        ema.Update(0.0, 3500);       // valid zero moves average down slowly
        double moved = ema.Update(null, 4500);
        Assert.InRange(moved, 0.1, 19.0);
    }

    [Fact]
    public void EmaTimeConstantMatchesIndependentStepResponse()
    {
        var ema = new GpuSourceEma(tauSeconds: 1.0);
        ema.Update(0.0, 1000);
        double afterOneTau = ema.Update(100.0, 2000);
        // one tau should approach ~63.2% regardless of sample cadence
        var coarse = new GpuSourceEma(tauSeconds: 1.0);
        coarse.Update(0.0, 0);
        double coarseVal = coarse.Update(100.0, 1000);
        Assert.Equal(coarseVal, afterOneTau, 3);
        Assert.InRange(coarseVal, 60.0, 67.0);
    }

    [Fact]
    public void Pp1RailNameMatchesOnlyPp1Instances()
    {
        Assert.True(SmartGpuArbiter.IsPp1RailName("RAPL_Package0_PP1"));
        Assert.True(SmartGpuArbiter.IsPp1RailName("rapl_package1_pp1"));
        Assert.False(SmartGpuArbiter.IsPp1RailName("_Total"));
        Assert.False(SmartGpuArbiter.IsPp1RailName("RAPL_Package0_PKG"));
        Assert.False(SmartGpuArbiter.IsPp1RailName("RAPL_Package0_PP0"));
        Assert.False(SmartGpuArbiter.IsPp1RailName(""));
    }

    [Fact]
    public void SumValidPowerMilliwattsFiltersInvalidAndAllowsIdleZero()
    {
        double mW = SmartGpuArbiter.SumValidPowerMilliwatts(new float[] { 450f, 0f, float.NaN, -10f, float.PositiveInfinity });
        Assert.Equal(450.0, mW, 3);
        Assert.Equal(0.0, SmartGpuArbiter.SumValidPowerMilliwatts(new float[] { 0f }), 3);
    }

    [Fact]
    public void ValidatedMhzKeepsNormalClocksAndRejectsGarbage()
    {
        Assert.Equal(0, CpuFrequencySampler.ValidatedMhz(0));
        Assert.Equal(0, CpuFrequencySampler.ValidatedMhz(-5));
        Assert.Equal(0, CpuFrequencySampler.ValidatedMhz(50));
        Assert.Equal(0, CpuFrequencySampler.ValidatedMhz(99000));
        Assert.Equal(3200, CpuFrequencySampler.ValidatedMhz(3200));
    }

    [Fact]
    public void ValidatedMhzAllowsBoostAboveNominalCpuidCeiling()
    {
        // 短时单核睿频可高于 CPUID 标称上限（旧上限 *1.1 会误杀）；放宽后常见 4.5~6GHz 睿频值不应被清零。
        Assert.Equal(5100, CpuFrequencySampler.ValidatedMhz(5100));
    }
}
