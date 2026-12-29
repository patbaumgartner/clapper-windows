using System.Text.Json.Nodes;

namespace Clapper.Mcp;

/// <summary>One tool exposed to MCP clients.</summary>
/// <param name="Name">Tool name used in tools/call.</param>
/// <param name="Description">What the tool does, written for an agent to read.</param>
/// <param name="InputSchema">JSON Schema for the arguments.</param>
/// <param name="Handler">Runs the tool; returns text content for the agent.</param>
public sealed record Tool(
    string Name,
    string Description,
    JsonObject InputSchema,
    Func<JsonNode?, ToolOutcome> Handler)
{
    public JsonObject ToListEntry() => new()
    {
        ["name"] = Name,
        ["description"] = Description,
        ["inputSchema"] = InputSchema.DeepClone(),
    };
}

/// <summary>Result of running one tool.</summary>
/// <param name="Text">Text returned to the agent.</param>
/// <param name="IsError">True when the tool failed; the agent sees the text as an error.</param>
public readonly record struct ToolOutcome(string Text, bool IsError = false)
{
    public static ToolOutcome Ok(string text) => new(text);

    public static ToolOutcome Fail(string message) => new(message, IsError: true);
}

/// <summary>Argument helpers shared by every tool handler.</summary>
public static class ToolArgs
{
    public static string GetString(JsonNode? args, string name)
    {
        var value = args?[name]?.GetValue<string>();
        return value ?? throw new ToolParameterException($"Missing required argument '{name}'.");
    }

    public static string? GetStringOrNull(JsonNode? args, string name) => args?[name]?.GetValue<string>();

    public static double GetDouble(JsonNode? args, string name)
    {
        var node = args?[name];
        if (node is null)
        {
            throw new ToolParameterException($"Missing required argument '{name}'.");
        }

        return node.GetValue<double>();
    }

    public static double? GetDoubleOrNull(JsonNode? args, string name)
    {
        var node = args?[name];
        return node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null ? null : node.GetValue<double>();
    }

    public static int GetInt(JsonNode? args, string name, int fallback)
    {
        var node = args?[name];
        return node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null ? fallback : node.GetValue<int>();
    }

    /// <summary>Builds the small JSON Schema object for a string property.</summary>
    public static JsonObject StringProperty(string description, bool required = false) => new()
    {
        ["type"] = "string",
        ["description"] = description,
    };

    public static JsonObject NumberProperty(string description, bool required = false) => new()
    {
        ["type"] = "number",
        ["description"] = description,
    };

    public static JsonObject ObjectSchema(params (string Name, JsonObject Property, bool Required)[] properties)
    {
        var schema = new JsonObject { ["type"] = "object" };
        var props = new JsonObject();
        var required = new JsonArray();

        foreach (var (name, property, isRequired) in properties)
        {
            props[name] = property.DeepClone();
            if (isRequired)
            {
                required.Add(name);
            }
        }

        schema["properties"] = props;
        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }
}

/// <summary>Thrown when an argument is missing or has the wrong shape.</summary>
public sealed class ToolParameterException(string message) : Exception(message);
