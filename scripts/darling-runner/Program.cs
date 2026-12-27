using System.Reflection;
using System.Runtime.Loader;

// Runs the [Fact] and [Theory] methods of an xUnit v3 test assembly by reflection, one at a time, without xUnit's runner
// (which needs SHA-256, unavailable under Darling). Supports what the GPUI test projects use: Skip/SkipWhen/SkipUnless,
// data attributes (through DataAttribute.GetData), ITestOutputHelper, class and collection fixtures, IAsyncLifetime,
// IDisposable and Assert.Skip. Usage: DarlingTestRunner <test assembly.dll> [--filter-class Name] [--filter-method Name]
if (args.Length < 1)
{
    Console.Error.WriteLine("usage: DarlingTestRunner <test assembly.dll> [--filter-class Name] [--filter-method Name]");
    return 2;
}
string assemblyPath = Path.GetFullPath(args[0]);
string? classFilter = null, methodFilter = null;
for (int i = 1; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--filter-class": classFilter = args[i + 1]; break;
        case "--filter-method": methodFilter = args[i + 1]; break;
        default: Console.Error.WriteLine($"unknown option {args[i]}"); return 2;
    }
}
string directory = Path.GetDirectoryName(assemblyPath)!;
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string candidate = Path.Combine(directory, name.Name + ".dll");
    return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
};
// Tests read fonts and references next to the test binary.
Environment.CurrentDirectory = directory;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", directory + Path.DirectorySeparatorChar);
Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
return await DarlingTestRunner.Runner.RunAsync(assembly, classFilter, methodFilter);
