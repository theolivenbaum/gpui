using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Gpui;

/// <summary>
/// How to build one action type by name (Rust's <c>MacroActionData</c>, which <c>#[derive(Action)]</c> generates):
/// <paramref name="Build"/> gets the keymap's JSON parameters, <c>{}</c> when there are none, and throws when they
/// don't fit.
/// </summary>
public sealed record ActionRegistration(string Name, Type ActionType, Func<JsonElement, IAction> Build)
{
    /// <summary>Old names that still build this action (Rust's <c>deprecated_aliases</c>).</summary>
    public IReadOnlyList<string> DeprecatedAliases { get; init; } = [];

    public string? DeprecationMessage { get; init; }

    public string? Documentation { get; init; }

    /// <summary>
    /// Builds the JSON schema of the action's parameters (Rust's <c>action_json_schema</c>), or null for actions without
    /// parameters or JSON input (Rust returns <c>None</c> for unit structs and <c>no_json</c>). Called on every request,
    /// so each caller gets nodes of its own.
    /// </summary>
    public Func<JsonNode>? JsonSchema { get; init; }
}

/// <summary>Why <see cref="App.BuildAction"/> failed (Rust's <c>ActionBuildError</c>).</summary>
public sealed class ActionBuildException : Exception
{
    private ActionBuildException(string name, string message, Exception? inner) : base(message, inner) => ActionName = name;

    /// <summary>The name that was asked for.</summary>
    public string ActionName { get; }

    /// <summary>No action is registered under the name (Rust's <c>ActionBuildError::NotFound</c>).</summary>
    public bool IsNotFound => InnerException is null;

    internal static ActionBuildException NotFound(string name) => new(name, $"Didn't find an action named \"{name}\"", null);

    internal static ActionBuildException BuildError(string name, Exception error) =>
        new(name, $"Error while building action \"{name}\": {error.Message}", error);
}

/// <summary>
/// The actions that can be built by name, e.g. from a keymap file (Rust's <c>ActionRegistry</c>). Rust collects them
/// at link time from <c>#[derive(Action)]</c>/<c>actions!</c> (the <c>inventory</c> crate); the port has no derive
/// macros or reflection, so register them once per process, e.g. in a <c>[ModuleInitializer]</c>, before creating
/// the <see cref="App"/>, which takes a snapshot like Rust's <c>load_actions</c>.
/// </summary>
public static class ActionRegistry
{
    private static readonly List<ActionRegistration> s_registrations = [];
    private static readonly Lock s_lock = new();

    // Keymaps always pass an object ({} without parameters), so the root isn't nullable, as in schemars.
    private static readonly JsonSchemaExporterOptions s_schemaOptions = new() { TreatNullObliviousAsNonNullable = true };

    /// <summary>Registers an action type. Names and aliases must be unique, as in Rust.</summary>
    public static void Register(ActionRegistration registration)
    {
        lock (s_lock)
        {
            foreach (ActionRegistration existing in s_registrations)
            {
                if (existing.Name == registration.Name || existing.DeprecatedAliases.Contains(registration.Name))
                {
                    throw new InvalidOperationException($"Action with name `{registration.Name}` already registered.");
                }
                foreach (string alias in registration.DeprecatedAliases)
                {
                    if (existing.Name == alias || existing.DeprecatedAliases.Contains(alias))
                    {
                        throw new InvalidOperationException($"Action with name `{alias}` already registered. `{alias}` is a deprecated alias of `{registration.Name}`.");
                    }
                }
            }
            s_registrations.Add(registration);
        }
    }

    /// <summary>Registers an action without parameters under its <see cref="IAction.Name"/> (Rust's <c>actions!</c>).</summary>
    public static void Register<TAction>() where TAction : IAction, new()
    {
        TAction prototype = new();
        Register(new ActionRegistration(prototype.Name, typeof(TAction), _ => new TAction()));
    }

    /// <summary>
    /// Registers an action whose parameters are read with <paramref name="typeInfo"/> (from a source-generated
    /// <see cref="System.Text.Json.Serialization.JsonSerializerContext"/>, so it works trimmed and AOT) and whose JSON
    /// schema is exported from it (<see cref="JsonSchemaExporter"/>): the port's <c>#[derive(Action, Deserialize, JsonSchema)]</c>.
    /// </summary>
    public static void Register<TAction>(string name, JsonTypeInfo<TAction> typeInfo, IReadOnlyList<string>? deprecatedAliases = null,
        string? documentation = null, string? deprecationMessage = null) where TAction : IAction =>
        Register(new ActionRegistration(name, typeof(TAction),
            data => data.Deserialize(typeInfo) ?? throw new JsonException($"null is not a valid \"{name}\""))
        {
            DeprecatedAliases = deprecatedAliases ?? [],
            Documentation = documentation,
            DeprecationMessage = deprecationMessage,
            JsonSchema = () => JsonSchemaExporter.GetJsonSchemaAsNode(typeInfo, s_schemaOptions),
        });

    /// <summary>Registers an action built from its JSON parameters under <paramref name="name"/>.</summary>
    public static void Register<TAction>(string name, Func<JsonElement, TAction> build) where TAction : IAction =>
        Register(new ActionRegistration(name, typeof(TAction), data => build(data)));

    /// <summary>Whether an action is registered under <paramref name="name"/>.</summary>
    public static bool IsRegistered(string name)
    {
        lock (s_lock)
        {
            return s_registrations.Exists(r => r.Name == name || r.DeprecatedAliases.Contains(name));
        }
    }

    internal static ActionRegistration[] Snapshot()
    {
        lock (s_lock)
        {
            return [.. s_registrations];
        }
    }
}

/// <summary>An app's snapshot of <see cref="ActionRegistry"/>.</summary>
internal sealed class LoadedActions
{
    private static readonly JsonElement s_emptyObject = JsonElement.Parse("{}");

    private readonly Dictionary<string, ActionRegistration> _byName = [];
    private readonly Dictionary<string, string> _deprecatedAliases = [];
    private readonly List<string> _allNames = [];
    private readonly Dictionary<Type, string> _namesByType = [];
    private readonly Dictionary<string, string> _documentation = [];
    private readonly Dictionary<string, string> _deprecationMessages = [];

    public LoadedActions()
    {
        // Same order as Rust's insert_action: aliases are listed before the name.
        foreach (ActionRegistration registration in ActionRegistry.Snapshot())
        {
            _byName[registration.Name] = registration;
            foreach (string alias in registration.DeprecatedAliases)
            {
                _byName[alias] = registration;
                _deprecatedAliases[alias] = registration.Name;
                _allNames.Add(alias);
            }
            _allNames.Add(registration.Name);
            _namesByType[registration.ActionType] = registration.Name;
            if (registration.DeprecationMessage is { } message)
            {
                _deprecationMessages[registration.Name] = message;
            }
            if (registration.Documentation is { } documentation)
            {
                _documentation[registration.Name] = documentation;
            }
        }
    }

    public IReadOnlyDictionary<string, string> Documentation => _documentation;

    public IReadOnlyDictionary<string, string> DeprecationMessages => _deprecationMessages;

    /// <summary>Every name with its schema, in <see cref="AllNames"/> order (Rust's <c>action_schemas</c>).</summary>
    public List<(string Name, JsonNode? Schema)> Schemas()
    {
        var schemas = new List<(string, JsonNode?)>(_allNames.Count);
        foreach (string name in _allNames)
        {
            schemas.Add((name, _byName[name].JsonSchema?.Invoke()));
        }
        return schemas;
    }

    /// <summary>Rust's <c>action_schema_by_name</c>: false when no action has the name, else its schema or null.</summary>
    public bool TryGetSchema(string name, out JsonNode? schema)
    {
        if (!_byName.TryGetValue(name, out ActionRegistration? registration))
        {
            schema = null;
            return false;
        }
        schema = registration.JsonSchema?.Invoke();
        return true;
    }

    /// <summary>The action of <paramref name="type"/> built with no parameters, or null when unregistered or it needs some.</summary>
    public IAction? TryBuildType(Type type)
    {
        if (!_namesByType.TryGetValue(type, out string? name))
        {
            return null;
        }
        try
        {
            return Build(name, null);
        }
        catch (ActionBuildException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> AllNames => _allNames;

    public IReadOnlyDictionary<string, string> DeprecatedAliases => _deprecatedAliases;

    public IAction Build(string name, JsonElement? data)
    {
        if (!_byName.TryGetValue(name, out ActionRegistration? registration))
        {
            throw ActionBuildException.NotFound(name);
        }
        try
        {
            return registration.Build(data ?? s_emptyObject);
        }
        catch (Exception e) when (e is not ActionBuildException)
        {
            throw ActionBuildException.BuildError(name, e);
        }
    }
}
