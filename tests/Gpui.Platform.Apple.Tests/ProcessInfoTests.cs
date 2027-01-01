namespace Gpui.Platform.Apple.Tests;

public sealed class ProcessInfoTests
{
    [Theory]
    [InlineData(0, ThermalState.Nominal)]
    [InlineData(1, ThermalState.Fair)]
    [InlineData(2, ThermalState.Serious)]
    [InlineData(3, ThermalState.Critical)]
    [InlineData(4, ThermalState.Nominal)]
    [InlineData(-1, ThermalState.Nominal)]
    public void ThermalStatesMapAsInRust(long native, ThermalState expected) => Assert.Equal(expected, ProcessInfo.ThermalStateFromNative(native));

    [Fact]
    public void LowPowerModeIsTheOnlyReportedPowerMode()
    {
        Assert.Equal(PowerMode.LowPower, ProcessInfo.PowerModeFromNative(true));
        Assert.Equal(PowerMode.Unknown, ProcessInfo.PowerModeFromNative(false));
    }
}

public sealed class AppleActivityTests
{
    [Fact]
    public void AppNapPreventionIsUserInitiatedWorkThatAllowsIdleSleep()
    {
        // Foundation's NSActivityOptions values (NSProcessInfo.h).
        Assert.Equal(0x00FF_FFFFUL, AppleActivity.UserInitiated);
        Assert.Equal(0x00EF_FFFFUL, AppleActivity.UserInitiatedAllowingIdleSystemSleep);
    }
}
