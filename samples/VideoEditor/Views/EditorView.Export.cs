using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>The export sheet's state: settings, then progress, then the result.</summary>
public sealed class ExportSheet
{
    public required ExportFormat Format { get; set; }
    /// <summary>The output's short side in pixels (720 or 1080).</summary>
    public int ShortSide { get; set; } = 1080;
    public required string OutputPath { get; set; }
    /// <summary>Whether the user picked the path (otherwise it follows the format).</summary>
    public bool CustomPath { get; set; }
    public ExportProgress? Progress { get; set; }
    public ExportResult? Result { get; set; }
    public CancellationTokenSource? Cancellation { get; set; }
    public Task<ExportResult>? Task { get; set; }

    public bool Running => Cancellation is not null && Result is null;
}

public sealed partial class EditorView
{
    /// <summary>Where exports go unless the user picks a path: the Movies/Videos folder, else the home folder.</summary>
    public static string DefaultExportPath(Project project, ExportFormat format)
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        string name = string.Concat(project.Name.Split(Path.GetInvalidFileNameChars()));
        return format switch
        {
            ExportFormat.Mp4 => Path.Combine(folder, name + ".mp4"),
            ExportFormat.PngSequence => Path.Combine(folder, name + " frames"),
        };
    }

    /// <summary>The output size for a short side of <paramref name="shortSide"/> at the canvas aspect (even numbers, as H.264 wants).</summary>
    public static (int Width, int Height) ExportSize(CanvasSettings canvas, int shortSide)
    {
        double aspect = canvas.Aspect;
        (double w, double h) = aspect >= 1 ? (shortSide * aspect, (double)shortSide) : ((double)shortSide, shortSide / aspect);
        return ((int)Math.Round(w / 2) * 2, (int)Math.Round(h / 2) * 2);
    }

    public void OpenExport(Window window, Context<EditorView> cx)
    {
        Pause(cx);
        ExportFormat format = Ffmpeg.IsAvailable ? ExportFormat.Mp4 : ExportFormat.PngSequence;
        Export = new ExportSheet { Format = format, OutputPath = DefaultExportPath(Project, format) };
        FileMenuOpen = false;
        window.Focus(SheetFocus);
        cx.Notify();
    }

    public void CloseExport(Context<EditorView> cx)
    {
        if (Export is null)
        {
            return;
        }
        Export.Cancellation?.Cancel();
        Export = null;
        cx.Notify();
    }

    /// <summary>Starts rendering on the background executor; progress and the result come back through the foreground.</summary>
    public Task<ExportResult>? StartExport(Context<EditorView> cx)
    {
        if (Export is not { Running: false } sheet)
        {
            return null;
        }
        Project project = Project;
        (int width, int height) = ExportSize(project.Canvas, sheet.ShortSide);
        var settings = new ExportSettings(sheet.OutputPath, sheet.Format, width, height, project.FrameRate);
        Dictionary<(string, int), AlphaMask?> masks = Exporter.PrepareTextMasks(project, height, Media.Text);
        var cancellation = new CancellationTokenSource();
        sheet.Cancellation = cancellation;
        sheet.Result = null;
        sheet.Progress = new ExportProgress(0, Exporter.FrameCount(project, project.FrameRate));
        WeakEntity<EditorView> weak = cx.WeakEntity;
        App app = cx.App;
        Gpui.Scheduler.ForegroundExecutor foreground = app.ForegroundExecutor;
        int pending = 0;
        Task<ExportResult> task = app.BackgroundExecutor.Spawn(async () =>
        {
            ExportResult result = await Exporter.RunAsync(project, settings, masks, progress =>
            {
                // Coalesce progress updates: at most one waiting on the foreground at a time.
                if (Interlocked.Exchange(ref pending, 1) == 0)
                {
                    foreground.Post(_ =>
                    {
                        Volatile.Write(ref pending, 0);
                        weak.Update(app, (v, c) =>
                        {
                            if (v.Export == sheet && sheet.Result is null)
                            {
                                sheet.Progress = progress;
                                c.Notify();
                            }
                        });
                    }, null);
                }
            }, cancellation.Token, app.BackgroundExecutor).ConfigureAwait(false);
            foreground.Post(_ => weak.Update(app, (v, c) =>
            {
                sheet.Result = result;
                sheet.Progress = new ExportProgress(result.Frames, Math.Max(result.Frames, sheet.Progress?.TotalFrames ?? 0));
                sheet.Cancellation = null;
                v.Status = result.Succeeded ? $"Exported {Path.GetFileName(result.OutputPath)}" : result.Error;
                c.Notify();
            }), null);
            return result;
        });
        sheet.Task = task;
        cx.Notify();
        return task;
    }

    private IIntoElement RenderExportSheet(Window window, Context<EditorView> cx, Theme theme, ExportSheet sheet)
    {
        bool win = theme.IsWindows;
        (int width, int height) = ExportSize(Project.Canvas, sheet.ShortSide);
        int frames = Exporter.FrameCount(Project, Project.FrameRate);
        bool ffmpeg = Ffmpeg.IsAvailable;
        bool locked = sheet.Running;
        ControlState lockedState = locked ? ControlState.Disabled : ControlState.Normal;
        Div body = Div()
            .Flex()
            .FlexCol()
            .Gap(Px(win ? 16 : 14))
            .Child(Div().Flex().FlexCol().Gap(Px(win ? 4 : 2))
                .Child(Div().TextSize(Px(win ? theme.Metrics.SubtitleText : theme.Metrics.HeadlineText)).FontWeight(FontWeight.Semibold).Child("Export"))
                .Child(Div().TextSize(Px(win ? theme.Metrics.BodyText : 12)).TextColor(theme.SecondaryText)
                    .Child($"{DocumentName} · {Timecode.Format(Project.Duration, Project.FrameRate)} · {frames} frames at {Project.FrameRate:0} fps")))
            .Child(SheetRow(theme, "Format", Controls.Segmented<ExportFormat>("export-format", theme,
                [new(ExportFormat.Mp4, "MP4 video", Enabled: ffmpeg), new(ExportFormat.PngSequence, "PNG sequence")], sheet.Format,
                (format, _, app) => cx.Entity.Update(app, (v, c) =>
                {
                    sheet.Format = format;
                    if (!sheet.CustomPath)
                    {
                        sheet.OutputPath = DefaultExportPath(v.Project, format);
                    }
                    c.Notify();
                }), SegmentedWidth.Fill, lockedState)))
            .Child(SheetRow(theme, "Resolution", Controls.Segmented<int>("export-size", theme, [new(720, "720p"), new(1080, "1080p")], sheet.ShortSide,
                (size, _, app) => cx.Entity.Update(app, (_, c) =>
                {
                    sheet.ShortSide = size;
                    c.Notify();
                }), SegmentedWidth.Fill, lockedState)))
            .Child(SheetRow(theme, "Save to", Div().Flex().FlexRow().ItemsCenter().Gap(Px(8))
                .Child(Div().Flex1().MinW0().TextSize(Px(win ? theme.Metrics.BodyText : 12)).TextColor(theme.SecondaryText).TextEllipsisMiddle().WhitespaceNowrap().OverflowHidden().Child(sheet.OutputPath))
                .Child(Controls.Button("export-choose", theme, "Choose…", cx.Listener<ClickEvent>((v, _, _, c) => v.ChooseExportPath(c)), state: lockedState, size: ControlSize.Small))))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText)
                .Child(ffmpeg ? $"{width} × {height}, H.264 with the audio track mixed in." : $"{width} × {height}. Install FFmpeg to export MP4 video."));

        if (sheet.Progress is { } progress)
        {
            (string text, Hsla color) = sheet.Result switch
            {
                { Succeeded: true } r => ($"Exported {r.Frames} frames to {Path.GetFileName(r.OutputPath)}", theme.Green),
                { } r => (r.Error ?? "Export failed", theme.Red),
                null => ($"Rendering frame {progress.Frame} of {progress.TotalFrames}…", theme.SecondaryText),
            };
            body = body.Child(Div().Flex().FlexCol().Gap(Px(6))
                .Child(Controls.ProgressBar(theme, progress.Fraction, state: sheet.Result is { Succeeded: false } ? ControlState.Disabled : ControlState.Normal))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(color).Truncate().Child(text)));
        }

        List<Div> buttons = [];
        if (sheet.Result is { Succeeded: true } done)
        {
            buttons.Add(Controls.Button("export-reveal", theme, "Show in Folder", cx.Listener<ClickEvent>((_, _, _, c) => c.App.RevealPath(done.OutputPath))));
            buttons.Add(Controls.Button("export-done", theme, "Done", cx.Listener<ClickEvent>((v, _, _, c) => v.CloseExport(c)), kind: ButtonKind.Primary));
        }
        else
        {
            buttons.Add(Controls.Button("export-cancel", theme, "Cancel", cx.Listener<ClickEvent>((v, _, _, c) => v.CancelExport(c))));
            buttons.Add(Controls.Button("export-start", theme, sheet.Result is null ? "Export" : "Try Again", cx.Listener<ClickEvent>((v, _, _, c) => v.StartExport(c)),
                kind: ButtonKind.Primary, state: lockedState));
        }
        if (win)
        {
            // Fluent ContentDialog order: the primary button first, the buttons sharing the footer's width.
            buttons.Reverse();
        }
        Div row = Div().Flex().FlexRow().Gap(Px(8)).When(!win, d => d.JustifyEnd());
        foreach (Div button in buttons)
        {
            row = row.Child(win ? button.Flex1() : button);
        }

        Div card = win
            ? Div()
                .WithId("export-sheet")
                .Flex()
                .FlexCol()
                .W(Px(500))
                .Rounded(Px(theme.Metrics.CardRadius))
                .Bg(theme.Popover)
                .Border1()
                .BorderColor(theme.IsDark ? Theme.FromHex(0xffffff, 0.08f) : Theme.FromHex(0x000000, 0.06f))
                .Shadow(theme.DialogShadow)
                .OverflowHidden()
                .Child(Div().P(Px(24)).Child(body))
                .Child(Div().P(Px(24)).BorderT1().BorderColor(theme.Separator).Bg(theme.WindowBackground).Child(row))
            : Div()
                .WithId("export-sheet")
                .Flex()
                .FlexCol()
                .Gap(Px(16))
                .W(Px(480))
                .P(Px(20))
                .Rounded(Px(theme.Metrics.CardRadius + 2))
                .Bg(theme.Popover)
                .Border1()
                .BorderColor(theme.Separator)
                .Shadow(theme.DialogShadow)
                .Child(body)
                .Child(row);
        return Deferred(Div()
            .WithId("export-backdrop")
            .KeyContext(Controls.SheetContext)
            .TrackFocus(SheetFocus)
            .Absolute()
            .Inset(Px(0))
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .When(win, d => d.JustifyCenter())
            .When(!win, d => d.Pt(Px(theme.Metrics.ToolbarHeight + 12)))
            .Bg(theme.Scrim)
            .Occlude()
            .FontFamily(theme.Font)
            .TextSize(Px(theme.Metrics.BodyText))
            .TextColor(theme.Text)
            .OnAction(cx.Listener<SheetConfirm>((v, _, _, c) =>
            {
                if (v.Export is { Result: { Succeeded: true } })
                {
                    v.CloseExport(c);
                }
                else
                {
                    v.StartExport(c);
                }
            }))
            .OnAction(cx.Listener<SheetCancel>((v, _, _, c) => v.CancelExport(c)))
            .Child(card)).WithPriority(2);
    }

    /// <summary>Cancels a running export, else closes the sheet.</summary>
    public void CancelExport(Context<EditorView> cx)
    {
        if (Export is { Running: true } sheet)
        {
            sheet.Cancellation?.Cancel();
        }
        else
        {
            CloseExport(cx);
        }
    }

    private static Div SheetRow(Theme theme, string label, IIntoElement control) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(12))
            .Child(Div().W(Px(theme.IsWindows ? 84 : 76)).FlexShrink0().When(!theme.IsWindows, d => d.TextRight())
                .TextSize(Px(theme.IsWindows ? theme.Metrics.BodyText : 12)).TextColor(theme.SecondaryText).Child(label))
            .Child(Div().Flex1().MinW0().Child(control));

    private void ChooseExportPath(Context<EditorView> cx)
    {
        if (Export is not { } sheet)
        {
            return;
        }
        string directory = Path.GetDirectoryName(sheet.OutputPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Task<string?> prompt = cx.App.PromptForNewPath(directory, Path.GetFileName(sheet.OutputPath));
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (await prompt is { } path)
            {
                weak.Update(acx.App, (v, c) =>
                {
                    if (v.Export == sheet)
                    {
                        sheet.OutputPath = sheet.Format == ExportFormat.Mp4 && !path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? path + ".mp4" : path;
                        sheet.CustomPath = true;
                        c.Notify();
                    }
                });
            }
        });
    }
}
