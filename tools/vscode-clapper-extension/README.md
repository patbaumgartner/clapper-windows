# Clapper for VS Code

Tells [Clapper](https://github.com/patbaumgartner/clapper-windows), the local-first screen recorder, which file
and line you are looking at, so that it knows which line of code was on screen.

Off by default. No network, no telemetry, no dependencies.

## Install

Build the `.vsix` from source (needs Node.js 22 or newer), then install it:

```shell
cd tools/vscode-clapper-extension
npx --yes @vscode/vsce package
code --install-extension clapper-0.3.0.vsix
```

If you use WSL, run the last command in a **Windows** terminal. See
[VS Code connected to WSL](#vs-code-connected-to-wsl).

## Use

1. Start your recording, then run **Clapper: Start Logging** or click **Clapper** in the status bar.
2. Record. Add markers when you need them.
3. Run **Clapper: Stop Logging**, then fold the events into the take:

   ```shell
   clapper ingest <project> --take <id>
   ```

| Command | What it does |
|---|---|
| Clapper: Start Logging | Logs the active file and line in this window |
| Clapper: Stop Logging | Stops logging |
| Clapper: Add Chapter Marker | Asks for a title and marks a chapter at the moment you ran the command |
| Clapper: Mark Retake Start | Marks where a failed attempt begins |
| Clapper: Mark Retake End | Marks where it ends |

Each window is switched on and off separately. The marker commands also work while logging is off.

| Setting | Default | Meaning |
|---|---|---|
| `clapper.logOnStartup` | `false` | Start logging when VS Code starts |
| `clapper.stagingDirectory` | empty | Absolute path of the directory to write to |
| `clapper.exclude` | `**/.env*`, `**/*secret*`, `**/*.pem`, `**/*.key` | Files that are never logged |

The first two can only be set in your user settings, so a repository you open cannot turn logging on or redirect it.
A repository can set its own `clapper.exclude`, which replaces your list once you trust the workspace.

## What is logged

One line when you switch to a file, and one when the cursor settles on another line for about 400 ms:

```json
{"at":"2026-12-31T20:15:03.123Z","kind":"focus","app":"Code","file":"src/OrderService.java","line":44}
```

- The path is relative to the workspace folder. For files outside the workspace, only the file name is logged.
- Chapter titles are written exactly as you type them.

**Never logged:** file contents, selections, anything you type into a file, untitled files, output panels, and files
that match `clapper.exclude`. A pattern such as `**/*secret*` looks at the file name. To skip a folder, add
`**/folder/**`.

## Where it is written

Events are appended to `clapper-events.jsonl` in the first of these directories that applies:

1. the `clapper.stagingDirectory` setting
2. the `CLAPPER_STAGING_DIR` environment variable
3. `%LOCALAPPDATA%\Clapper\staging` on Windows, `~/.clapper/staging` elsewhere

`clapper ingest` does not read VS Code settings. If you use the setting, set `CLAPPER_STAGING_DIR` to the same
directory when you run `clapper ingest`.

If the file cannot be written, you see one warning, not one per event.

## VS Code connected to WSL

Clapper records on Windows, so the events must land on Windows too, even when your code lives in WSL. The extension
therefore declares `"extensionKind": ["ui", "workspace"]`: VS Code runs it on the Windows side whenever it is
installed there, and it writes to the Windows staging directory. It only needs the path and line of the active
editor, which are available there for WSL files as well.

`workspace` is the fallback for when the extension is installed only in WSL. It then runs inside WSL and writes to
`~/.clapper/staging` in the distribution, where Clapper on Windows does not look. If that happens, install it from a
Windows terminal.

The same applies to SSH and dev container windows.

## Develop

`npm test` runs the tests. There is nothing to install and no build step.

## License

[Apache-2.0](https://github.com/patbaumgartner/clapper-windows/blob/main/LICENSE)
