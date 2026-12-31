# ADR-0001: Product scope — a free, open-source screen recorder for Windows

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

People who teach on screen record, then spend hours cutting. A recorder that also keeps a log of what happened can suggest
those edits with a reason, and the user's own AI agent can help. On Windows there is no free and open tool that does this.

## Decision

1. **Windows-first.** Windows 10/11 on x64 and ARM64 is the target platform. The core stays platform-independent so the domain
   logic is testable everywhere, but no effort is spent making the *app* run on macOS/Linux.
2. **Free and open source, full stop.** No subscriptions, no license keys, no watermarks, no "free tier with a mark".
   Everything commercial tools charge for is simply free here. This is a feature, not a compromise: it removes an entire class
   of product decisions (pricing, licensing checks, update paywalls).
3. **No website, no sales channels, no account system.** The README and docs are the product surface. GitHub is the
   home. Users never register anything.
4. **Open source** under Apache-2.0, built in the open.

## Consequences

- Positive: zero friction to try; no legal or payment surface to maintain; community can fork without strings.
- Positive: "free" forces the product to win on usefulness, not on locking features.
- Negative: no revenue to fund full-time work — the project depends on contributors and AI-assisted development.
