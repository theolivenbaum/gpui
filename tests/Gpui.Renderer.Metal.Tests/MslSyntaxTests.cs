using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Gpui.Renderer.Metal.Tests;

/// <summary>
/// There is no Metal compiler on Linux or Windows, so the MSL source is checked with clang as C++17 against a
/// stand-in <c>&lt;metal_stdlib&gt;</c> (MslShim/metal_stdlib): syntax, names, member access, vector widths and
/// argument counts, everything C++ shares with MSL. Metal-specific rules (address spaces, attribute placement, argument
/// tables) are only checked when the library compiles on a Mac. Tests skip without clang.
/// </summary>
public sealed partial class MslSyntaxTests(ITestOutputHelper output)
{
    private static string ShimDirectory => Path.Combine(AppContext.BaseDirectory, "MslShim");

    [Fact]
    public void TheShadersParseAsCpp()
    {
        (int exit, string errors) = Clang(MetalShaderSource.Read());
        Assert.True(exit == 0, errors);
    }

    // Break the source by hand: a misspelled member and a narrowing vector assignment must fail.
    [Fact]
    public void TheCheckRejectsBrokenShaders()
    {
        string source = MetalShaderSource.Read();
        string broken = source.Replace("return premultiplied(shadow.color, alpha);", "return premultiplied(shadow.colour, alpha);", StringComparison.Ordinal);
        Assert.NotEqual(source, broken);
        (int exit, string errors) = Clang(broken);
        Assert.NotEqual(0, exit);
        Assert.Contains("colour", errors, StringComparison.Ordinal);

        broken = source.Replace("float2 lo = max(bounds.xy, clip.xy);", "float2 lo = max(bounds.xyz, clip.xyz);", StringComparison.Ordinal);
        Assert.NotEqual(source, broken);
        Assert.NotEqual(0, Clang(broken).Exit);
    }

    /// <summary>clang's layout of the shader's structs (its vectors follow MSL's sizes and alignments) equals the C# structs'.</summary>
    [Fact]
    public void ClangLaysTheShaderStructsOutLikeCSharp()
    {
        var checks = new StringBuilder();
        void Struct<T>(string msl, params (string Msl, string CSharp)[] fields)
        {
            checks.AppendLine($"static_assert(sizeof({msl}) == {Marshal.SizeOf<T>()}, \"sizeof({msl})\");");
            foreach ((string m, string c) in fields)
            {
                checks.AppendLine($"static_assert(offsetof({msl}, {m}) == {(int)Marshal.OffsetOf<T>(c)}, \"{msl}.{m}\");");
            }
        }
        Struct<MetalGlobals>("Globals", ("viewport", "Viewport"), ("subpixel_bgr", "SubpixelBgr"), ("depth", "Depth"),
            ("depth_scale", "DepthScale"), ("quad_count", "QuadCount"), ("pad", "Pad"));
        Struct<GpuQuad>("Quad", ("bounds", "Bounds"), ("clip", "Clip"), ("color0", "Color0"), ("color1", "Color1"), ("border_color", "BorderColor"),
            ("corner_radii", "CornerRadii"), ("border_widths", "BorderWidths"), ("bg_params", "BackgroundParams"), ("flags", "Flags"),
            ("border_color_right", "BorderColorRight"), ("border_color_bottom", "BorderColorBottom"), ("border_color_left", "BorderColorLeft"),
            ("extra", "Extra"), ("transform", "Transform"));
        Struct<GpuShadow>("Shadow", ("bounds", "Bounds"), ("clip", "Clip"), ("color", "Color"), ("shape_bounds", "ShapeBounds"),
            ("shape_radii", "ShapeRadii"), ("radii", "Radii"), ("params", "Params"), ("transform", "Transform"), ("excluded", "ExcludedBounds"));
        Struct<GpuUnderline>("Underline", ("bounds", "Bounds"), ("clip", "Clip"), ("color", "Color"), ("params", "Params"), ("transform", "Transform"));
        Struct<GpuMonoSprite>("MonoSprite", ("bounds", "Bounds"), ("clip", "Clip"), ("color", "Color"), ("tile", "Tile"),
            ("transform", "Transform"), ("translation", "Translation"));
        Struct<GpuPolySprite>("PolySprite", ("bounds", "Bounds"), ("clip", "Clip"), ("tile", "Tile"), ("radii", "Radii"), ("params", "Params"),
            ("transform", "Transform"), ("tiling", "Tiling"), ("tiling_step", "TilingStep"));
        Struct<GpuPath>("Path", ("bounds", "Bounds"), ("clip", "Clip"), ("color0", "Color0"), ("color1", "Color1"), ("bg_params", "BackgroundParams"),
            ("flags", "Flags"), ("bands", "Bands"), ("extra", "Extra"));
        Struct<MetalFilterPush>("FilterPush", ("dst_rect", "DstRect"), ("dst_size", "DstSize"), ("src_delta", "SrcDeltaX"),
            ("src_bounds", "SrcX0"), ("params", "Param0"), ("color", "Color"));
        // MSL's vector rules, as clang applies them (so the asserts above test MSL's layout, not just C++'s).
        checks.AppendLine("static_assert(sizeof(float2) == 8 && alignof(float2) == 8, \"float2\");");
        checks.AppendLine("static_assert(sizeof(float3) == 16 && alignof(float3) == 16, \"float3\");");
        checks.AppendLine("static_assert(sizeof(float4) == 16 && alignof(float4) == 16, \"float4\");");
        checks.AppendLine("static_assert(sizeof(packed_float2) == 8 && alignof(packed_float2) == 4, \"packed_float2\");");
        checks.AppendLine("struct FloatThenFloat2 { float a; float2 b; }; static_assert(offsetof(FloatThenFloat2, b) == 8, \"float2 aligns to 8\");");
        checks.AppendLine("struct FloatThenPacked { float a; packed_float2 b; }; static_assert(offsetof(FloatThenPacked, b) == 4, \"packed_float2 aligns to 4\");");
        output.WriteLine(checks.ToString());
        (int exit, string errors) = Clang(MetalShaderSource.Read() + "\n" + checks);
        Assert.True(exit == 0, errors);

        // And a wrong expectation fails.
        Assert.NotEqual(0, Clang(MetalShaderSource.Read() + "\nstatic_assert(offsetof(Globals, pad) == 20, \"pad\");").Exit);
    }

    [Fact]
    public void SlotsMatchTheShaderDefines()
    {
        string source = MetalShaderSource.Read();
        Assert.Equal(MetalSlots.Globals, Define(source, "GLOBALS_INDEX"));
        Assert.Equal(MetalSlots.Instances, Define(source, "INSTANCES_INDEX"));
        Assert.Equal(MetalSlots.GradientStops, Define(source, "GRADIENT_STOPS_INDEX"));
        Assert.Equal(MetalSlots.PathEdges, Define(source, "PATH_EDGES_INDEX"));
        Assert.Equal(MetalSlots.PathBands, Define(source, "PATH_BANDS_INDEX"));
        Assert.Equal(MetalSlots.AtlasTexture, Define(source, "ATLAS_INDEX"));
        Assert.Equal(MetalFilterSlots.Push, Define(source, "FILTER_PUSH_INDEX"));
        Assert.Equal(MetalFilterSlots.Params, Define(source, "FILTER_PARAMS_INDEX"));
        Assert.Equal(MetalFilterSlots.Source, Define(source, "FILTER_SOURCE_INDEX"));
        Assert.Equal(MetalFilterSlots.Second, Define(source, "FILTER_SECOND_INDEX"));
    }

    [Fact]
    public void EveryPipelineFunctionExists()
    {
        string source = MetalShaderSource.Read();
        string pipelines = File.ReadAllText(Path.Combine(SourceRoot(), "src", "Gpui.Renderer.Metal", "MetalPipelines.cs"));
        MatchCollection names = FunctionNames().Matches(pipelines);
        Assert.True(names.Count >= 28, $"found {names.Count} shader function names");
        foreach (Match name in names)
        {
            string fn = name.Groups[1].Value;
            string kind = fn.EndsWith("_vertex", StringComparison.Ordinal) ? "vertex" : "fragment";
            Assert.Matches(new Regex($@"\b{kind}\s+\w+\s+{fn}\s*\("), source);
        }
    }

    [GeneratedRegex(@"""(\w+_(?:vertex|fragment))""")]
    private static partial Regex FunctionNames();

    private static int Define(string source, string name)
    {
        Match m = Regex.Match(source, $@"#define\s+{name}\s+(\d+)");
        Assert.True(m.Success, name);
        return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string SourceRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Gpui.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        return dir ?? throw new InvalidOperationException("repository root not found");
    }

    private static (int Exit, string Errors) Clang(string source)
    {
        string? clang = s_clang.Value;
        Assert.SkipWhen(clang is null, "clang++ is not installed (the MSL check needs it)");
        string dir = Path.Combine(Path.GetTempPath(), "gpui-msl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "shaders.metal");
            File.WriteAllText(file, source);
            var info = new ProcessStartInfo(clang!)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            foreach (string arg in new[] { "-std=c++17", "-fsyntax-only", "-Wno-unknown-attributes", "-x", "c++", "-I", ShimDirectory, file })
            {
                info.ArgumentList.Add(arg);
            }
            using Process process = Process.Start(info)!;
            string errors = process.StandardError.ReadToEnd();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, errors);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static readonly Lazy<string?> s_clang = new(FindClang);

    /// <summary>
    /// The first clang++ on PATH that runs. macOS without the Command Line Tools (and Darling) has a /usr/bin/clang++ that
    /// only fails ("xcrun: error: …"), which must count as no clang.
    /// </summary>
    private static string? FindClang()
    {
        foreach (string name in new[] { "clang++", "clang++-18", "clang++-19", "clang++-17" })
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string path = Path.Combine(dir, name);
                if (File.Exists(path) && Runs(path))
                {
                    return path;
                }
            }
        }
        return null;
    }

    private static bool Runs(string path)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo(path, "--version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            })!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
