using System.Text.Json.Nodes;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Mcp.Tests;

public class McpServerTests : IDisposable
{
    private readonly string _root;
    private readonly ProjectStore _store;
    private readonly McpServer _server;

    public McpServerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "clapper-mcp-tests-" + Guid.NewGuid().ToString("N"));
        _store = new ProjectStore(_root);
        _server = new McpServer(_store, new FfmpegExporter(new ProcessRunner()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    // ---------------------------------------------------------------- helpers

    private JsonObject Call(string method, JsonObject? parameters = null)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method };
        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        var response = _server.HandleLine(request.ToJsonString());
        Assert.NotNull(response);
        return JsonNode.Parse(response!)!.AsObject();
    }

    private static JsonObject Args(params (string Name, string Value)[] pairs)
    {
        var obj = new JsonObject();
        foreach (var (name, value) in pairs)
        {
            obj[name] = value;
        }

        return obj;
    }

    private static JsonObject NumberArgs(params (string Name, double Value)[] pairs)
    {
        var obj = new JsonObject();
        foreach (var (name, value) in pairs)
        {
            obj[name] = value;
        }

        return obj;
    }

    /// <summary>Seeds a project with a take, a word-timed transcript and an event log.</summary>
    private (Project Project, TakeMeta Take) SeedProjectWithTake()
    {
        var project = _store.CreateProject("Demo Tutorial");
        var take = _store.CreateTake(project.Id, "Take 1");
        take.DurationSeconds = 30;
        take.VideoFile = "video.mp4";
        _store.SaveTake(project.Id, take);

        var transcript = new Transcript { Language = "en-US" };
        transcript.Words.Add(new TranscriptWord { Start = 0.0, End = 0.5, Text = "So" });
        transcript.Words.Add(new TranscriptWord { Start = 0.5, End = 0.9, Text = "um," });
        transcript.Words.Add(new TranscriptWord { Start = 1.2, End = 1.8, Text = "today" });
        transcript.Words.Add(new TranscriptWord { Start = 1.8, End = 2.2, Text = "we" });
        transcript.Words.Add(new TranscriptWord { Start = 2.2, End = 2.6, Text = "build" });
        transcript.Words.Add(new TranscriptWord { Start = 6.0, End = 6.6, Text = "and" });
        transcript.Words.Add(new TranscriptWord { Start = 6.6, End = 7.0, Text = "it" });
        transcript.Words.Add(new TranscriptWord { Start = 7.0, End = 7.4, Text = "passed" });
        _store.SaveTranscript(project.Id, take.Id, transcript);

        var writer = _store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 2.8, Kind = EventKind.Command, Command = "./mvnw test", DurationMs = 3000, ExitCode = 0 });
        writer.Append(new EventRecord { T = 0.2, Kind = EventKind.Focus, App = "code", WindowTitle = "Program.cs - demo" });

        return (project, take);
    }

    // ---------------------------------------------------------------- protocol

    [Fact]
    public void Initialize_echoes_a_supported_protocol_version()
    {
        var response = Call("initialize", new JsonObject { ["protocolVersion"] = "2025-03-26" });

        var result = response["result"]!.AsObject();
        Assert.Equal("2025-03-26", result["protocolVersion"]!.GetValue<string>());
        Assert.Equal("clapper", result["serverInfo"]!["name"]!.GetValue<string>());
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.False(string.IsNullOrWhiteSpace(result["instructions"]!.GetValue<string>()));
    }

    [Fact]
    public void Initialize_falls_back_to_the_latest_version_for_unknown_clients()
    {
        var response = Call("initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" });

        var result = response["result"]!.AsObject();
        Assert.Equal(McpServer.LatestProtocolVersion, result["protocolVersion"]!.GetValue<string>());
    }

    [Fact]
    public void Notifications_get_no_response()
    {
        var response = _server.HandleLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.Null(response);
    }

    [Fact]
    public void Unknown_methods_return_method_not_found()
    {
        var response = Call("resources/list");

        var error = response["error"]!.AsObject();
        Assert.Equal(-32601, error["code"]!.GetValue<int>());
    }

    [Fact]
    public void Broken_json_returns_a_parse_error()
    {
        var response = _server.HandleLine("{not json");

        Assert.NotNull(response);
        var parsed = JsonNode.Parse(response!)!.AsObject();
        Assert.Equal(-32700, parsed["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public void Ping_answers_with_an_empty_object()
    {
        var response = Call("ping");
        Assert.NotNull(response["result"]);
    }

    // ---------------------------------------------------------------- tools

    [Fact]
    public void Tools_list_exposes_the_full_surface_with_schemas()
    {
        var response = Call("tools/list");

        var tools = response["result"]!["tools"]!.AsArray();
        var names = tools.Select(t => t!["name"]!.GetValue<string>()).ToList();

        Assert.Contains("list_projects", names);
        Assert.Contains("get_transcript", names);
        Assert.Contains("get_event_log", names);
        Assert.Contains("rough_cut", names);
        Assert.Contains("propose_cut", names);
        Assert.Contains("accept_proposal", names);
        Assert.Contains("export_video", names);
        Assert.Contains("get_frame", names);

        foreach (var tool in tools)
        {
            var obj = tool!.AsObject();
            Assert.False(string.IsNullOrWhiteSpace(obj["description"]!.GetValue<string>()), $"{obj["name"]} has no description");
            Assert.Equal("object", obj["inputSchema"]!["type"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Export_checks_the_list_of_takes_to_join()
    {
        var (project, take) = SeedProjectWithTake();

        Assert.Contains("'nope' not found", Export(new JsonArray(take.Id, "nope")));
        Assert.Contains("'../x' not found", Export(new JsonArray("../x")));
        Assert.Contains("at least one take", Export(new JsonArray()));
        Assert.Contains("listed twice", Export(new JsonArray(take.Id, take.Id)));
        Assert.Contains("list of texts", Export(new JsonArray(1)));
        Assert.Contains("not both", Export(new JsonArray(take.Id), take.Id));

        string Export(JsonArray takeIds, string? takeId = null)
        {
            var arguments = new JsonObject { ["projectId"] = project.Id, ["takeIds"] = takeIds, ["takeId"] = takeId };
            var result = Call("tools/call", new JsonObject { ["name"] = "export_video", ["arguments"] = arguments })["result"]!;
            Assert.True(result["isError"]!.GetValue<bool>());
            return result["content"]![0]!["text"]!.GetValue<string>();
        }
    }

    [SkippableFact]
    public void Export_joins_takes_in_the_order_of_the_list()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var project = _store.CreateProject("Join");
        var exporter = new FfmpegExporter(new ProcessRunner());
        var ids = new JsonArray();
        foreach (var seconds in new[] { 2, 1 })
        {
            var take = _store.CreateTake(project.Id, $"{seconds} s");
            var path = Path.Combine(_store.TakeDirectory(project.Id, take.Id), "video.mp4");
            Assert.True(new ProcessRunner().Run(ToolLocator.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", $"color=s=320x180:r=30:d={seconds}", "-pix_fmt", "yuv420p", path]).Success);
            take.ApplyVideo("video.mp4", exporter.Probe(path));
            _store.SaveTake(project.Id, take);
            ids.Insert(0, take.Id);
        }

        var output = Path.Combine(_root, "joined.mp4");
        var arguments = new JsonObject { ["projectId"] = project.Id, ["takeIds"] = ids, ["profile"] = "x", ["outputPath"] = output };
        var result = Call("tools/call", new JsonObject { ["name"] = "export_video", ["arguments"] = arguments })["result"]!;

        Assert.False(result["isError"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Contains("(3.0s)", result["content"]![0]!["text"]!.GetValue<string>());
        var chapters = new ProcessRunner().Run(ToolLocator.Ffprobe, ["-v", "error", "-show_entries", "chapter_tags=title", "-of", "csv=p=0", output]).StdOut;
        Assert.Equal(["1 s", "2 s"], chapters.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void List_projects_on_an_empty_store_is_friendly()
    {
        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "list_projects",
        });

        var result = response["result"]!.AsObject();
        Assert.False(result["isError"]!.GetValue<bool>());
        Assert.Contains("No projects yet", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Rough_cut_then_accept_then_stats_tells_a_consistent_story()
    {
        var (project, take) = SeedProjectWithTake();

        // The agent runs the rough cut.
        var roughCut = Call("tools/call", new JsonObject
        {
            ["name"] = "rough_cut",
            ["arguments"] = Args(("projectId", project.Id)),
        });
        var roughCutText = roughCut["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("proposal", roughCutText);
        Assert.False(roughCut["result"]!["isError"]!.GetValue<bool>());

        // Proposals exist and are waiting.
        var proposals = _store.ListProposals(project.Id, EditStatus.Proposed);
        Assert.NotEmpty(proposals);
        Assert.Contains(proposals, p => p.Reason.Contains("filler"));

        // The user accepts one through the agent.
        var filler = proposals.First(p => p.Reason.Contains("filler"));
        var accept = Call("tools/call", new JsonObject
        {
            ["name"] = "accept_proposal",
            ["arguments"] = Args(("projectId", project.Id), ("proposalId", filler.Id)),
        });
        Assert.False(accept["result"]!["isError"]!.GetValue<bool>());

        // The plan now contains it.
        var plan = _store.LoadPlan(project.Id);
        Assert.Contains(plan, p => p.Id == filler.Id);

        // Stats reflect the accepted cut.
        var stats = Call("tools/call", new JsonObject
        {
            ["name"] = "get_stats",
            ["arguments"] = Args(("projectId", project.Id)),
        });
        var statsJson = JsonNode.Parse(stats["result"]!["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
        Assert.Equal(1, statsJson["accepted"]!.GetValue<int>());
        Assert.True(statsJson["cutSeconds"]!.GetValue<double>() > 0);
    }

    [Fact]
    public void Propose_cut_validates_and_stores()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "propose_cut",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["start"] = 10.0,
                ["end"] = 12.5,
                ["reason"] = "dead air between two sentences",
            },
        });

        var result = response["result"]!.AsObject();
        Assert.False(result["isError"]!.GetValue<bool>());

        var proposals = _store.ListProposals(project.Id);
        var proposal = Assert.Single(proposals);
        Assert.Equal(EditKind.Cut, proposal.Kind);
        Assert.Equal(10.0, proposal.Start);
        Assert.Equal(12.5, proposal.End);
        Assert.Equal("agent", proposal.ProposedBy);
    }

    [Fact]
    public void Propose_cut_with_end_before_start_fails_as_tool_error()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "propose_cut",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["start"] = 12.0,
                ["end"] = 10.0,
                ["reason"] = "oops",
            },
        });

        var result = response["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("End must be after start", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Unknown_tools_return_a_tool_error()
    {
        var response = Call("tools/call", new JsonObject { ["name"] = "launch_missiles" });

        var result = response["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("Unknown tool", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Get_transcript_returns_word_timings()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "get_transcript",
            ["arguments"] = Args(("projectId", project.Id), ("takeId", take.Id)),
        });

        var text = response["result"]!["content"]![0]!["text"]!.GetValue<string>();
        var json = JsonNode.Parse(text)!.AsObject();
        var words = json["words"]!.AsArray();
        Assert.Equal(8, words.Count);
        Assert.Equal("um,", words[1]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Get_event_log_filters_by_kind()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "get_event_log",
            ["arguments"] = Args(("projectId", project.Id), ("kind", "command")),
        });

        var text = response["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("./mvnw test", text);
        Assert.DoesNotContain("app=code", text);
    }

    [Fact]
    public void Flag_retake_writes_marker_events()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "flag_retake",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["time"] = 5.0,
                ["phase"] = "start",
            },
        });

        Assert.False(response["result"]!["isError"]!.GetValue<bool>());
        var events = _store.LoadEvents(project.Id, take.Id);
        Assert.Contains(events, e => e.Kind == EventKind.Marker && e.Label == "retake" && e.Text == "start");
    }

    [Fact]
    public void Projects_with_multiple_takes_require_a_take_id()
    {
        var project = _store.CreateProject("Two takes");
        _store.CreateTake(project.Id, "One");
        _store.CreateTake(project.Id, "Two");

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "get_transcript",
            ["arguments"] = Args(("projectId", project.Id)),
        });

        var result = response["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("takeId", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Secrets_in_command_events_are_masked_before_they_reach_disk()
    {
        var project = _store.CreateProject("Secret demo");
        var take = _store.CreateTake(project.Id, "Take");
        _store.SaveTake(project.Id, take);

        // Fake GitHub token, assembled from fragments so push protection stays happy.
        const string fakeToken = "ghp_" + "abcdefghij1234567890abcdefghij";

        var writer = _store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 1, Kind = EventKind.Command, Command = $"deploy --token={fakeToken}" });

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "get_event_log",
            ["arguments"] = Args(("projectId", project.Id)),
        });

        var text = response["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.DoesNotContain("abcdefghij1234567890", text);
        Assert.Contains("[redacted]", text);
    }

    // ---------------------------------------------------------------- chapters, titles, events

    [Fact]
    public void Propose_chapter_creates_a_point_proposal()
    {
        // Regression: chapters are points (start == end); the range validation must not reject them.
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "propose_chapter",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["at"] = 12.0,
                ["title"] = "The build",
            },
        });

        var result = response["result"]!.AsObject();
        Assert.False(result["isError"]!.GetValue<bool>());

        var proposal = Assert.Single(_store.ListProposals(project.Id, EditStatus.Proposed));
        Assert.Equal(EditKind.Chapter, proposal.Kind);
        Assert.Equal(12.0, proposal.Start);
        Assert.Equal(12.0, proposal.End);
        Assert.Equal("The build", proposal.Text);
    }

    [Fact]
    public void Propose_title_stores_text_and_validates_the_range()
    {
        var (project, take) = SeedProjectWithTake();

        var ok = Call("tools/call", new JsonObject
        {
            ["name"] = "propose_title",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["start"] = 5.0,
                ["end"] = 9.0,
                ["text"] = "Building the API",
            },
        });
        Assert.False(ok["result"]!["isError"]!.GetValue<bool>());

        var proposal = Assert.Single(_store.ListProposals(project.Id, EditStatus.Proposed));
        Assert.Equal(EditKind.Title, proposal.Kind);
        Assert.Equal("Building the API", proposal.Text);

        var bad = Call("tools/call", new JsonObject
        {
            ["name"] = "propose_title",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["start"] = 9.0,
                ["end"] = 5.0,
                ["text"] = "Backwards",
            },
        });
        Assert.True(bad["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("End must be after start", bad["result"]!["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void An_agent_proposes_sentence_cuts_and_camera_places_but_decides_nothing()
    {
        var (project, take) = SeedProjectWithTake();
        JsonObject With(params (string, JsonNode)[] more)
        {
            var arguments = new JsonObject { ["projectId"] = project.Id, ["takeId"] = take.Id, ["reason"] = "Said twice." };
            foreach (var (name, value) in more)
            {
                arguments[name] = value;
            }

            return arguments;
        }

        var withoutCamera = CallTool("propose_camera", With(("start", 1), ("end", 5), ("place", "full")));
        Assert.Contains("without a camera", withoutCamera.ToJsonString());
        (take.CameraFile, take.SourceWidth, take.SourceHeight) = ("camera.mp4", 1920, 1080);
        _store.SaveTake(project.Id, take);

        Assert.StartsWith("1. [", CallTool("get_sentences", With())["content"]![0]!["text"]!.GetValue<string>());
        Assert.False(CallTool("propose_sentence_cuts", With(("sentences", "1")))["isError"]!.GetValue<bool>());
        Assert.False(CallTool("propose_camera", With(("start", 1), ("end", 5), ("place", "0.3,0.6"), ("size", 0.5)))["isError"]!.GetValue<bool>());
        Assert.True(CallTool("propose_camera", With(("start", 1), ("end", 5), ("place", "moon")))["isError"]!.GetValue<bool>());
        Assert.True(CallTool("propose_sentence_cuts", With(("sentences", "99")))["isError"]!.GetValue<bool>());

        var proposals = _store.ListProposals(project.Id);
        Assert.Equal([EditKind.Camera, EditKind.Cut], proposals.Select(p => p.Kind).OrderDescending());
        Assert.All(proposals, p => Assert.Equal(EditStatus.Proposed, p.Status));
        Assert.Equal(0.5, proposals.Single(p => p.Kind == EditKind.Camera).Region!.Value.Height, 0.001);

        var firstWord = _store.LoadTranscript(project.Id, take.Id)!.Words[0];
        Assert.False(CallTool("correct_transcript", With(("wrong", firstWord.Text), ("right", "Clapper")))["isError"]!.GetValue<bool>());
        Assert.False(CallTool("correct_transcript", With(("sentence", 1), ("text", "Clapper listens.")))["isError"]!.GetValue<bool>());
        Assert.Contains("Clapper listens.", CallTool("get_sentences", With())["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(firstWord.Start, _store.LoadTranscript(project.Id, take.Id)!.Words[0].Start);
        Assert.True(CallTool("correct_transcript", With(("sentence", 1)))["isError"]!.GetValue<bool>());
        Assert.True(CallTool("correct_transcript", With(("sentence", 99), ("text", "x")))["isError"]!.GetValue<bool>());
    }

    [Fact]
    public void Log_event_appends_masked_events_to_the_log()
    {
        var (project, take) = SeedProjectWithTake();

        const string fakeToken = "ghp_" + "ZYXWVUTS9876543210zyxwvuTS9876543210";
        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "log_event",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["kind"] = "command",
                ["time"] = 15.0,
                ["command"] = $"curl -H 'Authorization: Bearer {fakeToken}' https://api.example.com",
                ["exitCode"] = 0,
                ["durationMs"] = 350,
            },
        });
        Assert.False(response["result"]!["isError"]!.GetValue<bool>());

        var events = _store.LoadEvents(project.Id, take.Id);
        var logged = Assert.Single(events, e => e.T == 15.0);
        Assert.Equal(EventKind.Command, logged.Kind);
        Assert.Equal(0, logged.ExitCode);
        Assert.Equal(350, logged.DurationMs);
        Assert.DoesNotContain("ZYXWVUTS9876543210", logged.Command!);
        Assert.Contains("[redacted]", logged.Command!);
    }

    [Fact]
    public void Log_event_rejects_unknown_kinds()
    {
        var (project, take) = SeedProjectWithTake();

        var response = Call("tools/call", new JsonObject
        {
            ["name"] = "log_event",
            ["arguments"] = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["kind"] = "telepathy",
            },
        });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("Unknown event kind", response["result"]!["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Tools_list_includes_the_full_review_and_event_surface()
    {
        var response = Call("tools/list");

        var names = response["result"]!["tools"]!.AsArray()
            .Select(t => t!["name"]!.GetValue<string>()).ToList();

        Assert.Contains("propose_title", names);
        Assert.Contains("propose_chapter", names);
        Assert.Contains("log_event", names);
        Assert.Contains("flag_retake", names);
        Assert.Contains("write_handout", names);
        Assert.Equal(30, names.Count); // docs/mcp-tools.md lists every one of them
    }

    private JsonNode CallTool(string name, JsonObject arguments) =>
        Call("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments })["result"]!;

    [SkippableFact]
    public void An_agent_can_import_a_video_and_look_at_a_frame()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        Directory.CreateDirectory(_root);
        var video = Path.Combine(_root, "clip.mp4");
        new ProcessRunner().Run(ToolLocator.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:d=2", video]);
        var project = _store.CreateProject("Agent");

        var imported = CallTool("import_video", new JsonObject { ["projectId"] = project.Id, ["videoPath"] = video });
        Assert.False(imported["isError"]!.GetValue<bool>(), imported.ToJsonString());

        var frame = CallTool("get_frame", new JsonObject { ["projectId"] = project.Id, ["time"] = "0.5" }); // agents do send numbers as text
        var image = frame["content"]![1]!;
        Assert.Equal("image/png", image["mimeType"]!.GetValue<string>());
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], Convert.FromBase64String(image["data"]!.GetValue<string>())[..4]);

        var noText = CallTool("write_handout", new JsonObject { ["projectId"] = project.Id });
        Assert.True(noText["isError"]!.GetValue<bool>());
        _store.SaveTranscript(project.Id, _store.ListTakes(project.Id)[0].Id, new Transcript { Words = [new() { Start = 0, End = 1, Text = "Hello." }] });
        var handout = CallTool("write_handout", new JsonObject { ["projectId"] = project.Id })["content"]![0]!["text"]!.GetValue<string>();
        Assert.StartsWith("Handout with 1 picture(s): ", handout);
        Assert.Contains("<p>Hello.</p>", File.ReadAllText(handout[(handout.IndexOf(": ", StringComparison.Ordinal) + 2)..]));

        var tooLate = CallTool("get_frame", new JsonObject { ["projectId"] = project.Id, ["time"] = 99 });
        Assert.True(tooLate["isError"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(0.8, 0.1, 0.5, 0.2)] // sticks out on the right
    [InlineData(0.1, 0.1, 0, 0.2)]   // nothing to blur
    [InlineData(100, 200, 640, 80)]  // pixels instead of fractions
    public void A_region_outside_the_frame_is_refused_instead_of_blurring_the_wrong_place(double x, double y, double width, double height)
    {
        var (project, take) = SeedProjectWithTake();

        var result = CallTool("propose_blur", new JsonObject
        {
            ["projectId"] = project.Id, ["takeId"] = take.Id, ["start"] = 1, ["end"] = 2,
            ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height, ["reason"] = "key",
        });

        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("fractions from 0 to 1", result["content"]![0]!["text"]!.GetValue<string>());
        Assert.Empty(_store.ListProposals(project.Id));
    }

    [Fact]
    public void An_id_that_leaves_the_store_is_refused()
    {
        var result = CallTool("get_project", new JsonObject { ["projectId"] = "../../../etc" });

        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("not a valid id", result["content"]![0]!["text"]!.GetValue<string>());
    }
}
