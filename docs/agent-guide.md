# Agent guide — let your AI agent edit your videos

Clapper speaks [MCP](https://modelcontextprotocol.io). Connect the agent you already use and let it read your
transcript and event log, then propose edits. **You approve every change.**

## 1. Start the Clapper MCP server

The server speaks stdio. The simplest way is through the CLI:

```powershell
dotnet run --project src/Clapper.Cli -- mcp
```

or, if you published the CLI (`dotnet publish src/Clapper.Cli -c Release -o ./bin`):

```powershell
./bin/clapper mcp
```

Add `--root <dir>` if your projects live somewhere other than `%USERPROFILE%\Videos\Clapper`.

## 2. Connect your agent

### Claude Code

```powershell
claude mcp add clapper -- dotnet run --project <path-to-repo>/src/Clapper.Cli -- mcp
```

Or point it at a published binary:

```powershell
claude mcp add clapper -- C:\path\to\bin\clapper.exe mcp
```

Project-scoped (`.mcp.json`) or user-scoped (`--scope user`) — your choice. Then in Claude Code:

```
> Use the clapper MCP server: list my projects, run a rough cut on the newest take,
  and show me what it proposes.
```

### Codex CLI

Add to your Codex MCP config (`~/.codex/config.toml`):

```toml
[mcp_servers.clapper]
command = "C:\\path\\to\\bin\\clapper.exe"
args = ["mcp"]
```

### Cursor

Settings → MCP → add a new server:

```json
{
  "mcpServers": {
    "clapper": {
      "command": "C:\\path\\to\\bin\\clapper.exe",
      "args": ["mcp"]
    }
  }
}
```

### Any other MCP client

The server implements the parts of the MCP stdio transport clients use: `initialize` (protocol versions
2025-06-18, 2025-03-26, 2024-11-05), `tools/list`, `tools/call`, `ping`. Newline-delimited JSON-RPC 2.0 on
stdin/stdout. The `initialize` result carries an `instructions` field that tells your agent the workflow.

## 3. The tools your agent gets

Full reference: [mcp-tools.md](mcp-tools.md). The workflow tools:

| Tool | What it does |
|---|---|
| `list_projects`, `get_project` | Find the project and its takes |
| `get_transcript` | Word-timed words + segments |
| `get_event_log` | Commands with exit codes, focus, typing counts (secrets already masked) |
| `rough_cut` | Built-in first pass: fillers, pauses, dead air, restarts, build speed-ups |
| `propose_cut` / `propose_speed_up` / `propose_zoom` / `propose_blur` / `propose_chapter` | Propose one edit each |
| `list_proposals` | See what waits for review |
| `accept_proposal` / `reject_proposal` | Dispose of a proposal (only after the user agrees) |
| `flag_retake` | Mark a flagged retake start/end |
| `get_frame` | Extract a PNG frame so the agent can *see* before proposing a zoom/blur |
| `export_video` | Render the accepted plan (needs ffmpeg + a recorded take) |
| `get_stats`, `list_export_profiles` | Numbers and targets |

## 4. A prompt that works

```
Use the clapper MCP server.
1. List projects and pick the newest one.
2. Read the transcript and the event log of its take.
3. Run rough_cut.
4. For every proposal, tell me in one sentence what it does and why.
Do NOT accept anything — I will review in the app.
```

## 5. Ground rules (by design, not by asking nicely)

- **Agents can only propose.** There is no tool that applies a cut directly; `accept_proposal` is for when *you*
  told the agent to accept after reviewing. The rough cut never auto-applies unless you pass `autoApprove`.
- **The agent sees masked logs.** Secrets are redacted before they reach disk, so they never reach the agent
  through Clapper either.
- **The agent sees counts, not content.** Typing events carry character counts, never what was typed.

## Troubleshooting

| Symptom | Fix |
|---|---|
| `claude mcp add` succeeds but tools never appear | The server prints to stderr and speaks stdio — make sure nothing wraps it in a shell that eats stdin. Test with the raw session: pipe an `initialize` line into `clapper mcp` and check you get a JSON response. |
| `export_video` fails | ffmpeg must be on PATH; the error text includes ffmpeg's stderr. |
| `get_transcript` says "no transcript" | Run `clapper transcribe <project> --take <id>` first (needs whisper.cpp). |
| Agent proposes overlapping edits | Overlaps resolve deterministically (earlier wins); the proposal list shows exactly what survived. |