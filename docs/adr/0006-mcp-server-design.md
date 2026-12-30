# ADR-0006: MCP over hand-rolled JSON-RPC stdio, with a proposal-only tool surface

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

The agent workflow needs a protocol. MCP is the standard (Claude Code, Codex, Cursor all speak it). The question
is whether to take the official C# SDK (`ModelContextProtocol`, still in preview versions that churn) or implement
the small slice of the protocol Clapper needs.

## Decision

1. **Hand-rolled JSON-RPC 2.0 over stdio**, newline-delimited, implementing exactly what an MCP client uses:
   `initialize` (with protocol-version negotiation across `2025-06-18`, `2025-03-26`, `2024-11-05`),
   `notifications/initialized`, `tools/list`, `tools/call`, `ping`, and graceful handling of unknown methods.
   ~300 lines, fully covered by tests, zero preview-package churn.
2. **20 tools**, read-or-propose-or-log: `list_projects`, `get_project`, `get_transcript`, `get_event_log`,
   `list_proposals`, `propose_cut`, `propose_speed_up`, `propose_zoom`, `propose_blur`, `propose_chapter`,
   `propose_title`, `accept_proposal`, `reject_proposal`, `rough_cut`, `flag_retake`, `get_stats`,
   `list_export_profiles`, `export_video`, `get_frame`, `log_event`. (`propose_title` and `log_event` were
   added in 0.2.0.)
3. **Agents propose; users dispose.** The tool surface contains no "apply this cut now" and no "delete project".
   `accept_proposal` exists because a user may explicitly instruct their agent to accept after reviewing — but the
   default path always lands proposals in the review queue. This is enforced by design, not by prompting.
4. **Tool errors are results, not protocol failures.** A bad argument comes back as `isError: true` with a
   human-readable message the agent can read and fix; only genuine protocol violations (unknown method, parse
   errors) are JSON-RPC errors.
5. **Server instructions** (`initialize` result) teach connecting agents the workflow in one paragraph.

## Consequences

- Positive: no dependency on a preview SDK's release schedule; the protocol behavior is pinned by tests
  (handshake, version fallback, error shapes).
- Positive: the proposal-only surface makes "the agent edited my video without asking" structurally impossible.
- Negative: if the MCP spec grows features Clapper wants (resources, prompts, sampling), they must be added by
  hand. Accepted — each is opt-in and can be skipped.