# ADR-0007: Proposal-and-approval editing — nothing changes until the user says yes

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

AI edits to someone's recording are dangerous in one specific way: a wrong cut is silent. The user finds out
three exports later. Wrap's answer — and the right one — is that every change is a proposal until approved.

## Decision

1. **Two-tier edit model.**
   - `EditProposal` (`edits/proposals/*.json`): a candidate change with kind, time range, reason, author
     (`rough-cut`, `agent`, or `user`), and status `Proposed | Accepted | Rejected`.
   - `plan.json`: the accepted edits, and the *only* input to the timeline compiler. Rendering never reads
     proposals.
2. **The rough cut proposes; it never applies.** The built-in engine and every agent tool write proposals.
   `autoApprove` exists (CLI flag, MCP argument) strictly for users who explicitly ask their agent to skip review
   — the default is always review.
3. **Every proposal carries a reason in plain language** ("restart: … is said again right after",
   `"./mvnw test" ran for 8.0s — sped up 4x instead of cut`). Review is a conversation, not a checkbox farm.
4. **Undo by name.** Rejecting or undoing sets status; `plan.json` is rewritten from proposals on every change,
   so history stays auditable and reversal is trivial.
5. **Overlaps resolve deterministically:** earlier proposals win, later ones keep only their non-overlapping
   remainder, and results are clamped to the take. The same input always yields the same plan (tested).

## Consequences

- Positive: trust. Users can let agents run wild on proposals because proposals cannot touch the video.
- Positive: the review UI (and the agent's own `list_proposals` view) has a single source of truth.
- Negative: an extra step for power users — mitigated by `--auto-approve` for trusted, repeatable workflows.