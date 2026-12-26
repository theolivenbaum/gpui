namespace Gpui;

public sealed partial class App
{
    /// <summary>
    /// Removes <paramref name="image"/>'s frames from every window's sprite atlas (Rust's <c>drop_image</c>), e.g. when
    /// an image cache forgets it. <paramref name="currentWindow"/> is the window being updated, if any; it is dropped
    /// from there too.
    /// </summary>
    public void DropImage(RenderImage image, Window? currentWindow = null)
    {
        foreach (Window window in _windows.Values)
        {
            if (window != currentWindow)
            {
                window.DropImage(image);
            }
        }
        currentWindow?.DropImage(image);
    }
}
