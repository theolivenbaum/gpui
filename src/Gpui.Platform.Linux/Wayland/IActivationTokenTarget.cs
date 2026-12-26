namespace Gpui.Platform.Linux.Wayland;

/// <summary>Receives an <c>xdg_activation_token_v1.done</c> event: a window activating itself, or a launch waiting for its token.</summary>
internal interface IActivationTokenTarget
{
    /// <summary>The compositor handed out <paramref name="value"/> for <paramref name="token"/>, which the target destroys.</summary>
    void OnActivationTokenDone(nint token, string value);
}
