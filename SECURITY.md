# Security Policy

## Scope

Clapper is a local-first application: it has no cloud and no telemetry
([ADR-0003](docs/adr/0003-local-first.md)). The security-relevant surfaces are therefore:

1. **The event log and secret masking** — whether secrets can reach disk or an agent through Clapper
   ([docs/privacy.md](docs/privacy.md), `SecretMasker`).
2. **File handling** — path traversal, atomic writes, and the project store
   ([ADR-0004](docs/adr/0004-file-based-project-format.md)). Ids and output paths can come from an agent and are checked.
3. **The MCP server** — whether a connected agent can do anything the user did not approve
   ([ADR-0006](docs/adr/0006-mcp-server-design.md), [ADR-0007](docs/adr/0007-proposal-approval-model.md)).
4. **Downloads** — `clapper setup`, the app and the installer fetch ffmpeg, whisper.cpp and a model when asked, over HTTPS and only with the
   SHA-256 in `ToolDownload` ([ADR-0018](docs/adr/0018-setup-and-installer.md)). This is the only network code.
5. **External process invocation** — ffmpeg/whisper argument handling (`IProcessRunner`, no shell interpolation).

## Reporting a vulnerability

**Please do not open a public issue for security vulnerabilities.**

[Report it privately on GitHub](https://github.com/patbaumgartner/clapper-windows/security/advisories/new), or write to
Patrick Baumgartner at [contact@patbaumgartner.com](mailto:contact@patbaumgartner.com), with:

- A description of the vulnerability and its impact.
- Steps to reproduce, including any relevant files from a Clapper project (redact private content).
- Any suggested fix, if you have one.

You will receive a response as early as possible. We will coordinate a fix and disclosure timeline with you, and
we will credit you in the release notes unless you prefer to stay anonymous.

## What we will not accept

- Reports about data leaving the machine via *your* chosen cloud AI agent — that agent's privacy model is yours
  to manage; Clapper adds no network calls.
- Findings that require an attacker to already have full control of the user's machine (at that point, they can
  read the recordings directly).

## Supported versions

Fixes go into the latest release. Older ones are not maintained while Clapper is below 1.0.

## Check a download

Every release has a `SHA256SUMS.txt` and a build attestation:

```
gh attestation verify <file> -R patbaumgartner/clapper-windows
```
