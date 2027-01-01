using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PatBaumgartner.Clapper.Mcp;

/// <summary>
/// Minimal JSON-RPC 2.0 message types for the MCP stdio transport
/// (newline-delimited JSON, one message per line).
/// </summary>
public static class JsonRpc
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>A parsed request or notification. Notifications have no Id.</summary>
    public sealed record Message(JsonNode? Id, string? Method, JsonNode? Params, JsonNode? Raw)
    {
        public bool IsNotification => Id is null;
    }

    public static Message? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }

        if (node is not JsonObject obj)
        {
            return null;
        }

        var id = obj["id"]?.DeepClone();
        var method = obj["method"]?.GetValue<string>();
        var pruned = obj.DeepClone();
        return new Message(id, method, pruned?["params"]?.DeepClone(), pruned);
    }

    /// <summary>Builds a successful response line.</summary>
    public static string Response(JsonNode? id, JsonNode result)
    {
        var obj = new JsonObject { ["jsonrpc"] = "2.0", ["result"] = result };
        if (id is not null)
        {
            obj["id"] = id.DeepClone();
        }

        return obj.ToJsonString(SerializerOptions);
    }

    /// <summary>Builds an error response line.</summary>
    public static string Error(JsonNode? id, int code, string message)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        };

        if (id is not null)
        {
            obj["id"] = id.DeepClone();
        }

        return obj.ToJsonString(SerializerOptions);
    }
}
