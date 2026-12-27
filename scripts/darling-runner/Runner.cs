using System.Collections;
using System.Diagnostics;
using System.Reflection;

namespace DarlingTestRunner;

internal static class Runner
{
    private static int s_passed, s_failed, s_skipped;
    private static readonly Dictionary<Type, object> s_collectionFixtures = [];

    public static async Task<int> RunAsync(Assembly assembly, string? classFilter, string? methodFilter)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
        }
        foreach (Type type in types.Where(t => t is { IsClass: true, IsAbstract: false } && !t.ContainsGenericParameters).OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (classFilter is not null && type.FullName != classFilter && type.Name != classFilter)
            {
                continue;
            }
            MethodInfo[] tests = [.. type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => FactAttribute(m) is not null && (methodFilter is null || m.Name == methodFilter))
                .OrderBy(m => m.MetadataToken)];
            if (tests.Length > 0)
            {
                await RunClassAsync(type, tests);
            }
        }
        foreach (object fixture in s_collectionFixtures.Values)
        {
            await DisposeAsync(fixture);
        }
        Console.WriteLine($"total: {s_passed + s_failed + s_skipped}, succeeded: {s_passed}, failed: {s_failed}, skipped: {s_skipped}");
        return s_failed == 0 ? 0 : 1;
    }

    private static Attribute? FactAttribute(MethodInfo method) =>
        method.GetCustomAttributes().FirstOrDefault(a => IsOrDerives(a.GetType(), "Xunit.FactAttribute"));

    private static bool IsOrDerives(Type? type, string fullName)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.FullName == fullName)
            {
                return true;
            }
        }
        return false;
    }

    private static async Task RunClassAsync(Type type, MethodInfo[] tests)
    {
        var classFixtures = new Dictionary<Type, object>();
        try
        {
            foreach (MethodInfo method in tests)
            {
                string name = $"{type.FullName}.{method.Name}";
                Attribute fact = FactAttribute(method)!;
                if (SkipReason(fact, type) is { } skip)
                {
                    Report(name, null, skip);
                    continue;
                }
                List<(object?[] Args, string? Skip, string Label)> rows = [];
                if (IsOrDerives(fact.GetType(), "Xunit.TheoryAttribute"))
                {
                    try
                    {
                        await CollectRowsAsync(method, rows);
                    }
                    catch (Exception e)
                    {
                        Report(name, Unwrap(e), null);
                        continue;
                    }
                }
                else
                {
                    rows.Add(([], null, ""));
                }
                foreach ((object?[] args, string? rowSkip, string label) in rows)
                {
                    string display = label.Length == 0 ? name : $"{name}({label})";
                    if (rowSkip is not null)
                    {
                        Report(display, null, rowSkip);
                        continue;
                    }
                    Exception? failure = null;
                    string? dynamicSkip = null;
                    try
                    {
                        await RunOneAsync(type, method, args, classFixtures);
                    }
                    catch (Exception e)
                    {
                        Exception inner = Unwrap(e);
                        if (inner.GetType().FullName == "Xunit.Sdk.SkipException" || inner.Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal))
                        {
                            dynamicSkip = inner.Message.Replace("$XunitDynamicSkip$", "", StringComparison.Ordinal);
                        }
                        else
                        {
                            failure = inner;
                        }
                    }
                    Report(display, failure, dynamicSkip);
                }
            }
        }
        finally
        {
            foreach (object fixture in classFixtures.Values)
            {
                await DisposeAsync(fixture);
            }
        }
    }

    private static string? SkipReason(Attribute fact, Type testClass)
    {
        Type attributeType = fact.GetType();
        string? skip = attributeType.GetProperty("Skip")?.GetValue(fact) as string;
        if (skip is null)
        {
            return null;
        }
        // xUnit v3: Skip applies only when SkipWhen is true or SkipUnless is false, if either is set.
        Type skipType = attributeType.GetProperty("SkipType")?.GetValue(fact) as Type ?? testClass;
        if (attributeType.GetProperty("SkipWhen")?.GetValue(fact) is string when)
        {
            return StaticBool(skipType, when) ? skip : null;
        }
        if (attributeType.GetProperty("SkipUnless")?.GetValue(fact) is string unless)
        {
            return StaticBool(skipType, unless) ? null : skip;
        }
        return skip;
    }

    private static bool StaticBool(Type type, string member) =>
        type.GetProperty(member, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is true;

    private static async Task CollectRowsAsync(MethodInfo method, List<(object?[] Args, string? Skip, string Label)> rows)
    {
        foreach (Attribute data in method.GetCustomAttributes().Where(a => IsOrDerives(a.GetType(), "Xunit.v3.DataAttribute")))
        {
            // GetData(MethodInfo testMethod, DisposalTracker disposalTracker)
            MethodInfo getData = data.GetType().GetMethods().First(m => m.Name == "GetData" && m.GetParameters() is [{ } first, _] && first.ParameterType == typeof(MethodInfo));
            object tracker = Activator.CreateInstance(getData.GetParameters()[1].ParameterType)!;
            object valueTask = getData.Invoke(data, [method, tracker])!;
            object task = valueTask.GetType().GetMethod("AsTask")!.Invoke(valueTask, null)!;
            await (Task)task;
            var collection = (IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
            string? attributeSkip = data.GetType().GetProperty("Skip")?.GetValue(data) as string;
            foreach (object row in collection)
            {
                Type rowType = row.GetType();
                MethodInfo rowData = rowType.GetMethod("GetData") ?? rowType.GetInterfaces().Select(i => i.GetMethod("GetData")).First(m => m is not null)!;
                var values = (object?[])rowData.Invoke(row, null)!;
                string? rowSkip = rowType.GetProperty("Skip")?.GetValue(row) as string ?? attributeSkip;
                rows.Add((values, rowSkip, string.Join(", ", values.Select(Format))));
            }
        }
    }

    private static string Format(object? value) => value switch
    {
        null => "null",
        string s => $"\"{(s.Length > 40 ? s[..40] + "…" : s)}\"",
        Array a => $"[{a.Length}]",
        _ => value.ToString() ?? "",
    };

    private static async Task RunOneAsync(Type type, MethodInfo method, object?[] args, Dictionary<Type, object> classFixtures)
    {
        object? instance = null;
        if (!method.IsStatic)
        {
            instance = await CreateAsync(type, classFixtures);
        }
        try
        {
            if (instance is not null && type.GetInterface("Xunit.IAsyncLifetime") is { } lifetime)
            {
                await AwaitAsync(lifetime.GetMethod("InitializeAsync")!.Invoke(instance, null));
            }
            MethodInfo target = method;
            if (method.ContainsGenericParameters)
            {
                target = method.MakeGenericMethod([.. method.GetGenericArguments().Select(g => InferGeneric(method, g, args))]);
            }
            await AwaitAsync(target.Invoke(instance, ConvertArguments(target, args)));
        }
        finally
        {
            if (instance is not null)
            {
                await DisposeAsync(instance);
            }
        }
    }

    private static Type InferGeneric(MethodInfo method, Type parameter, object?[] args)
    {
        ParameterInfo[] parameters = method.GetParameters();
        for (int i = 0; i < parameters.Length && i < args.Length; i++)
        {
            if (parameters[i].ParameterType == parameter && args[i] is not null)
            {
                return args[i]!.GetType();
            }
        }
        return typeof(object);
    }

    private static object?[] ConvertArguments(MethodInfo method, object?[] args)
    {
        ParameterInfo[] parameters = method.GetParameters();
        var result = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            Type target = parameters[i].ParameterType;
            if (i == parameters.Length - 1 && parameters[i].IsDefined(typeof(ParamArrayAttribute)) && !(args.Length == parameters.Length && (args[i] is null || target.IsInstanceOfType(args[i]))))
            {
                Type element = target.GetElementType()!;
                int count = Math.Max(0, args.Length - i);
                var rest = Array.CreateInstance(element, count);
                for (int j = 0; j < count; j++)
                {
                    rest.SetValue(Convert(args[i + j], element), j);
                }
                result[i] = rest;
            }
            else if (i < args.Length)
            {
                result[i] = Convert(args[i], target);
            }
            else
            {
                result[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
            }
        }
        return result;
    }

    private static object? Convert(object? value, Type target)
    {
        if (value is null || target.IsInstanceOfType(value))
        {
            return value;
        }
        Type underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (underlying.IsEnum)
        {
            return value is string s ? Enum.Parse(underlying, s) : Enum.ToObject(underlying, value);
        }
        if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(underlying))
        {
            return System.Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture);
        }
        // Implicit conversion operators (e.g. Pixels from float).
        MethodInfo? op = underlying.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name is "op_Implicit" or "op_Explicit" && m.ReturnType == underlying && m.GetParameters() is [{ } p] && p.ParameterType.IsInstanceOfType(value));
        return op is not null ? op.Invoke(null, [value]) : value;
    }

    private static async Task<object> CreateAsync(Type type, Dictionary<Type, object> classFixtures)
    {
        ConstructorInfo constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var arguments = new List<object?>();
        foreach (ParameterInfo parameter in constructor.GetParameters())
        {
            Type p = parameter.ParameterType;
            if (p.FullName == "Xunit.ITestOutputHelper")
            {
                arguments.Add(OutputHelper.Create(p));
            }
            else if (type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition().FullName == "Xunit.IClassFixture`1" && i.GetGenericArguments()[0] == p))
            {
                if (!classFixtures.TryGetValue(p, out object? fixture))
                {
                    fixture = await CreateFixtureAsync(p);
                    classFixtures[p] = fixture;
                }
                arguments.Add(fixture);
            }
            else
            {
                // Collection fixtures (ICollectionFixture<T> on the collection definition), shared by the whole run.
                if (!s_collectionFixtures.TryGetValue(p, out object? fixture))
                {
                    fixture = await CreateFixtureAsync(p);
                    s_collectionFixtures[p] = fixture;
                }
                arguments.Add(fixture);
            }
        }
        return constructor.Invoke([.. arguments]);
    }

    private static async Task<object> CreateFixtureAsync(Type type)
    {
        ConstructorInfo constructor = type.GetConstructors().OrderBy(c => c.GetParameters().Length).First();
        object fixture = constructor.Invoke([.. constructor.GetParameters().Select(p => p.ParameterType.FullName is "Xunit.Sdk.IMessageSink" or "Xunit.ITestOutputHelper" ? OutputHelper.Create(p.ParameterType) : null)]);
        if (type.GetInterface("Xunit.IAsyncLifetime") is { } lifetime)
        {
            await AwaitAsync(lifetime.GetMethod("InitializeAsync")!.Invoke(fixture, null));
        }
        return fixture;
    }

    private static async Task DisposeAsync(object instance)
    {
        if (instance is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else if (instance is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private static async Task AwaitAsync(object? result)
    {
        switch (result)
        {
            case Task task:
                await task;
                break;
            case ValueTask valueTask:
                await valueTask;
                break;
            case not null when result.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(ValueTask<>):
                await (Task)t.GetMethod("AsTask")!.Invoke(result, null)!;
                break;
        }
    }

    private static Exception Unwrap(Exception e)
    {
        while (e is TargetInvocationException { InnerException: { } inner })
        {
            e = inner;
        }
        return e;
    }

    private static readonly Stopwatch s_clock = Stopwatch.StartNew();

    private static void Report(string name, Exception? failure, string? skip)
    {
        if (skip is not null)
        {
            s_skipped++;
            Console.WriteLine($"skipped {name}: {skip}");
        }
        else if (failure is not null)
        {
            s_failed++;
            Console.WriteLine($"failed {name}: {failure.GetType().FullName}: {failure.Message}");
            Console.WriteLine(failure.StackTrace);
        }
        else
        {
            s_passed++;
            Console.WriteLine($"passed {name} [{s_clock.Elapsed.TotalSeconds:F1}s]");
        }
    }
}

/// <summary>An <c>ITestOutputHelper</c> that writes to the console.</summary>
public class OutputHelper : DispatchProxy
{
    private readonly System.Text.StringBuilder _output = new();

    public static object Create(Type interfaceType) => DispatchProxy.Create(interfaceType, typeof(OutputHelper));

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        args ??= [];
        string text = targetMethod?.Name switch
        {
            "get_Output" => "",
            "Write" or "WriteLine" or "OnMessage" when args.Length > 1 && args[0] is string format && args[1] is object?[] values => string.Format(System.Globalization.CultureInfo.InvariantCulture, format, values),
            "Write" or "WriteLine" or "OnMessage" when args.Length > 0 => args[0]?.ToString() ?? "",
            _ => "",
        };
        if (targetMethod?.Name == "get_Output")
        {
            return _output.ToString();
        }
        if (targetMethod?.Name == "WriteLine")
        {
            text += Environment.NewLine;
        }
        _output.Append(text);
        Console.Write("    " + text);
        return targetMethod?.ReturnType == typeof(bool) ? true : null;
    }
}
