# ADR-0014: Log activity while recording, and click positions only on request

- **Status:** Accepted
- **Date:** 2026-12-31

## Context

The README promised a log of focus and typing, but nothing wrote one; events came only from `clapper log`. The log is what makes Clapper different, so it has to
fill itself. At the same time the project promised never to record what is typed or where someone clicks.

Zooming onto clicks is the feature people know best from other recorders, and it needs positions.

## Decision

1. **`ActivityLogger` runs during a recording on Windows** and logs the front window (program and title) and the number of keys pressed, in portions of five seconds.
   It can be switched off.
2. **The keyboard callback counts and does not look at the key.** This is visible in a few lines of code rather than promised.
3. **Click positions are off by default.** With "Suggest zooms where I click" (`--track-clicks`) they are stored as fractions of the recorded picture.
   Clicks outside of it are dropped. `docs/privacy.md` says so.
4. **Clicks become suggestions, not zooms.** Clicks close in time and place form one zoom; clicks in a cut or a sped-up part form none.
5. **Shell and editor events join a take by time.** The hooks do not know about takes. After a recording, `EventIngest` takes over what lies between its first and
   last frame. Staged events older than 14 days are deleted.
6. **Windows code in the core is allowed here**, behind `OperatingSystem.IsWindows()`, because the command line records too and must not depend on the app.

## Consequences

- Positive: a recording has a useful log without any setup.
- Positive: the old privacy promise holds unless the user decides otherwise.
- Negative: security software may take an interest in a keyboard hook. The code is short and public.
- Negative: window titles can contain private text. They pass through the masker, but that only knows secrets.
