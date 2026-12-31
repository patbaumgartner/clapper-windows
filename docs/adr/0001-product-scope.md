# ADR-0001: Product scope — a free, open-source screen recorder for Windows

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

[Wrap](https://thatsawrap.video) is a macOS app that records coding tutorials, keeps an event log of
what happened during the recording, and lets the user's own AI agent propose edits. It is closed-source,
macOS-only (macOS 26, Apple silicon), and paid ($99/year-ish licensing with a "Made with Wrap" mark on free exports).

Windows developers who teach on screen have no equivalent. The goal of this project is to bring the same workflow
to Windows.

## Decision

1. **Windows-first.** Windows 10/11 on x64 and ARM64 is the target platform. The core stays platform-independent so the domain
   logic is testable everywhere, but no effort is spent making the *app* run on macOS/Linux.
2. **Free and open source, full stop.** No subscriptions, no license keys, no watermarks, no "free tier with a mark".
   Everything commercial tools charge for is simply free here. This is a feature, not a compromise: it removes an entire class
   of product decisions (pricing, licensing checks, update paywalls).
3. **No website, no sales channels, no account system.** The README and docs are the product surface. GitHub is the
   home. Users never register anything.
4. **Independent implementation.** Clapper does not share code with closed-source tools. It reimplements the
   workflow from public descriptions, then builds on top with open-source principles (Apache-2.0 license).

## Consequences

- Positive: zero friction to try; no legal or payment surface to maintain; community can fork without strings.
- Positive: "free" forces the product to win on usefulness, not on locking features.
- Negative: no revenue to fund full-time work — the project depends on contributors and AI-assisted development.
- Negative: the name "Wrap" is trademark-adjacent; hence the new name "Clapper" (the clapperboard).
