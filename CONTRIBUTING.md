# Contributing to Clapper

Thanks for your interest in contributing! Clapper is an open-source, local-first screen recorder for Windows,
built substantially with coding agents — and that shapes how we work here.

## Ground rules

1. **Evidence over claims.** A change counts when a test, a build, or a rendered file counts it. PRs that change
   behavior without a test (or a clear reason one is impossible) will be asked to add one.
2. **Small, honest changes.** One concern per PR. Honest commit messages. No drive-by rewrites.
3. **The core stays platform-independent.** `Clapper.Core`, `Clapper.Mcp` and `Clapper.Cli` target plain
   `net10.0` and must keep building and passing tests on Linux, macOS and Windows. The few Windows calls that recording needs sit in
   `Clapper.Core/Recording` behind a check for the operating system. See [ADR-0009](docs/adr/0009-verification-strategy.md).
4. **Nothing applies without the user.** The proposal-and-approval model (ADR-0007) is a product promise, not an
   implementation detail. Do not add tools or flags that bypass review except the explicit `autoApprove` path.
5. **Privacy is structural.** No new network calls, no telemetry, no cloud. If a feature seems to need the
   cloud, it probably belongs in a fork, not here. See [ADR-0003](docs/adr/0003-local-first.md).

## Setup

```powershell
git clone https://github.com/patbaumgartner/clapper-windows.git
cd clapper-windows
dotnet build Clapper.slnx
dotnet test Clapper.slnx
```

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [ffmpeg](docs/getting-started.md#1-install). Without ffmpeg the tests that render
and record are skipped, and those are the ones that matter most.

The app runs on Windows only. From WSL, build and test the rest there, then copy the folder to a Windows drive and run `dotnet run --project src/Clapper.App`
with the Windows SDK. Two variables help: `CLAPPER_ROOT` points to a throw-away project folder, `CLAPPER_THEME=dark` or `light` forces a theme.

The shell hooks and the VS Code extension have their own tests:

```
bash tools/shell/tests/test-bash.sh
bash tools/shell/tests/test-zsh.sh
pwsh tools/shell/tests/test-powershell.ps1
npm test --prefix tools/vscode-clapper-extension
```

The secret masking rules exist twice, in `SecretMasker.cs` and in `tools/shell`. Change both.
The icon is drawn by [assets/icon/build.py](assets/icon/build.py); do not edit the pictures.

## Before you open a PR

- [ ] `dotnet build Clapper.slnx -c Release` — clean, **warnings are errors** (see `TreatWarningsAsErrors`).
- [ ] `dotnet test Clapper.slnx` — all green.
- [ ] New behavior has a test; fixed bugs have a regression test.
- [ ] Public types have XML doc comments where the *why* isn't obvious from the name.
- [ ] You updated the relevant doc (`docs/use-cases.md`, an ADR, or the README status table) if the change
      moves the product.
- [ ] For architecture-significant decisions, you added an ADR in `docs/adr/` (copy the format of an existing one).

## Code style

- The `.editorconfig` and the .NET analyzers (`AnalysisLevel=latest-recommended`) are the style authority.
  If a rule fights you, check whether the suppression in `.editorconfig` has a written reason before adding one.
- Namespaces start with `PatBaumgartner.Clapper`; where Windows wants an identifier, it is `com.patbaumgartner.clapper`.
- Names say what things are; functions do one thing; comments explain *why*, never *what*.
- Prefer pure functions for logic (the engines are all pure); push I/O to the edges (`ProjectStore`,
  `FfmpegExporter`, `IProcessRunner`).

## Commit and PR conventions

- Imperative mood, scoped: `core: …`, `mcp: …`, `cli: …`, `docs: …`, `app: …`, `ci: …`.
- Reference what changed and why; paste test output when you fixed a bug.
- One logical change per PR. If it needs two PRs, send two PRs.

## Releasing

1. Set `<Version>` in `Directory.Build.props` and in `tools/vscode-clapper-extension/package.json`.
2. Move the entries under *Unreleased* in the [changelog](CHANGELOG.md) to a section for the version.
3. Merge to `main` and wait for CI. It publishes the [snapshot](https://github.com/patbaumgartner/clapper-windows/releases/tag/snapshot), built exactly like a release. Try it.
4. Push the tag: `git tag v0.3.0 && git push origin v0.3.0`. The [release workflow](.github/workflows/release.yml) does the rest and stops if version or changelog do not match.

## Reporting bugs / requesting features

Use the GitHub issue templates. For bugs, include: what you ran, what happened, what you expected, and the
relevant files from `%USERPROFILE%\Videos\Clapper\projects\<project>` (they are plain files — redact anything
private first).

## License

By contributing, you agree that your contributions are licensed under the
[Apache License 2.0](LICENSE), the same license as the project.
