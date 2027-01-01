# ADR-0016: One pipeline for changes, snapshots and releases

- **Status:** Accepted
- **Date:** 2026-12-31

## Context

The release workflow built its files in its own way and ran no tests. A packaging mistake would have shown up only after a tag was pushed. There was also no way to try
the current state without building it.

## Decision

1. **`test.yml` and `package.yml` are shared.** Pull requests, snapshots and releases run the same tests on Windows, Linux and macOS and build the same files. The
   packaged command line is started once to see that it runs.
2. **Every change on `main` publishes a snapshot** under the tag `snapshot`, marked as a pre-release. There is only ever one: once the new files are built and tested, the
   old snapshot and its tag are deleted, then the new one is created. Runs on `main` are not canceled, so this is never interrupted half way.
3. **A tag `vX.Y.Z` publishes a release**, if it matches the version in `Directory.Build.props` and the changelog has a section for it. That section becomes the release notes.
4. **Releases carry checksums and a build attestation**, so anyone can check that a file came from this repository:
   `gh attestation verify <file> -R patbaumgartner/clapper-windows`.
5. **Actions are pinned to commits**, and each job gets only the permissions it needs.

## Consequences

- Positive: when a pull request is green, the release will be too.
- Positive: a bug report can be checked against the snapshot right away.
- Negative: every change builds six platforms. It takes a few minutes.
- Negative: the files are not code-signed, so Windows and macOS warn before the first start. Signing needs a certificate.
