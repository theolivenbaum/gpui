using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Gpui.Tests;

/// <summary>JSON schemas of registered actions (Rust's <c>App::action_schemas</c>/<c>action_schema_by_name</c>, which
/// <c>#[derive(Action)]</c> fills from <c>schemars::JsonSchema</c>), plus the registry's documentation and deprecation maps.</summary>
public class ActionSchemaTests
{
    internal sealed record SelectNext(bool ReplaceNewest, int? Count = null) : IAction;

    private sealed record Unit : IAction;

    [Fact]
    public void RegisteredActionsReportTheirSchemasInNameOrder()
    {
        string prefix = "test_" + Guid.NewGuid().ToString("N");
        string select = prefix + "::SelectNext";
        string unit = prefix + "::Unit";
        string handwritten = prefix + "::Handwritten";
        ActionRegistry.Register(select, ActionSchemaJson.Default.SelectNext, deprecatedAliases: [select + "Old"],
            documentation: "Selects the next match.", deprecationMessage: null);
        ActionRegistry.Register(new ActionRegistration(unit, typeof(Unit), _ => new Unit()) { DeprecationMessage = "Use Other" });
        ActionRegistry.Register(new ActionRegistration(handwritten, typeof(Unit), _ => new Unit())
        {
            JsonSchema = () => new JsonObject { ["type"] = "string" },
        });

        var cx = new TestAppContext(0);
        List<(string Name, JsonNode? Schema)> schemas = [.. cx.App.ActionSchemas().Where(s => s.Name.StartsWith(prefix, StringComparison.Ordinal))];
        // all_names order: aliases before the name, registrations in order.
        Assert.Equal([select + "Old", select, unit, handwritten], schemas.Select(s => s.Name));

        JsonNode schema = schemas[1].Schema!;
        Assert.Equal("object", schema["type"]!.GetValue<string>());
        JsonObject properties = schema["properties"]!.AsObject();
        Assert.Equal(["replace_newest", "count"], properties.Select(p => p.Key));
        Assert.Equal("boolean", properties["replace_newest"]!["type"]!.GetValue<string>());
        Assert.Equal(JsonNode.Parse("""["integer","null"]""")!.ToJsonString(), properties["count"]!["type"]!.ToJsonString());
        // The alias builds the same action, so it has the same schema.
        Assert.Equal(schema.ToJsonString(), schemas[0].Schema!.ToJsonString());
        // Unit actions and actions without JSON have none (Rust: `no_json || is_unit_struct` → None).
        Assert.Null(schemas[2].Schema);
        Assert.Equal("""{"type":"string"}""", schemas[3].Schema!.ToJsonString());

        Assert.True(cx.App.TryGetActionSchema(select, out JsonNode? byName));
        Assert.Equal(schema.ToJsonString(), byName!.ToJsonString());
        Assert.True(cx.App.TryGetActionSchema(unit, out JsonNode? none));
        Assert.Null(none);
        Assert.False(cx.App.TryGetActionSchema(prefix + "::Missing", out _));

        // Every call builds fresh nodes, so callers can edit them.
        schema["type"] = "edited";
        Assert.True(cx.App.TryGetActionSchema(select, out JsonNode? again));
        Assert.Equal("object", again!["type"]!.GetValue<string>());

        Assert.Equal("Selects the next match.", cx.App.ActionDocumentation[select]);
        Assert.Equal("Use Other", cx.App.ActionDeprecationMessages[unit]);
        Assert.False(cx.App.ActionDocumentation.ContainsKey(unit));
    }

    [Fact]
    public void ActionsRegisteredFromTypeInfoBuildFromTheirJson()
    {
        string name = "test_" + Guid.NewGuid().ToString("N") + "::SelectNext";
        ActionRegistry.Register(name, ActionSchemaJson.Default.SelectNext);
        var cx = new TestAppContext(0);
        Assert.Equal(new SelectNext(true, 3), cx.App.BuildAction(name, JsonElement.Parse("""{"replace_newest":true,"count":3}""")));
        ActionBuildException bad = Assert.Throws<ActionBuildException>(() => cx.App.BuildAction(name, JsonElement.Parse("""{"replace_newest":"no"}""")));
        Assert.False(bad.IsNotFound);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ActionSchemaTests.SelectNext))]
internal sealed partial class ActionSchemaJson : JsonSerializerContext;
