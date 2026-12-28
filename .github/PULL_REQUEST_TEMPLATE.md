## What this PR does

<!-- One or two sentences: the change and why. -->

## Type of change

- [ ] Bug fix (regression test included)
- [ ] New feature (test included)
- [ ] Refactor / internal (no behavior change)
- [ ] Documentation
- [ ] CI / tooling

## Checklist (from CONTRIBUTING.md)

- [ ] `dotnet build Clapper.slnx -c Release` is clean (warnings are errors)
- [ ] `dotnet test Clapper.slnx` is green
- [ ] Behavior changes have tests; the core stayed platform-independent (`net10.0`)
- [ ] No new network calls, no telemetry (ADR-0003); nothing applies without user approval (ADR-0007)
- [ ] Docs updated where the product moved (README status table / use-cases / ADR)

## Evidence

<!-- Test output, a rendered file, a screenshot, or a log excerpt. Agent-written code counts when this does. -->