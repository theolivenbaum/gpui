using System.Diagnostics;

namespace Gpui.Renderer.D3D11.Tests;

/// <summary>
/// No DXBC compiler runs on Linux (Rust uses the Windows SDK's fxc; the renderer uses D3DCompile at run time), so
/// shaders.hlsl is checked with glslang's HLSL front end instead: every entry point must compile for its stage and
/// pass spirv-val. That catches syntax, type and semantic errors; fxc-only rules (shader model 4.1 limits) are checked
/// on Windows by the rendering tests. Skips without glslangValidator (apt install glslang-tools).
/// </summary>
public sealed class ShaderCompileTests(ITestOutputHelper output)
{
    public static TheoryData<string, string> EntryPoints()
    {
        var data = new TheoryData<string, string>();
        var seen = new HashSet<string>();
        foreach (ShaderProgram program in D3D11Shaders.Programs)
        {
            if (seen.Add(D3D11Shaders.VertexEntryPoint(program)))
            {
                data.Add(D3D11Shaders.VertexEntryPoint(program), "vert");
            }
            data.Add(D3D11Shaders.FragmentEntryPoint(program), "frag");
        }
        return data;
    }

    [Fact]
    public void EveryProgramHasBothStages()
    {
        // 8 primitive programs (the original's 8 modules, path_tile replaced by path) and 6 port-only filter passes.
        Assert.Equal(14, D3D11Shaders.Programs.Length);
        // Every primitive program has its own vertex stage; the filter passes share filter_vertex.
        Assert.Equal(8 + 1 + 14, EntryPoints().Count);
        foreach (ShaderProgram program in D3D11Shaders.Programs)
        {
            Assert.Contains($" {D3D11Shaders.VertexEntryPoint(program)}(", LayoutTests.Source);
            Assert.Contains($" {D3D11Shaders.FragmentEntryPoint(program)}(", LayoutTests.Source);
        }
        Assert.Equal("vs_4_1", D3D11Shaders.VertexProfile);
        Assert.Equal("ps_4_1", D3D11Shaders.FragmentProfile);
    }

    [Theory]
    [MemberData(nameof(EntryPoints))]
    public void EntryPointCompiles(string entryPoint, string stage)
    {
        string? glslang = FindTool("glslangValidator");
        Assert.SkipWhen(glslang is null, "glslangValidator is not installed (apt install glslang-tools)");
        string dir = Path.Combine(Path.GetTempPath(), $"gpui-d3d11-shaders-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "shaders.hlsl");
        File.WriteAllBytes(source, D3D11Shaders.Source);
        string spirv = Path.Combine(dir, $"{entryPoint}.spv");
        (int code, string log) = Run(glslang!, $"-D -V -S {stage} -e {entryPoint} -o \"{spirv}\" \"{source}\"");
        output.WriteLine(log);
        Assert.True(code == 0, $"{entryPoint} ({stage}) doesn't compile:\n{log}");
        if (FindTool("spirv-val") is { } spirvVal)
        {
            (code, log) = Run(spirvVal, $"\"{spirv}\"");
            Assert.True(code == 0, $"{entryPoint}: spirv-val failed:\n{log}");
        }
        File.Delete(spirv);
    }

    private static string? FindTool(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string candidate in (string[])[Path.Combine(dir, name), Path.Combine(dir, name + ".exe")])
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    private static (int Code, string Log) Run(string tool, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(tool, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr);
    }
}
