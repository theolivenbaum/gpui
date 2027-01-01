using System.Runtime.Versioning;

namespace Gpui.Platform.iOS;

/// <summary>The foreground color of the iOS status bar (Rust's <c>StatusBarContentStyle</c>).</summary>
public enum StatusBarContentStyle : byte
{
    /// <summary>Light content, for dark backgrounds.</summary>
    Light,
    /// <summary>Dark content, for light backgrounds (the default).</summary>
    Dark,
}

/// <summary>The status bar's content style (Rust's <c>set_status_bar_style</c>).</summary>
public static class StatusBar
{
    /// <summary>The style windows' view controllers report; main thread only.</summary>
    public static StatusBarContentStyle Style { get; private set; } = StatusBarContentStyle.Dark;

    /// <summary>Sets the status bar's content style and asks each window's root view controller to apply it.</summary>
    [SupportedOSPlatform("ios")]
    public static void SetStyle(StatusBarContentStyle style)
    {
        Style = style;
        IosPlatform.Current?.Application.State.WithWindows(window => (window as IosWindow)?.SetNeedsStatusBarAppearanceUpdate());
    }
}
