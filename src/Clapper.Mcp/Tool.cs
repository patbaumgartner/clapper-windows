using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PatBaumgartner.Clapper.Mcp;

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
/// <param name="ImagePath">PNG to show the agent along with the text.</param>
public readonly record struct ToolOutcome(string Text, bool IsError = false, string? ImagePath = null)
{
    /// <summary>The MCP content blocks of this result.</summary>
    public JsonArray ToContent()
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = Text } };
        if (ImagePath is not null)
        {
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["mimeType"] = "image/png",
                ["data"] = Convert.ToBase64String(File.ReadAllBytes(ImagePath)),
            });
        }

        return content;
    }

    public static ToolOutcome Ok(string text) => new(text);

    public static ToolOutcome Fail(string message) => new(message, IsError: true);
}

/// <summary>Argument helpers shared by every tool handler.</summary>
public static class ToolArgs
{
    public static string GetString(JsonNode? args, string name)
    {
        return GetStringOrNull(args, name) ?? throw new ToolParameterException($"Missing required argument '{name}'.");
    }

    /// <summary>A text argument. Agents often send numbers and booleans for text; those are accepted as written.</summary>
    public static string? GetStringOrNull(JsonNode? args, string name) => args?[name] switch
    {
        null => null,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value => value.ToJsonString(),
        _ => throw new ToolParameterException($"Argument '{name}' must be text."),
    };

    /// <summary>A list of texts, or null when it was not given. A single comma-separated text works too.</summary>
    public static IReadOnlyList<string>? GetStringListOrNull(JsonNode? args, string name)
    {
        if (args?[name] is not JsonArray items)
        {
            return GetStringOrNull(args, name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return items.Select(item => item is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : throw new ToolParameterException($"Argument '{name}' must be a list of texts.")).ToList();
    }

    /// <summary>A yes/no argument; accepts true and "true".</summary>
    public static bool GetFlag(JsonNode? args, string name) =>
        string.Equals(GetStringOrNull(args, name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>An argument with a fixed set of values.</summary>
    public static T GetChoice<T>(JsonNode? args, string name, T fallback) where T : struct, Enum
    {
        var text = GetStringOrNull(args, name);
        if (text is null)
        {
            return fallback;
        }

        return Enum.TryParse<T>(text, ignoreCase: true, out var choice) && Enum.IsDefined(choice)
            ? choice
            : throw new ToolParameterException($"'{name}' is one of: {string.Join(", ", Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName))}.");
    }

    public static double GetDouble(JsonNode? args, string name) =>
        GetDoubleOrNull(args, name) ?? throw new ToolParameterException($"Missing required argument '{name}'.");

    /// <summary>A number argument; accepts 12.5 and "12.5".</summary>
    public static double? GetDoubleOrNull(JsonNode? args, string name)
    {
        var text = GetStringOrNull(args, name);
        if (text is null or "null")
        {
            return null;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : throw new ToolParameterException($"Argument '{name}' must be a number.");
    }

    /// <summary>Builds the small JSON Schema object for a string property.</summary>
    public static JsonObject StringProperty(string description) => new()
    {
        ["type"] = "string",
        ["description"] = description,
    };

    public static JsonObject StringListProperty(string description) => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = "string" },
        ["description"] = description,
    };

    public static JsonObject FlagProperty(string description) => new()
    {
        ["type"] = "boolean",
        ["description"] = description,
    };

    public static JsonObject NumberProperty(string description) => new()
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
