# Governance

eThang Agent is a single-maintainer project. This document states who holds
which role, how decisions are made, and what happens if the maintainer is no
longer available.

## Roles and responsibilities

- **Maintainer — [@eglove](https://github.com/eglove).** Holds the repository,
  the release pipeline, the package credentials, and the security response.
  Decides what the project does and does not do, reviews and merges pull
  requests, cuts releases, and answers vulnerability reports.
- **Contributors.** Anyone who opens an issue or a pull request. A contributor
  proposes a change, makes it, and answers review comments on it.

## How decisions are made

- The [README](README.md) is the project's constitution: it states what the
  project is for and the conventions every change is held to.
- An issue is where a change is proposed and discussed. The maintainer decides
  whether the change should be made, and says so on the issue.
- A pull request implements an accepted change. CI is the gate: the workflow
  approves a pull request it did not open once every check on it is green, and the
  maintainer approves a pull request the workflow opened and merges it.
- Disagreements are resolved in the issue or pull request, in public, with the
  maintainer deciding.

## Becoming a maintainer

A contributor who has made sustained, substantial contributions — code, tests,
documentation, or review — may be invited to become a maintainer. A maintainer
holds the same access as the current one: merge rights, the release pipeline,
and the security response.

## Access continuity

The project is MIT-licensed and its source is public, so anyone may fork it and
continue it. The maintainer keeps the GitHub account's recovery codes and the
release credentials in a sealed lockbox, with instructions for the person named
there to take over the repository, the package, and the domain if the
maintainer is unable to continue. The project can be forked and released from
a copy of the repository at any time, because the build and the release
workflow are in the repository itself.
