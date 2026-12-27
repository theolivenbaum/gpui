# HelloWorld.iOS

GPUI on iOS: a port of Rust's `crates/gpui_platform_ios/examples/ios.rs`, plus a text field, a scrolling log and the
mobile APIs (insets, back gesture, lifecycle, memory warnings). `Application.Create()` picks the UIKit backend
(`Gpui.Platform.iOS`) on iOS, as it picks AppKit on macOS.

This project needs the .NET iOS workload and Xcode, so it builds only on a Mac. It is not in `Gpui.slnx`, which keeps
building on Linux and Windows.

## Run it in the simulator

```sh
# once: the workload and a simulator runtime (Xcode → Settings → Components)
dotnet workload install ios
xcrun simctl list devices available            # pick a device, e.g. "iPhone 16"

# build and launch (Debug runs on the Mono interpreter; add -p:PublishAot=true to try NativeAOT)
cd examples/HelloWorld.iOS
dotnet build -t:Run -f net11.0-ios -p:RuntimeIdentifier=iossimulator-arm64 \
  -p:_DeviceName=:v2:udid=$(xcrun simctl list devices available | grep -m1 'iPhone 16 (' | grep -oE '[0-9A-F-]{36}')
```

On an Intel Mac use `-p:RuntimeIdentifier=iossimulator-x64`. To watch the app's output:
`xcrun simctl spawn booted log stream --predicate 'process == "HelloWorld.iOS"'`.

Without `-t:Run`, the bundle is at `bin/Debug/net11.0-ios/iossimulator-arm64/HelloWorld.iOS.app`; install and launch
it with `xcrun simctl install booted <app>` and `xcrun simctl launch --console booted dev.gpui.helloworld-ios`.

`Info.plist` declares the scene configuration that names GPUI's scene delegate (`GPUIIosSceneDelegate`); keep it in
apps of your own, since UIKit restores scenes by that name.

What to check is listed under "Next session on macOS: iOS simulator" in `TODO.md`.
