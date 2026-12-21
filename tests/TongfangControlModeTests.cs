#nullable enable

using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;
using Xunit;

namespace MROToolkit.Tests;

public class TongfangControlModeTests
{
    [Fact]
    public void IntelNucAndUmiAreTongfangFamilyWithoutGcuMode()
    {
        ModelRegistryData registry = ModelRegistryData.Load();
        foreach (var (board, model, manifestId) in new[]
        {
            ("LAPKC71F", "NUC X15", "umi-nuc"),
            ("GM5TG0Y", "Umi Pro 3 Series GM5TG0Y", "umi-intel"),
            ("Other", "UMI 30", "umi-intel")
        })
        {
            MachineIdentity identity = MachineIdentity.ForTest(board: board, model: model,
                generation: "Gen30", processorVendor: CpuVendorKind.Intel);
            Assert.True(identity.TongfangFamily);
            Assert.True(identity.IsIntelNuc);

            TongfangControlModePolicy policy = TongfangControlModeService.PolicyFor(identity);
            Assert.True(policy.InScope);
            Assert.False(policy.SupportsGcu);
            Assert.True(policy.FixedEc);
            Assert.False(policy.AllowsSwitch);
            Assert.False(FeatureVisibility.AllowsControlModeSelection(identity));

            MachineManifest? manifest = registry.MatchManifest(identity, out _);
            Assert.Equal(manifestId, manifest?.Id);
            Assert.True(manifest!.IsNone("controlMode"));
            Assert.Equal(ChannelDecisionKind.Absent, manifest.Decide("controlMode", "ec", "gcu").Kind);

            Assert.Equal(MechrevoBackendKind.NucUmiLocal, BackendRouter.Decide(identity).Backend);
        }
    }

    [Fact]
    public void NucX15KeepsDedicatedLightbarWhileOtherUmiUsesGenericDeclaration()
    {
        ModelRegistryData registry = ModelRegistryData.Load();
        MachineIdentity nucX15 = MachineIdentity.ForTest(board: "LAPKC71F", model: "NUC X15",
            processorVendor: CpuVendorKind.Intel);
        MachineManifest? x15 = registry.MatchManifest(nucX15, out _);
        Assert.Equal("umi-nuc", x15?.Id);
        Assert.True(x15!.TryGetChannel("lightbar", out ChannelBinding bar) && bar.Channel == "umi-hdram");
        Assert.True(x15.IsNone("logoLight"));

        MachineIdentity umi = MachineIdentity.ForTest(board: "GM5TG0Y", model: "Umi Pro 3 Series GM5TG0Y",
            processorVendor: CpuVendorKind.Intel);
        MachineManifest? umiManifest = registry.MatchManifest(umi, out _);
        Assert.Equal("umi-intel", umiManifest?.Id);
        Assert.False(umiManifest!.TryGetChannel("lightbar", out _));
        Assert.False(umiManifest.IsNone("logoLight"));
        Assert.True(umiManifest.TryGetChannel("logoLight", out ChannelBinding logo) && logo.Channel == "ec");
        Assert.True(umiManifest.TryGetChannel("performanceMode", out ChannelBinding perf) && perf.Channel == "wmi-umi");
        Assert.True(umiManifest.IsNone("controlMode"));
    }

    [Fact]
    public void AmdUmiStaysOnGenericTongfangPathAndSkipsIntelManifest()
    {
        ModelRegistryData registry = ModelRegistryData.Load();
        MachineIdentity amdUmi = MachineIdentity.ForTest(board: "GM5TG0Y", model: "Umi Pro 3 Series GM5TG0Y",
            generation: "Gen30", processorVendor: CpuVendorKind.Amd, ecProjectId: 0x10);
        Assert.True(amdUmi.TongfangFamily);
        Assert.False(amdUmi.IsIntelNuc);
        Assert.False(amdUmi.IsUmi);

        TongfangControlModePolicy policy = TongfangControlModeService.PolicyFor(amdUmi);
        Assert.True(policy.InScope);
        Assert.True(policy.SupportsGcu);
        Assert.False(policy.FixedEc);
        Assert.True(policy.AllowsSwitch);
        Assert.True(FeatureVisibility.AllowsControlModeSelection(amdUmi));

        Assert.Null(registry.MatchManifest(amdUmi, out _));
        Assert.Equal(MechrevoBackendKind.Gcu, BackendRouter.Decide(amdUmi).Backend);
    }

    [Fact]
    public void GeneralTongfangOffersControlModeSwitchWhile1020IsFixedEc()
    {
        MachineIdentity tongfang = MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40",
            gcuInstalled: true, processorVendor: CpuVendorKind.Intel);
        Assert.True(tongfang.TongfangFamily);
        TongfangControlModePolicy generic = TongfangControlModeService.PolicyFor(tongfang);
        Assert.True(generic.InScope);
        Assert.True(generic.SupportsGcu);
        Assert.True(generic.AllowsSwitch);
        Assert.False(generic.FixedEc);
        Assert.True(FeatureVisibility.AllowsControlModeSelection(tongfang));

        MachineIdentity tf1020 = MachineIdentity.ForTest(board: "GK5CN6Z", ecProjectId: 0x06);
        Assert.True(tf1020.TongfangFamily);
        TongfangControlModePolicy fixedPolicy = TongfangControlModeService.PolicyFor(tf1020);
        Assert.True(fixedPolicy.InScope);
        Assert.False(fixedPolicy.SupportsGcu);
        Assert.True(fixedPolicy.FixedEc);
        Assert.False(FeatureVisibility.AllowsControlModeSelection(tf1020));
        Assert.Equal(MechrevoBackendKind.TongfangEc, BackendRouter.Decide(tf1020).Backend);

        MachineIdentity x10TiS = MachineIdentity.ForTest(board: "GM7MPHS", model: "X10Ti-S Series GM7MPHS",
            gcuInstalled: true, processorVendor: CpuVendorKind.Intel);
        Assert.False(TongfangControlModeService.PolicyFor(x10TiS).SupportsGcu);
    }

    [Fact]
    public void NonTongfangFamiliesAreOutOfControlModeScope()
    {
        MachineIdentity baolongda = MachineIdentity.ForTest(board: "MRID6-23", whitelisted: true, mifsClass: true);
        Assert.False(baolongda.TongfangFamily);
        Assert.False(TongfangControlModeService.PolicyFor(baolongda).InScope);
        Assert.False(FeatureVisibility.AllowsControlModeSelection(baolongda));

        MachineIdentity xingyao = MachineIdentity.ForTest(board: "P916F", generation: "Gen50") with { Xingyao14Family = true };
        Assert.False(TongfangControlModeService.PolicyFor(xingyao).InScope);

        MachineIdentity emdoor = MachineIdentity.ForTest(board: "WUJIE Series-Lark4-LNL", model: "WUJIE Series",
            processorVendor: CpuVendorKind.Intel) with { WujieLnlFamily = true, EmdoorEwmiFamily = true, EmdoorEwmiAvailable = true };
        Assert.False(emdoor.TongfangFamily);
        Assert.False(TongfangControlModeService.PolicyFor(emdoor).InScope);
        Assert.Equal(MechrevoBackendKind.EmdoorEwmi, BackendRouter.Decide(emdoor).Backend);

        MachineIdentity tongfangLnl = MachineIdentity.ForTest(board: "GM6LNL", generation: "NoDgpu")
            with { WujieLnlFamily = true, TongfangFamily = true };
        Assert.False(TongfangControlModeService.PolicyFor(tongfangLnl).InScope);

        MachineIdentity wujie16Pro = MachineIdentity.ForTest(board: "WUJIE16 Pro", model: "WUJIE16 Pro",
            processorVendor: CpuVendorKind.Intel);
        Assert.False(TongfangControlModeService.PolicyFor(wujie16Pro).InScope);
    }

    [Fact]
    public void ControlModeResolutionCoversFixedSwitchableAndRequestedModes()
    {
        MachineIdentity nuc = MachineIdentity.ForTest(board: "LAPKC71F", model: "NUC X15",
            processorVendor: CpuVendorKind.Intel);
        TongfangControlModePolicy fixedPolicy = TongfangControlModeService.PolicyFor(nuc);
        Assert.True(TongfangControlModeService.ResolveIsEcMode(fixedPolicy, runtimeActive: false, requestedMode: null));
        Assert.True(TongfangControlModeService.ResolveIsEcMode(fixedPolicy, runtimeActive: false,
            requestedMode: TongfangControlMode.TongfangGCU));

        MachineIdentity tongfang = MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40",
            gcuInstalled: true, processorVendor: CpuVendorKind.Intel);
        TongfangControlModePolicy policy = TongfangControlModeService.PolicyFor(tongfang);
        Assert.False(TongfangControlModeService.ResolveIsEcMode(policy, runtimeActive: false, requestedMode: null));
        Assert.False(TongfangControlModeService.ResolveIsEcMode(policy, runtimeActive: false,
            requestedMode: TongfangControlMode.TongfangGCU));
        Assert.True(TongfangControlModeService.ResolveIsEcMode(policy, runtimeActive: false,
            requestedMode: TongfangControlMode.TongfangEC));
        Assert.True(TongfangControlModeService.ResolveIsEcMode(policy, runtimeActive: true,
            requestedMode: TongfangControlMode.TongfangGCU));

        MachineIdentity baolongda = MachineIdentity.ForTest(board: "MRID6-23", whitelisted: true, mifsClass: true);
        Assert.False(TongfangControlModeService.ResolveIsEcMode(TongfangControlModeService.PolicyFor(baolongda),
            runtimeActive: true, requestedMode: TongfangControlMode.TongfangEC));
    }

    [Fact]
    public void EnvironmentModeOverridesConfiguredMode()
    {
        Assert.Equal(TongfangControlMode.TongfangGCU, TongfangControlModeService.ResolveRequestedMode(
            TongfangControlMode.TongfangGCU, TongfangControlMode.TongfangEC));
        Assert.Equal(TongfangControlMode.TongfangEC, TongfangControlModeService.ResolveRequestedMode(
            null, TongfangControlMode.TongfangEC));
        Assert.Equal(TongfangControlMode.TongfangGCU, TongfangControlModeService.ResolveRequestedMode(
            TongfangControlMode.TongfangGCU, null));
        Assert.Null(TongfangControlModeService.ResolveRequestedMode(null, null));
    }

    [Theory]
    [InlineData(null, "1", "TongfangEC")]
    [InlineData(null, "0", "TongfangGCU")]
    [InlineData(null, " 1 ", "TongfangEC")]
    [InlineData("TongfangEC", "0", "TongfangEC")]
    [InlineData("TongfangGCU", "1", "TongfangGCU")]
    [InlineData(" tongfangec ", "0", "TongfangEC")]
    [InlineData("bogus", "1", "TongfangEC")]
    [InlineData("bogus", "0", "TongfangGCU")]
    [InlineData(null, null, null)]
    public void ControlModeConfigMigrationPrefersNewKey(string? currentNew, string? legacy, string? expected)
    {
        Assert.Equal(expected, AppConfig.ResolveControlModeMigration(currentNew, legacy));
    }

    [Theory]
    [InlineData("TongfangEC", true, TongfangControlMode.TongfangEC)]
    [InlineData("tongfanggcu", true, TongfangControlMode.TongfangGCU)]
    [InlineData(" ec ", true, TongfangControlMode.TongfangEC)]
    [InlineData("gcu", true, TongfangControlMode.TongfangGCU)]
    [InlineData("other", false, TongfangControlMode.TongfangEC)]
    public void ControlModeNameParsing(string text, bool parsed, TongfangControlMode expected)
    {
        Assert.Equal(parsed, TongfangControlModeService.TryParseMode(text, out TongfangControlMode mode));
        if (parsed)
        {
            Assert.Equal(expected, mode);
            Assert.Equal(expected == TongfangControlMode.TongfangEC ? "TongfangEC" : "TongfangGCU",
                TongfangControlModeService.ToName(mode));
        }
    }

    [Theory]
    [InlineData(0x10, false, -1, 3)]
    [InlineData(0x11, false, -1, 3)]
    [InlineData(0x12, false, -1, 3)]
    [InlineData(0x02, false, -1, 0)]
    [InlineData(0x01, false, -1, 1)]
    [InlineData(0x03, false, -1, 2)]
    [InlineData(0x00, false, -1, 0)]
    // 本次下发自定义且 0x7AB 没被改走 ⇒ 仍按自定义显示。
    [InlineData(0x01, true, 1, 3)]
    public void NucVisualModeKeepsCustomWhenGateBitOrSelfCustom(int raw, bool selfCustom, int selfFanMode, int expected)
    {
        Assert.Equal(expected, NucPerformanceMode.DecodeVisualMode(raw, selfCustom, selfFanMode));
    }

    [Theory]
    [InlineData("silent", 2)]
    [InlineData("balanced", 0)]
    [InlineData("turbo", 1)]
    [InlineData("custom2", 3)]
    [InlineData("silentturbo", -1)]
    [InlineData(null, -1)]
    public void NucModeIdUsesItsOwnVisualTable(string? id, int expected)
    {
        Assert.Equal(expected, NucPerformanceMode.VisualForModeId(id));
    }

    [Theory]
    [InlineData(0, "balanced")]
    [InlineData(1, "turbo")]
    [InlineData(2, "silent")]
    [InlineData(3, null)]
    [InlineData(5, null)]
    public void NucVisualModeMapsToBuiltInId(int visualMode, string? expected)
    {
        Assert.Equal(expected, NucPerformanceMode.ModeIdForVisual(visualMode));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [InlineData(3, 3)]
    [InlineData(5, 2)]
    [InlineData(9, -1)]
    public void NucVisualModeMapsToOperatingMode(int visualMode, int expected)
    {
        Assert.Equal(expected, NucPerformanceMode.ToOperatingMode(visualMode));
    }

    [Theory]
    [InlineData(true, false, false, 0x08, true)]   // 无狂暴档：NUC 专用路径
    [InlineData(true, false, false, 0x0A, false)]  // 0x49F bit1=1：有狂暴档，走通用 EC
    [InlineData(true, false, true, 0x08, false)]   // 能力位已上报有狂暴档
    [InlineData(true, true, true, 0x0A, true)]     // LAPKC 版号固定走专用路径
    [InlineData(false, false, true, 0x0A, false)]  // 非 NUC/UMI 不走专用路径
    public void NucPerformancePathOnlyUsesDedicatedControlWithoutFirmwareTurbo(
        bool nucUmiFamily, bool nucX15, bool capabilityTurbo, int powerInputRaw, bool expected)
    {
        Assert.Equal(expected,
            NucPerformanceMode.UsesDedicatedControl(nucUmiFamily, nucX15, capabilityTurbo, powerInputRaw));
    }
}
