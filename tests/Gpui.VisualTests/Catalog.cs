namespace Gpui.VisualTests;

/// <summary>
/// Every scene of the catalog, in the order Rust renders them (port of <c>scenes.rs</c>'s <c>catalog()</c>).
/// Committed references cover a whole and a fractional scale factor (1x, 1.5x) of each scene's
/// variants; <c>GPUI_VISUAL_ALL_VARIANTS=1</c> renders every scale Rust renders (also 1.25x and 2x)
/// for local inspection (references for those are written only when updating).
/// </summary>
public static class Catalog
{
    public static IReadOnlyList<SceneSpec> Scenes { get; } =
    [
        PrimitiveScenes.QuadCorners().WithVariants(Variants.Shapes),
        PrimitiveScenes.QuadBorders().WithVariants(Variants.Shapes),
        PrimitiveScenes.SubpixelPosition().WithVariants(Variants.Shapes),
        PrimitiveScenes.Gradients().WithVariants(Variants.Shapes),
        PrimitiveScenes.Patterns().WithVariants(Variants.Shapes),
        PrimitiveScenes.Shadows(),
        PrimitiveScenes.OpacityBlend().WithVariants(Variants.Shapes),
        GeometryScenes.DrawOrder().WithVariants(Variants.Shapes),
        PrimitiveScenes.ContentMasks().WithVariants(Variants.Shapes),
        PrimitiveScenes.Paths().WithVariants(Variants.Shapes),
        GeometryScenes.PathGeometry().WithVariants(Variants.Shapes),
        PrimitiveScenes.Underlines().WithVariants(Variants.Shapes),
        PrimitiveScenes.Sprites().WithVariants(Variants.Shapes),
        PrimitiveScenes.ImageFit().WithVariants(Variants.Shapes),
        TextScenes.TextSizes(),
        TextScenes.TextContrast(),
        TextScenes.TextSubpixel(),
        TextScenes.TextBaselines(),
        TextScenes.TextShaping(),
        TextScenes.TextWrap(),
        TextScenes.TextDecorations(),
        TextScenes.TextScripts().WithCjkText(),
        CompositeScenes.KitchenSink().WithVariants(Variants.Interface),
        CompositeScenes.Layout().WithVariants(Variants.LightInterface),
        CompositeScenes.ListsScrolled().WithVariants(Variants.LightInterface),
        CompositeScenes.States().WithVariants(Variants.LightInterface),
        CompositeScenes.AnimationFrames().WithVariants(Variants.Animation),
        // Port-only (no Rust original): features added for CSS-parity consumers.
        PortExtensionScenes.PortExtensions(),
        PortExtensionScenes.PortExtensions2(),
        PortExtensionScenes.PortExtensions3(),
        PortExtensionScenes.PortExtensions4(),
        PortExtensionScenes.PortExtensions5(),
    ];

    /// <summary>The scale factors the committed references cover.</summary>
    public static readonly float[] ReferenceScales = [1f, 1.5f];

    public static bool AllVariants => Environment.GetEnvironmentVariable("GPUI_VISUAL_ALL_VARIANTS") is "1" or "true";

    /// <summary>Each scene with each variant the run covers, as xUnit theory data.</summary>
    public static TheoryData<string, float, Backdrop> Cases()
    {
        var data = new TheoryData<string, float, Backdrop>();
        foreach (SceneSpec scene in Scenes)
        {
            foreach (Variant variant in scene.Variants.Each())
            {
                if (AllVariants || ReferenceScales.Contains(variant.Scale))
                {
                    data.Add(scene.Name, variant.Scale, variant.Backdrop);
                }
            }
        }
        return data;
    }

    public static SceneSpec Find(string name) => Scenes.First(scene => scene.Name == name);
}
