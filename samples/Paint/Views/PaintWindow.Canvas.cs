using System.Numerics;

namespace Gpui.Samples.Paint;

/// <summary>A handle on the canvas's right or bottom edge (or corner) that resizes it when dragged.</summary>
public enum ResizeHandle : byte
{
    Right,
    Bottom,
    Corner,
}

public sealed partial class PaintWindow
{
    private enum CanvasDragKind : byte
    {
        None,
        Tool,
        Pan,
        Resize,
    }

    private CanvasDragKind _canvasDrag;
    private ResizeHandle _resizeHandle;
    private Vector2 _dragStart;
    private Vector2 _panStartOffset;
    private Bounds<Pixels> _areaBounds;

    /// <summary>What the canvas area's prepaint hands its paint.</summary>
    private sealed record AreaFrame(Hitbox Area, Hitbox Right, Hitbox Bottom, Hitbox Corner, Vector2 CanvasOrigin, Vector2 ShownSize);

    /// <summary>Where a canvas point is in the window (for tests that drive the canvas with the mouse).</summary>
    public Point<Pixels> WindowPoint(Vector2 canvasPoint)
    {
        Vector2 local = State.Viewport.FromCanvas(canvasPoint);
        return new Point<Pixels>(Px(_areaBounds.Left.Value + local.X), Px(_areaBounds.Top.Value + local.Y));
    }

    private Vector2 Local(Point<Pixels> position) => new(position.X.Value - _areaBounds.Left.Value, position.Y.Value - _areaBounds.Top.Value);

    private Vector2 CanvasPoint(Point<Pixels> position) => State.Viewport.ToCanvas(Local(position));

    private Div CanvasArea(Window window, Theme theme, Context<PaintWindow> cx)
    {
        Div area = Div()
            .WithId("canvas-area")
            .Relative()
            .Flex1()
            .MinH0()
            .OverflowHidden()
            .Bg(theme.Canvas)
            // Image files dragged in from the file manager: an accent frame while over the canvas, opened on drop.
            .Border2()
            .BorderColor(Hsla.TransparentBlack)
            .CanDrop((value, _, _) => value is ExternalPaths paths && paths.Paths.Any(IsImagePath))
            .DragOver<ExternalPaths>(s => s.BorderColor(theme.Accent).Bg(theme.Canvas.Blend(theme.Accent.Opacity(theme.IsDark ? 0.16f : 0.10f))))
            .OnDrop<ExternalPaths>((paths, w, a) => Update(a, (v, c) => v.OpenDropped(paths.Paths, w, c)))
            .Child(Canvas<AreaFrame>(PrepaintCanvas, (bounds, frame, w, app) => PaintCanvas(bounds, frame, w, app, theme)).Absolute().Inset0().SizeFull());

        if (State.Text is { } edit)
        {
            // The field the text is typed into, just below the line being placed.
            float lineHeight = State.TextRasterizer?.LineHeight(State.FontSize) ?? State.FontSize;
            Vector2 at = State.Viewport.FromCanvas(new Vector2(edit.Anchor.X, edit.Anchor.Y + lineHeight));
            Vector2 size = State.Viewport.Size;
            float left = Math.Clamp(at.X, 8, Math.Max(8, size.X - 248));
            float top = Math.Clamp(at.Y + 10, 8, Math.Max(8, size.Y - 44));
            area = area.Child(
                Div()
                    .WithId("text-entry")
                    .Occlude()
                    .Absolute()
                    .Left(Px(left))
                    .Top(Px(top))
                    .W(Px(240))
                    .Child(Controls.Popover(theme).P(Px(4)).Child(TextInput.AsView())));
        }
        return area;
    }

    private AreaFrame PrepaintCanvas(Bounds<Pixels> bounds, Window window, App app)
    {
        _areaBounds = bounds;
        Document doc = State.Document;
        Viewport viewport = State.Viewport;
        viewport.SetSize(new Vector2(bounds.Size.Width.Value, bounds.Size.Height.Value), doc.Width, doc.Height);
        if (_fitPending && viewport.HasSize)
        {
            _fitPending = false;
            viewport.Fit(doc.Width, doc.Height);
            if (StartZoom is { } zoom)
            {
                StartZoom = null;
                viewport.ZoomTo(zoom, viewport.Center, doc.Width, doc.Height);
            }
            // The status bar shows the zoom: draw again with it.
            app.Defer(a => Update(a, (_, c) => c.Notify()));
        }
        (int w, int h) = ResizePreview ?? (doc.Width, doc.Height);
        Vector2 origin = new(bounds.Left.Value + viewport.Offset.X, bounds.Top.Value + viewport.Offset.Y);
        Vector2 shown = new Vector2(w, h) * viewport.Zoom;
        Hitbox area = window.InsertHitbox(bounds, HitboxBehavior.Normal);
        Hitbox Handle(float x, float y) => window.InsertHitbox(
            new Bounds<Pixels>(new Point<Pixels>(Px(x - 2), Px(y - 2)), new Size<Pixels>(Px(HandleSize + 4), Px(HandleSize + 4))), HitboxBehavior.BlockMouse);
        float right = origin.X + shown.X + 3, bottom = origin.Y + shown.Y + 3;
        return new AreaFrame(
            area,
            Handle(right, origin.Y + (shown.Y / 2) - (HandleSize / 2)),
            Handle(origin.X + (shown.X / 2) - (HandleSize / 2), bottom),
            Handle(right, bottom),
            origin,
            shown);
    }

    private void PaintCanvas(Bounds<Pixels> bounds, AreaFrame frame, Window window, App app, Theme theme)
    {
        Document doc = State.Document;
        Viewport viewport = State.Viewport;
        float zoom = viewport.Zoom;
        float scale = window.ScaleFactor;
        // Snap the canvas's corner to a device pixel, so overlays line up with its pixels.
        Vector2 origin = new(MathF.Round(frame.CanvasOrigin.X * scale) / scale, MathF.Round(frame.CanvasOrigin.Y * scale) / scale);
        Bounds<Pixels> canvasBounds = Rect(origin.X, origin.Y, doc.Width * zoom, doc.Height * zoom);

        window.WithContentMask(new ContentMask<Pixels>(bounds), () =>
        {
            window.PaintDropShadows(canvasBounds, default,
            [
                new BoxShadow(Theme.FromHex(0x000000, theme.IsDark ? 0.45f : 0.10f), new Point<Pixels>(Px(0), Px(2)), Px(10), Px(0), false),
                new BoxShadow(Theme.FromHex(0x000000, theme.IsDark ? 0.6f : 0.12f), new Point<Pixels>(Px(0), Px(0)), Px(1), Px(0), false),
            ]);
            _renderer.Paint(window, doc, zoom, canvasBounds.Origin, bounds, State.PixelGrid, theme);
            PaintOverlays(window, origin, zoom, theme, frame);
        });

        // Cursors.
        window.SetCursorStyle(CursorStyle.ResizeLeftRight, frame.Right);
        window.SetCursorStyle(CursorStyle.ResizeUpDown, frame.Bottom);
        window.SetCursorStyle(CursorStyle.ResizeUpLeftDownRight, frame.Corner);
        window.SetCursorStyle(AreaCursor(), frame.Area);

        window.OnMouseEvent<MouseDownEvent>((e, phase, w, a) =>
        {
            if (phase != DispatchPhase.Bubble || _canvasDrag != CanvasDragKind.None)
            {
                return;
            }
            ResizeHandle? handle = frame.Corner.IsHovered(w) ? ResizeHandle.Corner
                : frame.Right.IsHovered(w) ? ResizeHandle.Right
                : frame.Bottom.IsHovered(w) ? ResizeHandle.Bottom
                : null;
            if (handle is null && !frame.Area.IsHovered(w))
            {
                return;
            }
            Update(a, (v, c) => v.OnCanvasMouseDown(e, handle, w, c));
        });
        window.OnMouseEvent<MouseMoveEvent>((e, phase, w, a) =>
        {
            if (phase != DispatchPhase.Bubble)
            {
                return;
            }
            bool hovered = frame.Area.IsHovered(w);
            if (_canvasDrag == CanvasDragKind.None && !hovered && State.HoverPixel is null)
            {
                return;
            }
            Update(a, (v, c) => v.OnCanvasMouseMove(e, hovered, c));
        });
        window.OnMouseEvent<MouseUpEvent>((e, phase, w, a) =>
        {
            if (phase == DispatchPhase.Bubble && _canvasDrag != CanvasDragKind.None)
            {
                Update(a, (v, c) => v.OnCanvasMouseUp(e, w, c));
            }
        });
        window.OnMouseEvent<ScrollWheelEvent>((e, phase, w, a) =>
        {
            if (phase == DispatchPhase.Bubble && frame.Area.ShouldHandleScroll(w))
            {
                Update(a, (v, c) => v.OnCanvasScroll(e, c));
            }
        });
        window.OnMouseEvent<PinchEvent>((e, phase, w, a) =>
        {
            if (phase == DispatchPhase.Bubble && frame.Area.IsHovered(w))
            {
                Update(a, (v, c) =>
                {
                    v.ZoomAround(v.State.Viewport.Zoom * (1 + e.Delta), v.Local(e.Position));
                    c.Notify();
                });
            }
        });
    }

    /// <summary>Whether a dropped file looks like an image this app opens.</summary>
    public static bool IsImagePath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";

    /// <summary>Opens the first image of files dropped on the canvas (asking first about unsaved changes).</summary>
    public void OpenDropped(IReadOnlyList<string> paths, Window window, Context<PaintWindow> cx)
    {
        if (paths.FirstOrDefault(IsImagePath) is not { } path)
        {
            return;
        }
        WindowId handle = window.Id;
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (await ConfirmDiscard(weak, acx, handle))
            {
                await LoadFile(weak, acx, path);
            }
        });
    }

    private CursorStyle AreaCursor()
    {
        if (_canvasDrag == CanvasDragKind.Pan)
        {
            return CursorStyle.ClosedHand;
        }
        if (_spaceHeld)
        {
            return CursorStyle.OpenHand;
        }
        return State.Tool switch
        {
            Tool.Select => State.Selection is { } s && State.HoverPixel is var (x, y) && s.Rect.Contains(x, y) ? CursorStyle.OpenHand : CursorStyle.Arrow,
            Tool.Text => CursorStyle.IBeam,
            Tool.Pencil or Tool.Brush or Tool.Eraser or Tool.Line or Tool.Rectangle or Tool.Ellipse or Tool.Fill or Tool.Eyedropper => CursorStyle.Crosshair,
        };
    }

    private void PaintOverlays(Window window, Vector2 origin, float zoom, Theme theme, AreaFrame frame)
    {
        Document doc = State.Document;
        Bounds<Pixels> ToScreen(PixelRect r) => Rect(origin.X + (r.X * zoom), origin.Y + (r.Y * zoom), r.Width * zoom, r.Height * zoom);

        if (ResizePreview is var (pw, ph))
        {
            window.PaintQuad(PaintQuad.Outline(Rect(origin.X, origin.Y, pw * zoom, ph * zoom), theme.Accent, BorderStyle.Dashed));
        }

        if (State.Selection is { } selection)
        {
            Bounds<Pixels> r = ToScreen(selection.Rect);
            window.PaintQuad(PaintQuad.Outline(r, Theme.FromHex(0xffffff, 0.9f)));
            window.PaintQuad(PaintQuad.Outline(r, Theme.FromHex(0x1d1d1f), BorderStyle.Dashed));
        }

        if (State.Text is { } edit)
        {
            float lineHeight = State.TextRasterizer?.LineHeight(State.FontSize) ?? State.FontSize;
            PixelRect box = new PixelRect(edit.Anchor.X, edit.Anchor.Y, 2, (int)MathF.Ceiling(lineHeight)).Union(doc.InSession ? doc.Touched : PixelRect.Empty);
            Bounds<Pixels> r = ToScreen(box);
            Bounds<Pixels> padded = Rect(r.Left.Value - 4, r.Top.Value - 3, r.Size.Width.Value + 8, r.Size.Height.Value + 6);
            window.PaintQuad(PaintQuad.Outline(padded, theme.Accent, BorderStyle.Dashed));
        }

        // The brush's footprint around the pointer.
        if (State.HoverPoint is { } hover && State.Tool is Tool.Brush or Tool.Eraser or Tool.Pencil && _canvasDrag != CanvasDragKind.Pan && !_spaceHeld)
        {
            float diameter = State.Width * zoom;
            if (diameter >= 6)
            {
                Vector2 center = origin + (hover * zoom);
                Bounds<Pixels> ring = Rect(center.X - (diameter / 2), center.Y - (diameter / 2), diameter, diameter);
                Corners<Pixels> round = Corners<Pixels>.All(Px(diameter / 2));
                window.PaintQuad(new PaintQuad(ring, round, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), Theme.FromHex(0xffffff, 0.8f), BorderStyle.Solid));
                Bounds<Pixels> inner = Rect(ring.Left.Value + 1, ring.Top.Value + 1, diameter - 2, diameter - 2);
                window.PaintQuad(new PaintQuad(inner, Corners<Pixels>.All(Px((diameter / 2) - 1)), Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), Theme.FromHex(0x000000, 0.55f), BorderStyle.Solid));
            }
        }

        // Resize handles just outside the right and bottom edges.
        foreach (Hitbox handle in (ReadOnlySpan<Hitbox>)[frame.Right, frame.Bottom, frame.Corner])
        {
            Bounds<Pixels> b = handle.Bounds;
            Bounds<Pixels> square = Rect(b.Left.Value + 2, b.Top.Value + 2, HandleSize, HandleSize);
            window.PaintQuad(new PaintQuad(square, Corners<Pixels>.All(Px(1.5f)), theme.Control, Edges<Pixels>.All(Px(1)), theme.SecondaryText, BorderStyle.Solid));
        }
    }

    private static Bounds<Pixels> Rect(float x, float y, float w, float h) =>
        new(new Point<Pixels>(Px(x), Px(y)), new Size<Pixels>(Px(MathF.Max(0, w)), Px(MathF.Max(0, h))));

    // ---- Canvas input ----------------------------------------------------------------------------

    private void OnCanvasMouseDown(MouseDownEvent e, ResizeHandle? handle, Window window, Context<PaintWindow> cx)
    {
        if (SizePopoverOpen)
        {
            SizePopoverOpen = false;
        }
        _dragStart = new Vector2(e.Position.X.Value, e.Position.Y.Value);
        if (handle is { } h && e.Button == MouseButton.Left)
        {
            State.CommitPending();
            _canvasDrag = CanvasDragKind.Resize;
            _resizeHandle = h;
            ResizePreview = (State.Document.Width, State.Document.Height);
        }
        else if (e.Button == MouseButton.Middle || (e.Button == MouseButton.Left && _spaceHeld))
        {
            _canvasDrag = CanvasDragKind.Pan;
            _panStartOffset = State.Viewport.Offset;
        }
        else if (e.Button is MouseButton.Left or MouseButton.Right)
        {
            bool hadText = State.Text is not null;
            State.PointerDown(CanvasPoint(e.Position), e.Button == MouseButton.Right ? ColorSlot.Secondary : ColorSlot.Primary,
                e.Modifiers.Has(Modifiers.Shift), e.Modifiers.Has(Modifiers.Alt));
            _canvasDrag = State.IsDragging ? CanvasDragKind.Tool : CanvasDragKind.None;
            if (State.Text is not null && (!hadText || State.Tool == Tool.Text))
            {
                StartTextEdit(window, cx);
            }
            else
            {
                window.Focus(FocusHandle);
            }
        }
        // The canvas decides focus itself (the window would otherwise focus the root on this click).
        window.PreventDefault();
        cx.Notify();
    }

    private void OnCanvasMouseMove(MouseMoveEvent e, bool hovered, Context<PaintWindow> cx)
    {
        Vector2 point = CanvasPoint(e.Position);
        Document doc = State.Document;
        switch (_canvasDrag)
        {
            case CanvasDragKind.Pan:
                Vector2 delta = new Vector2(e.Position.X.Value, e.Position.Y.Value) - _dragStart;
                State.Viewport.ScrollBy(_panStartOffset + delta - State.Viewport.Offset, doc.Width, doc.Height);
                break;
            case CanvasDragKind.Resize:
                (int w, int h) = (doc.Width, doc.Height);
                int newW = _resizeHandle is ResizeHandle.Right or ResizeHandle.Corner ? (int)MathF.Round(point.X) : w;
                int newH = _resizeHandle is ResizeHandle.Bottom or ResizeHandle.Corner ? (int)MathF.Round(point.Y) : h;
                ResizePreview = (Math.Clamp(newW, 1, Document.MaxSide), Math.Clamp(newH, 1, Document.MaxSide));
                break;
            case CanvasDragKind.Tool:
                State.PointerMove(point, e.Modifiers.Has(Modifiers.Shift));
                break;
            case CanvasDragKind.None:
                break;
        }
        (int X, int Y)? pixel = hovered ? ((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y)) : null;
        if (pixel is var (px, py) && !doc.Bounds.Contains(px, py))
        {
            pixel = null;
        }
        State.HoverPoint = hovered ? point : null;
        State.HoverPixel = pixel;
        cx.Notify();
    }

    private void OnCanvasMouseUp(MouseUpEvent e, Window window, Context<PaintWindow> cx)
    {
        switch (_canvasDrag)
        {
            case CanvasDragKind.Resize:
                if (ResizePreview is var (w, h))
                {
                    State.ResizeCanvas(w, h);
                }
                ResizePreview = null;
                break;
            case CanvasDragKind.Tool:
                State.PointerUp(CanvasPoint(e.Position), e.Modifiers.Has(Modifiers.Shift));
                break;
            case CanvasDragKind.Pan or CanvasDragKind.None:
                break;
        }
        _canvasDrag = CanvasDragKind.None;
        cx.Notify();
    }

    private void OnCanvasScroll(ScrollWheelEvent e, Context<PaintWindow> cx)
    {
        Document doc = State.Document;
        Point<Pixels> delta = e.Delta.PixelDelta(Px(20));
        Vector2 anchor = Local(e.Position);
        if (e.Modifiers.Has(ModifiersExtensions.Secondary) || e.Modifiers.Has(Modifiers.Control))
        {
            if (e.Delta.Kind == ScrollDeltaKind.Lines)
            {
                ZoomAround(State.Viewport.Step(e.Delta.Y > 0 ? 1 : -1), anchor);
            }
            else
            {
                ZoomAround(State.Viewport.Zoom * MathF.Exp(delta.Y.Value * 0.01f), anchor);
            }
        }
        else
        {
            Vector2 d = new(delta.X.Value, delta.Y.Value);
            if (e.Modifiers.Has(Modifiers.Shift) && e.Delta.Kind == ScrollDeltaKind.Lines)
            {
                d = new Vector2(d.Y, d.X);
            }
            State.Viewport.ScrollBy(d, doc.Width, doc.Height);
        }
        cx.Notify();
    }
}
