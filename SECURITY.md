# Security Policy

## Scope

Clapper is a local-first application: it has **no network code**, no cloud, and no telemetry
([ADR-0003](docs/adr/0003-local-first.md)). The security-relevant surfaces are therefore:

1. **The event log and secret masking** — whether secrets can reach disk or an agent through Clapper
   ([docs/privacy.md](docs/privacy.md), `SecretMasker`).
2. **File handling** — path traversal, atomic writes, and the project store
   ([ADR-0004](docs/adr/0004-file-based-project-format.md)).
3. **The MCP server** — whether a connected agent can do anything the user did not approve
   ([ADR-0006](docs/adr/0006-mcp-server-design.md), [ADR-0007](docs/adr/0007-proposal-approval-model.md)).
4. **External process invocation** — ffmpeg/whisper argument handling (`IProcessRunner`, no shell interpolation).

## Reporting a vulnerability

**Please do not open a public issue for security vulnerabilities.**

Email the maintainer (see the contact on their GitHub profile) with:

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

| Version | Supported |
|---|---|
| 0.1.x | ✅ |
| < 0.1 | ❌ |