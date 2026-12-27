namespace Gpui.Platform.Windows.Tests;

/// <summary>Sizing a window's frame around the client area it was asked for.</summary>
public sealed class WindowFrameTests
{
    [Fact]
    public void AClientDecoratedFrameAddsOnlyTheSideAndBottomBorders()
    {
        // samples/Controls under Wine: created from AdjustWindowRectEx around a 1440x1210 client at (240, 60), whose top
        // it moved up by the caption; WM_NCCALCSIZE then removed the caption, so the client area started at y = 30.
        var window = new RECT { Left = 236, Top = 30, Right = 1684, Bottom = 1244 };
        var clientOrigin = new POINT { X = 240, Y = 30 };
        var clientSize = new POINT { X = 1440, Y = 1210 };
        var requested = new RECT { Left = 240, Top = 60, Right = 1680, Bottom = 1270 };

        RECT fitted = RECT.AroundClient(requested, window, clientOrigin, clientSize);

        Assert.Equal((236, 60, 1684, 1274), (fitted.Left, fitted.Top, fitted.Right, fitted.Bottom));
    }

    [Fact]
    public void AFrameThatAlreadyFitsIsKept()
    {
        var window = new RECT { Left = 92, Top = 66, Right = 608, Bottom = 604 };
        var clientOrigin = new POINT { X = 100, Y = 97 };
        var requested = new RECT { Left = 100, Top = 97, Right = 600, Bottom = 597 };

        RECT fitted = RECT.AroundClient(requested, window, clientOrigin, new POINT { X = 500, Y = 500 });

        Assert.Equal((92, 66, 608, 604), (fitted.Left, fitted.Top, fitted.Right, fitted.Bottom));
    }
}
