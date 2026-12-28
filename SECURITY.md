# Security Policy — eThang Agent

**Applies to:** eThang Agent, the desktop application, the `ethang-agent` command, and the
conversation hosts it starts.
**Source:** <https://github.com/eThang-Org/ethang-agent>

## Reporting a vulnerability

Report it privately through GitHub:
[Report a vulnerability](https://github.com/eThang-Org/ethang-agent/security/advisories/new).
That opens a private advisory thread with the maintainer, where the report, the fix, and the
disclosure are coordinated.

Do not open a public issue or discussion for a vulnerability.

A report that says what you did, what happened, and what you expected is the one that can be
acted on. A transcript or a proof of concept is worth more than a description of the class of
bug.

## What to expect

- An acknowledgement within a few days.
- An assessment, and a fix released as a new version.
- An advisory published when the fix ships, crediting you unless you ask otherwise.
- Please hold your own write-up until the fix has been released.

There is no bug bounty.

## Security requirements

What the harness guarantees, and what a report is measured against, is the
[assurance case](ASSURANCE.md): the requirements themselves, the threat model, the trust
boundaries, and how each guarantee is checked.

## Supported versions

The latest release is the only supported version. Fixes ship as a new release; older versions
are not patched. `ethang-agent --version` reports the version you are running.

## Scope

In scope:

- The harness: the desktop application, the `ethang-agent` launcher, the conversation hosts
  it starts, and the anti-corruption layers that talk to model providers, MCP servers, the
  file system, and the shell.
- The model is untrusted input. A prompt injection that escapes the grants of a session, a
  tool call that reaches outside them, or a skill, workflow, or workspace UI that runs
  something it was not given permission to run is a vulnerability.
- The build and release pipeline: the workflows, the published archive, its checksum, the
  SBOM, and the build attestation.
- The documentation site.

Out of scope:

- A defect in a model provider, an MCP server, or any other service you configure. Report it
  to that project.
- Anything that requires your API keys, your Windows account, or write access to the machine
  you run the harness on.

## Verifying a release

Every release publishes `eThangAgent-<version>-win-x64.zip`, its `.sha256` checksum, the
`sbom.cdx.json` software bill of materials, and `eThangAgent-<version>-win-x64.zip.intoto.jsonl`,
the build provenance attestation for the archive. Verify the archive before running it:

```powershell
gh attestation verify eThangAgent-<version>-win-x64.zip --repo eThang-Org/ethang-agent
```

or compare its SHA-256 with the published checksum:

```powershell
Get-FileHash eThangAgent-<version>-win-x64.zip -Algorithm SHA256
Get-Content eThangAgent-<version>-win-x64.zip.sha256
```

The installer (`install.ps1`) verifies the checksum before it extracts the archive.
