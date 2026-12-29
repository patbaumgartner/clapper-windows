using System.Text.Json.Nodes;
using Clapper.Core.Export;
using Clapper.Core.Storage;

namespace Clapper.Mcp;

/// <summary>
/// The Clapper MCP server: JSON-RPC 2.0 over stdio, newline-delimited.
/// Any MCP client (Claude Code, Codex, Cursor, ...) can connect and drive the whole
/// record-review-export workflow through the tools in <see cref="ClapperTools"/>.
/// </summary>
public sealed class McpServer
{
    /// <summary>Newest protocol version this server speaks.</summary>
    public const string LatestProtocolVersion = "2025-06-18";

    private static readonly IReadOnlyList<string> SupportedVersions = [LatestProtocolVersion, "2025-03-26", "2024-11-05"];

    private readonly IReadOnlyList<Tool> _tools;
    private readonly string _serverVersion;
    private string? _initializedProtocolVersion;

    public McpServer(ProjectStore store, FfmpegExporter? exporter = null, string? serverVersion = null)
    {
        _tools = ClapperTools.BuildAll(store, exporter ?? new FfmpegExporter(new Clapper.Core.Runtime.ProcessRunner()));
        _serverVersion = serverVersion ?? typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    }

    /// <summary>
    /// Handles one input line and returns the response line, or null when there is no response
    /// (notifications, blank lines, and messages that could not be parsed at all).
    /// </summary>
    public string? HandleLine(string line)
    {
        var message = JsonRpc.Parse(line);
        if (message?.Raw is null)
        {
            // Unparseable: the spec allows an error with a null id.
            return line.Trim().Length == 0 ? null : JsonRpc.Error(null, JsonRpc.ParseError, "Parse error");
        }

        if (message.Method is null)
        {
            return JsonRpc.Error(message.Id, JsonRpc.InvalidRequest, "Invalid request: missing method.");
        }

        try
        {
            return message.Method switch
            {
                "initialize" => HandleInitialize(message),
                "notifications/initialized" => null,
                "notifications/cancelled" => null,
                "ping" => JsonRpc.Response(message.Id, new JsonObject()),
                "tools/list" => HandleToolsList(message),
                "tools/call" => HandleToolsCall(message),
                "shutdown" => JsonRpc.Response(message.Id, new JsonObject()),
                _ => message.IsNotification
                    ? null
                    : JsonRpc.Error(message.Id, JsonRpc.MethodNotFound, $"Unknown method '{message.Method}'."),
            };
        }
        catch (Exception ex)
        {
            return JsonRpc.Error(message.Id, JsonRpc.InternalError, ex.Message);
        }
    }

    /// <summary>Runs the server over the given streams until end of input or cancellation.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(input);
        var utf8 = new System.Text.UTF8Encoding(false);

        await foreach (var line in ReadLinesAsync(reader, cancellationToken))
        {
            var response = HandleLine(line);
            if (response is not null)
            {
                var bytes = utf8.GetBytes(response + "\n");
                await output.WriteAsync(bytes, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
        }
    }

    private static async IAsyncEnumerable<string> ReadLinesAsync(StreamReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                yield break;
            }

            yield return line;
        }
    }

    private string HandleInitialize(JsonRpc.Message message)
    {
        var requested = message.Params?["protocolVersion"]?.GetValue<string>();
        var version = requested is not null && SupportedVersions.Contains(requested)
            ? requested
            : LatestProtocolVersion;
        _initializedProtocolVersion = version;

        var result = new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "clapper",
                ["version"] = _serverVersion,
            },
            ["instructions"] = ClapperTools.Instructions,
        };

        return JsonRpc.Response(message.Id, result);
    }

    private string HandleToolsList(JsonRpc.Message message)
    {
        var result = new JsonObject
        {
            ["tools"] = new JsonArray(_tools.Select(t => (JsonNode)t.ToListEntry()).ToArray()),
        };

        return JsonRpc.Response(message.Id, result);
    }

    private string HandleToolsCall(JsonRpc.Message message)
    {
        JsonObject result;
        try
        {
            var name = message.Params?["name"]?.GetValue<string>()
                ?? throw new ToolParameterException("tools/call requires a tool name.");

            var tool = _tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            if (tool is null)
            {
                throw new ToolParameterException($"Unknown tool '{name}'. Use tools/list to see the available tools.");
            }

            JsonNode? arguments = message.Params?["arguments"]?.DeepClone();

            ToolOutcome outcome;
            try
            {
                outcome = tool.Handler(arguments);
            }
            catch (Exception ex)
            {
                outcome = ToolOutcome.Fail($"Tool '{name}' failed: {ex.Message}");
            }

            result = new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = outcome.Text },
                },
                ["isError"] = outcome.IsError,
            };
        }
        catch (ToolParameterException ex)
        {
            // Bad arguments or an unknown tool: the MCP way to say this is an error result,
            // not a protocol failure, so the agent can read the message and fix its call.
            result = new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = ex.Message },
                },
                ["isError"] = true,
            };
        }

        return JsonRpc.Response(message.Id, result);
    }
}
