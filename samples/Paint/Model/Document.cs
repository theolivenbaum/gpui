namespace Gpui.Samples.Paint;

/// <summary>How an edit session turns coverage into pixels.</summary>
public enum CoverageMode : byte
{
    /// <summary>Paints the session color over the canvas as it was, at each pixel's coverage.</summary>
    Paint,
    /// <summary>Erases the canvas as it was toward transparency, at each pixel's coverage.</summary>
    Erase,
}

/// <summary>
/// The canvas being edited, its undo history, and the region changed since the view last drew it.
/// <para>
/// Every edit runs in a <em>session</em> (<see cref="Begin"/> … <see cref="Commit"/>): the session keeps the canvas as
/// it was when it began and a coverage mask. Tools raise coverage (the mask keeps the maximum, so a stroke that crosses
/// itself doesn't darken) and <see cref="ApplyCoverage"/> recomputes those pixels from the saved canvas, so a stroke
/// is drawn once however its dabs overlap, and a shape being dragged is redrawn from scratch with <see cref="Revert"/>.
/// <see cref="Commit"/> records the pixels the session touched as one undo step.
/// </para>
/// </summary>
public sealed class Document
{
    public const int MaxSide = 4096;

    private Bitmap? _before;
    private byte[] _mask = [];
    private PixelRect _touched;
    private PixelRect _masked;
    private uint _color;
    private CoverageMode _mode;
    private bool _sessionOpen;

    public Document(int width, int height)
    {
        Pixels = new Bitmap(width, height);
        _mask = new byte[width * height];
    }

    public Document(Bitmap pixels)
    {
        Pixels = pixels;
        _mask = new byte[pixels.Width * pixels.Height];
    }

    public Bitmap Pixels { get; private set; }

    public int Width => Pixels.Width;

    public int Height => Pixels.Height;

    public PixelRect Bounds => Pixels.Bounds;

    public History History { get; } = new();

    /// <summary>Bumped by every committed change, undo and redo: compare with a saved value to tell unsaved edits.</summary>
    public long Version { get; private set; }

    /// <summary>Bumped whenever the canvas is resized or replaced, so views redraw it whole.</summary>
    public int Generation { get; private set; }

    /// <summary>Pixels changed since the last <see cref="TakeDirty"/>.</summary>
    public PixelRect Dirty { get; private set; }

    public bool InSession => _sessionOpen;

    /// <summary>The canvas as it was when the session began.</summary>
    public Bitmap SessionBase => _before ?? throw new InvalidOperationException("No edit session.");

    /// <summary>Pixels the session has changed so far.</summary>
    public PixelRect Touched => _touched;

    /// <summary>Returns and clears the region changed since the last call.</summary>
    public PixelRect TakeDirty()
    {
        PixelRect dirty = Dirty;
        Dirty = PixelRect.Empty;
        return dirty;
    }

    public void MarkDirty(PixelRect rect) => Dirty = Dirty.Union(rect.Intersect(Bounds));

    // ---- Sessions ---------------------------------------------------------------------------

    /// <summary>Starts an edit session painting <paramref name="color"/> (or erasing) where coverage is raised.</summary>
    public void Begin(PaintColor color = default, CoverageMode mode = CoverageMode.Paint)
    {
        if (InSession)
        {
            throw new InvalidOperationException("An edit session is already open.");
        }
        if (_before is null || _before.Width != Width || _before.Height != Height)
        {
            _before = Pixels.Clone();
        }
        else
        {
            Pixels.Pixels.AsSpan().CopyTo(_before.Pixels);
        }
        _color = color.Premultiplied;
        _mode = mode;
        _touched = PixelRect.Empty;
        _masked = PixelRect.Empty;
        _sessionOpen = true;
    }

    private Bitmap Before => _sessionOpen ? _before! : throw new InvalidOperationException("No edit session.");

    /// <summary>The coverage mask row <paramref name="y"/>, from <paramref name="x"/>, <paramref name="length"/> long.</summary>
    public Span<byte> MaskRow(int y, int x, int length) => _mask.AsSpan((y * Width) + x, length);

    /// <summary>Raises coverage at a pixel to <paramref name="value"/> (keeping the maximum).</summary>
    public void Cover(int x, int y, byte value)
    {
        ref byte m = ref _mask[(y * Width) + x];
        if (value > m)
        {
            m = value;
        }
    }

    /// <summary>Recomputes the pixels of <paramref name="rect"/> from the saved canvas and the coverage mask.</summary>
    public void ApplyCoverage(PixelRect rect)
    {
        Bitmap before = Before;
        rect = rect.Intersect(Bounds);
        if (rect.IsEmpty)
        {
            return;
        }
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            ReadOnlySpan<uint> under = before.Row(y, rect.X, rect.Width);
            ReadOnlySpan<byte> mask = MaskRow(y, rect.X, rect.Width);
            Span<uint> dst = Pixels.Row(y, rect.X, rect.Width);
            switch (_mode)
            {
                case CoverageMode.Paint:
                    PixelOps.PaintRow(under, mask, dst, _color);
                    break;
                case CoverageMode.Erase:
                    PixelOps.EraseRow(under, mask, dst);
                    break;
            }
        }
        _masked = _masked.Union(rect);
        Touch(rect);
    }

    /// <summary>Records that the session wrote <paramref name="rect"/> directly (not through coverage).</summary>
    public void Touch(PixelRect rect)
    {
        rect = rect.Intersect(Bounds);
        _touched = _touched.Union(rect);
        MarkDirty(rect);
    }

    /// <summary>Puts back the canvas as it was when the session began and clears the coverage, keeping the session open.</summary>
    public void Revert()
    {
        Bitmap before = Before;
        Pixels.CopyFrom(before, _touched);
        MarkDirty(_touched);
        for (int y = _masked.Y; y < _masked.Bottom; y++)
        {
            MaskRow(y, _masked.X, _masked.Width).Clear();
        }
        _touched = PixelRect.Empty;
        _masked = PixelRect.Empty;
    }

    /// <summary>Ends the session, recording what it changed as one undo step named <paramref name="label"/>.</summary>
    /// <returns>Whether anything changed.</returns>
    public bool Commit(string label)
    {
        Bitmap before = Before;
        PixelRect rect = _touched;
        bool changed = false;
        if (!rect.IsEmpty)
        {
            uint[] old = before.Copy(rect);
            uint[] now = Pixels.Copy(rect);
            if (!old.AsSpan().SequenceEqual(now))
            {
                History.Record(new Change
                {
                    Label = label,
                    Rect = rect,
                    Before = old,
                    After = now,
                    SizeBefore = (Width, Height),
                    SizeAfter = (Width, Height),
                });
                Version++;
                changed = true;
            }
        }
        EndSession();
        return changed;
    }

    /// <summary>Ends the session and puts the canvas back as it was.</summary>
    public void Cancel()
    {
        Revert();
        EndSession();
    }

    private void EndSession()
    {
        for (int y = _masked.Y; y < _masked.Bottom; y++)
        {
            MaskRow(y, _masked.X, _masked.Width).Clear();
        }
        _touched = PixelRect.Empty;
        _masked = PixelRect.Empty;
        _sessionOpen = false;
    }

    // ---- Whole-canvas changes ---------------------------------------------------------------

    /// <summary>Resizes the canvas keeping its top-left; new area is transparent. One undo step.</summary>
    public void Resize(int width, int height, string label = "Resize Canvas")
    {
        width = Math.Clamp(width, 1, MaxSide);
        height = Math.Clamp(height, 1, MaxSide);
        if (width == Width && height == Height)
        {
            return;
        }
        Bitmap resized = new(width, height);
        resized.CopyFrom(Pixels, resized.Bounds.Intersect(Bounds));
        Replace(resized, label);
    }

    /// <summary>Replaces the canvas with <paramref name="pixels"/> (any size) as one undo step.</summary>
    public void Replace(Bitmap pixels, string label)
    {
        RequireNoSession();
        History.Record(new Change
        {
            Label = label,
            Rect = new PixelRect(0, 0, Math.Max(Width, pixels.Width), Math.Max(Height, pixels.Height)),
            Before = (uint[])Pixels.Pixels.Clone(),
            After = (uint[])pixels.Pixels.Clone(),
            SizeBefore = (Width, Height),
            SizeAfter = (pixels.Width, pixels.Height),
        });
        SetPixels(pixels);
        Version++;
    }

    public bool Undo()
    {
        RequireNoSession();
        if (History.PopUndo() is not { } change)
        {
            return false;
        }
        Apply(change, change.Before, change.SizeBefore);
        return true;
    }

    public bool Redo()
    {
        RequireNoSession();
        if (History.PopRedo() is not { } change)
        {
            return false;
        }
        Apply(change, change.After, change.SizeAfter);
        return true;
    }

    private void Apply(Change change, uint[] pixels, (int Width, int Height) size)
    {
        if (change.Resizes)
        {
            SetPixels(new Bitmap(size.Width, size.Height, (uint[])pixels.Clone()));
        }
        else
        {
            Pixels.Write(change.Rect, pixels);
            MarkDirty(change.Rect);
        }
        Version++;
    }

    private void SetPixels(Bitmap pixels)
    {
        Pixels = pixels;
        if (_mask.Length != pixels.Width * pixels.Height)
        {
            _mask = new byte[pixels.Width * pixels.Height];
        }
        _before = null;
        Generation++;
        Dirty = Bounds;
    }

    private void RequireNoSession()
    {
        if (_sessionOpen)
        {
            throw new InvalidOperationException("Finish the edit session first.");
        }
    }
}
