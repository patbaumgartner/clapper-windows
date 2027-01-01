# Agent guide

Clapper speaks [MCP](https://modelcontextprotocol.io). Your agent reads the transcript and the event log, looks at frames, and suggests edits.
You see them appear in the app and decide.

Use the full path of the `clapper` command line from the [latest release](https://github.com/patbaumgartner/clapper-windows/releases/latest).

## Connect

**Claude Code**

```powershell
claude mcp add clapper -- clapper mcp
```

**Codex**, in `~/.codex/config.toml`:

```toml
[mcp_servers.clapper]
command = "C:\\path\\to\\clapper.exe"
args = ["mcp"]
```

**Cursor** and others that use `mcp.json`:

```json
{
  "mcpServers": {
    "clapper": { "command": "C:\\path\\to\\clapper.exe", "args": ["mcp"] }
  }
}
```

**From WSL** you can start the Windows program directly: `claude mcp add clapper -- /mnt/c/path/to/clapper.exe mcp`. It then uses the
projects of the Windows app.

Are your projects in another folder? Add `--root <folder>` after `mcp`.

## Ask

```
Use clapper. Take the newest project, read the transcript and the event log of its take, and run rough_cut.
Then look at a frame wherever I run a command. If a key or password is visible, propose a blur over it.
Suggest three chapters. Don't accept anything, I'll review in the app.
```

```text
Find the slides in my lecture and give me a chapter for each. Then read the sentences and list
names and technical terms that were misheard; correct them once I agree.
```

A good order for an agent: `list_projects`, `get_project`, `get_sentences`, `get_event_log`, `rough_cut`, `get_frame` before each zoom or blur,
then its own suggestions. The server sends these instructions when it connects. All tools: [mcp-tools.md](mcp-tools.md).

## What an agent can and cannot do

- **It suggests, you decide.** Suggestions change nothing until they are accepted. `accept_proposal` and `autoApprove` exist for users who tell
  their agent to go ahead; Clapper cannot tell whether you did, so grant these tools in your agent only if you want that.
- **It cannot delete** projects, takes or files.
- **It sees masked logs and key counts**, never what you typed. It does see your screen in the frames it asks for.

## When something is wrong

| What you see | What to do |
|---|---|
| The tools do not show up | Run `clapper mcp` yourself. It must print one line to the error stream and wait. Check the path in the configuration |
| "ffmpeg was not found" | Run `clapper doctor` in the same environment the agent uses; its `PATH` may differ from yours |
| "has no transcript yet" | Ask the agent to call `transcribe`, or run `clapper transcribe` |
| The projects are not yours | The agent runs in WSL or as another user. Use the Windows program, or `--root` |
