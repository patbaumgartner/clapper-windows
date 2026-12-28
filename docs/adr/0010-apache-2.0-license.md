# ADR-0010: Apache-2.0 license

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

The project is free forever (ADR-0001). The license choice decides how others may use, fork and build on it,
and how comfortable companies are with adoption.

## Decision

**Apache License 2.0.**

- Compared to MIT: it adds an **express patent grant** from contributors. For software in the video/media space
  (codecs, capture, encoding pipelines) patent peace of mind is worth the slightly longer text.
- Compatible with the project's dependencies and with permissive redistribution.
- The `LICENSE` file is the canonical Apache-2.0 text; every source header and the README point to it.
- No CLA, no DCO ceremony: contributions are licensed under Apache-2.0 by virtue of the project's
  [CONTRIBUTING.md](../../CONTRIBUTING.md) inbound=outbound policy.

## Consequences

- Positive: enterprise-friendly, patent-protected, unambiguous.
- Negative: longer license text to reproduce in headers (handled by a standard header snippet).
- Note: ffmpeg is a separate program invoked as a process (not linked), so its LGPL/GPL terms do not infect
  Clapper's license; users install ffmpeg themselves under their own responsibility.