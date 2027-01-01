using Android.App;
using Gpui.Platform.Android.Host;

namespace Gpui.Examples.Android;

[Activity(Label = "GPUI Hello", MainLauncher = true, Exported = true, Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
    ConfigurationChanges = GpuiActivity.HandledConfigurationChanges)]
public sealed class MainActivity : GpuiActivity
{
    protected override void OnLaunch(App cx) => AndroidDemo.Launch(cx);
}
