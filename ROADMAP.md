# Roadmap

What the project intends to do over the next year, and what it does not intend
to do. The README states the long-range direction; this page states where the
work is going now.

## Where the project is going

- **A self-contained agent.** Conversations, sessions, state, and configuration
  live in the application's own database. Opening a workspace writes nothing
  into it.
- **Any work is doable by any model.** Complex work is decomposed until none of
  it requires smartness: skills for matched procedures, the scientific method
  for non-trivial work, verification gates, and tool contracts that make the
  next step obvious.
- **Stakeholders, not developers.** The person directing the work states what
  should be true; the harness figures out how to make it true.
- **A verifiable release.** Every release carries its SBOM, its checksum, and a
  build provenance attestation that anyone can verify offline.

## What the project will not do

- No telemetry, no analytics, no account system, and no server operated by the
  maintainer.
- No files written into a workspace by opening it.
- No non-Windows desktop build for now; the harness targets Windows.
- No feature that requires the user to keep a configuration file in sync by
  hand.

## How the roadmap changes

The roadmap is a statement of intent, not a commitment to dates. It changes
through an issue and a pull request, like everything else in the project.
