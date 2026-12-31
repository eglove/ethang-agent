# eThang Agent

[![CI](https://github.com/eThang-Org/ethang-agent/actions/workflows/ci.yml/badge.svg)](https://github.com/eThang-Org/ethang-agent/actions/workflows/ci.yml)
[![CodeQL](https://github.com/eThang-Org/ethang-agent/actions/workflows/codeql.yml/badge.svg)](https://github.com/eThang-Org/ethang-agent/actions/workflows/codeql.yml)
[![MegaLinter](https://github.com/eThang-Org/ethang-agent/actions/workflows/mega-linter.yml/badge.svg)](https://github.com/eThang-Org/ethang-agent/actions/workflows/mega-linter.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/eThang-Org/ethang-agent/badge)](https://scorecard.dev/viewer/?uri=github.com/eThang-Org/ethang-agent)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/18580/badge)](https://www.bestpractices.dev/projects/18580)
[![Release](https://github.com/eThang-Org/ethang-agent/actions/workflows/release.yml/badge.svg)](https://github.com/eThang-Org/ethang-agent/actions/workflows/release.yml)

[![Latest release](https://img.shields.io/github/v/release/eThang-Org/ethang-agent)](https://github.com/eThang-Org/ethang-agent/releases/latest)
[![License: MIT](https://img.shields.io/github/license/eThang-Org/ethang-agent)](LICENSE)
[![.NET 11.0](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows)
[![Docs](https://img.shields.io/badge/docs-agent.ethang.dev-blue)](https://agent.ethang.dev)
[![Stars](https://img.shields.io/github/stars/eThang-Org/ethang-agent)](https://github.com/eThang-Org/ethang-agent/stargazers)
[![Last commit](https://img.shields.io/github/last-commit/eThang-Org/ethang-agent)](https://github.com/eThang-Org/ethang-agent/commits/master)

eThang Agent is an AI agent harness built with .NET and delivered through an Avalonia desktop application.

This document is the project's constitution. It states what the project is for, how it is meant to be built, and the conventions every change is held to. It describes intent, never implementation: what the code contains, which designs were chosen, and how any subsystem works are answered by the code, which is the only source of truth for them. The [glossary](#glossary) at the end defines the vocabulary it uses. The rules an agent follows when changing the repository live in [AGENTS.md](AGENTS.md), the session file loaded into every agent session.

## Documents

Each document owns one subject; this one is the entry point.

| Document | What it covers |
| --- | --- |
| [AGENTS.md](AGENTS.md) | the rules an agent follows when changing this repository |
| [Contributing](CONTRIBUTING.md) | how a change is proposed, made, and merged |
| [Governance](GOVERNANCE.md) | roles, decision making, and access continuity |
| [Roadmap](ROADMAP.md) | where the work is now, and what the project will not do |
| [Security policy](SECURITY.md) | how to report a vulnerability, and how to verify a release |
| [Assurance case](ASSURANCE.md) | the security requirements, the threat model, the trust boundaries, and how each guarantee is checked |
| [Privacy policy](PRIVACY.md) | what the application stores, and what leaves the machine |
| [Code of conduct](CODE_OF_CONDUCT.md) | the standard for participation |
| [License](LICENSE) | MIT |
| [Documentation site](https://agent.ethang.dev) | the guide to using the harness |

## Overall Goal

eThang Agent is an agent for stakeholders. Anyone who can state what should be true can use it, and everyone who uses it becomes a stakeholder in the outcome.

The harness is not a developer tool. Implementation details — decomposition, tool selection, sequencing, verification, recovery — belong to the harness and the model, not to the person directing the work. The harness exists so that which model does that work stops mattering.

Three commitments follow:

1. **Any work is doable by any model.** Complex work is decomposed until none of it requires smartness. The least intelligent model can complete complex tasks because the harness supplies the structure: skills for matched procedures, the scientific method for non-trivial work, verification gates, and tool contracts that make the next step obvious.
2. **Judgment is the only scarce resource.** The one thing the harness cannot supply is judgment about what the constitution should say — what the work is, why it matters, and when it is done. That remains with the user.
3. **The harness is the orchestrator.** Agents do not supervise other agents. A model is asked to do work, not to decide what runs next, in what order, or when another agent should start — that scheduling belongs to the harness, driven by the records the work itself produces. One agent blocking on another's outcome is orchestration by another name, and it is the harness's job instead.

In short: the user decides what should be true. The harness figures out how to make it true. The model does the work the harness hands it, and only that.

## Guiding Philosophy

These principles explain every convention below. When a rule seems arbitrary, it traces back to one of these.

- **Seams over commitments.** Every external dependency — AI provider, shell, file system, UI — sits behind an interface the domain owns. Nothing external is ever allowed to become load-bearing inside a domain. Any implementation behind a seam must be replaceable without touching domain code.
- **Strict correctness at the boundaries.** Inputs crossing into the domain are validated completely: required parameters are required, types are exact, unknown input is rejected, and nothing is silently coerced, defaulted, or clamped. An exception to a strict contract is acceptable only as a named decision that proves the rule rather than a default that quietly widens it, and the change that introduces it carries the reasoning.
- **Errors are information, not crashes.** Expected failures flow through `Result<T>` / error values and are delivered to whoever can act on them — including the model itself, which receives tool errors as tool results so it can self-correct. Exceptions are reserved for programmer error.
- **Reversibility by construction.** The architecture must not preclude alternative frontends, platforms, providers, storage engines, or orchestration topologies. When a choice would foreclose an option, choose the seam instead.
- **The codebase is not the standard.** Existing code records what was done, not what is right. Never treat a current pattern as best practice just because it is present — when work touches code and a better way exists, improve it in the same change. Improve what you touch; do not launch unrelated refactors.
- **Lean, event-driven operations.** Aim for high performance and a small memory footprint. Prefer event-driven designs — react to what happened instead of polling, stream instead of loading, and don't hold what you're not using.
- **Direction: a self-contained agent.** The long-range shape is a persistent desktop application that manages its own world — conversations, sessions, state, configuration — in app-owned structured storage rather than scattered project-level files. Work written today must fit that destination: durable state flows through domain-owned stores, never ad-hoc files.
- **The database is the only artifact.** The harness adds nothing to the user's machine outside its own database. No config files, no marker files, no artifact directories, no scratch files, no caches on disk — nothing the user has to find, understand, clean up, or keep in sync, and nothing that appears in a directory the harness was merely pointed at. A workspace is identified by its directory path and nothing else, so opening one writes nothing into it. Anything that would otherwise become a file is either a row or does not exist: a generated image is delivered to the transcript rather than saved beside the user's work, and a setting is a preference row rather than a file beside the executable. This is a constraint on every feature, not a preference: if a design needs a file on the user's machine, the design is wrong.
- **Mechanical solutions first.** Harness features should prefer mechanical solutions, or mechanical checks as a supplement to model actions, wherever possible. A model action should be the fallback, not the default — when a task can be done by a tool, a validation, a specification, or an automated gate, build that instead of asking the model to do it by hand.
- **Proven libraries over custom logic.** When a proven, reliable, battle-tested library solves a problem the harness needs, use it. Hand-rolling a protocol parser, an accessibility walker, a document reader, a wire format, or an OS mechanism is a maintenance liability the harness pays for forever: the library carries the platform's edge cases, the ecosystem's bug reports, and a decade of hardening that a local implementation will not reproduce. Reach for a library first and treat a bespoke implementation as the exception that has to justify itself — the cases that earn it are the ones where the library cannot express what the harness needs, or where the local code is genuinely the product rather than the plumbing around it. This is a standing permission, not a preference: adding a package, removing one that has stopped earning its place, and updating one are normal engineering decisions the agent makes and verifies, not changes that need approval. A package that is unmaintained, abandoned, or superseded is a defect to remove, not a dependency to keep out of habit. The principle does not override the seams: the library still sits behind an ACL the domain owns, so a library that stops being maintained is a swap, not a rewrite. Nor does it override the evidence rule — a library is adopted because its actual contract was read and tested against, never because it looked like the obvious choice.
- **A provider is a dependency, a renderer is not.** An image the harness can draw itself is drawn by the harness: the primitive vocabulary, the validation, and the rasterizer are local, so a featured image, a diagram, or a chart costs milliseconds instead of a model call, works on every provider including a text-only one, and renders identically every time. Reaching for a provider's image tool is the fallback, and a session that produced an image by hand-writing a drawing script is a missing tool rather than a clever workaround.

## Architecture Principles

### Domain-Driven Design

The codebase is organized around business domains, not technical concerns. Each domain owns its models, logic, and boundaries. Domains communicate through well-defined contracts — never by reaching into another domain's internals.

- **Ubiquitous Language**: domain models and code reflect the language of the problem space (agents, conversations, tools, providers).
- **Bounded Contexts**: each domain has clear boundaries and single ownership of its concerns.
- **Aggregates**: consistency boundaries are enforced through aggregate roots.
- **Domain Events**: side effects across domains are communicated through events, not direct calls.

### CQRS (Command Query Responsibility Segregation)

Commands and queries are separated:

- **Commands** mutate state and do not return data. They go through domain logic, validation, and specification evaluation.
- **Queries** return data and have no side effects. They bypass domain logic and use optimized read models where beneficial.

### Specification Pattern

Business rules and validation logic are encapsulated in composable Specification objects. Specifications can be combined (and, or, not) and are evaluated against domain objects before mutations are applied.

### Anti-Corruption Layers

Every external system — AI provider, shell, file system, storage engine, transport, desktop surface, network, document format — sits behind an Anti-Corruption Layer implementing an interface the domain owns. The layer translates between the domain's ubiquitous language and the external system's concepts, so no external SDK type, wire format, or platform API is ever load-bearing inside a domain.

An ACL exists because its seam earns its keep. ACLs share no domain code with each other. Infrastructure that several providers genuinely share — provider wire plumbing, for instance — may live in its own infrastructure project, because shared infrastructure is not shared domain.

## Technology Stack & Constraints

- **Runtime**: .NET 11.
- **Language**: C#.
- **Platform**: Windows only — all path handling, process execution, and scripting assume Windows.
- **Exec / Scripting**: Roslyn C# scripting for the harness's own scripted surfaces, and PowerShell for a script a person runs directly, such as the installer. External processes are spawned directly with native .NET `Process` APIs rather than through a shell.
- **AI Providers**: OpenRouter. The domain model speaks in provider-neutral concepts and each provider's ACL implements them; a session is wired to one provider, and switching providers is a different experience by design.
- **Interface**: Desktop (Avalonia).

### Desktop Startup

- **The app opens on a workspace launcher.** It lists the recently opened directories newest first, offers an open-folder action, and carries a Settings entry so a provider key can be configured before any workspace exists. Choosing a workspace hands off to the main window for it and closes the launcher. A launch that names no workspace stops at the launcher, and nothing reopens a workspace by itself.
- **`ethang-agent` is the command.** `ethang-agent <workspace>` opens the desktop on that directory: the path may be absolute, relative to the current directory, or start with `~/` for the user profile, and a path that is not a directory is refused rather than opened. `ethang-agent --api` prints how another agent starts the HTTP service and reads its OpenAPI document, naming the executable that sits beside it. The launcher is a console executable, so what it prints reaches the terminal it was run from, and it writes nothing to disk.
- **A window is one workspace, and a workspace is one process.** The main window is bound to its root for its whole life, so every tab in it belongs to that directory, and the tab strip expresses agents rather than workspaces. Launching the app for a directory another process already has open raises that window and exits, so two windows can never write one workspace's history; two directories run as two independent processes.
- **Closing a workspace returns to the launcher** without ending the process: every agent is torn down, the workspace's background loops stop, and the launcher comes back over the same database. Closing the launcher with no workspace open is what ends the process.
- **Settings split by scope.** Session files and skill directories that apply to every workspace live in the app Settings window, which is reachable with no workspace open. The lists scoped to one workspace — session files, skill directories, and the workspace's trusted directories — live in a workspace settings window reachable only while that workspace is open.
- **Nothing about a workspace is a file.** The recent list, the workspace binding and every setting are rows in the app database, and a workspace is its normalized directory path: opening one writes nothing into it.
- **A workspace may carry its own UI at `.ethang/ui`.** It is authored content that belongs to the project - versioned with it and reviewed with it - not harness state, so opening a workspace still writes nothing. `.ethang` is the workspace's harness-facing directory: `ui/` holds the interface the harness compiles for the UI tab, and `workflows/` is where a workspace keeps its own workflow scripts once that directory is registered in workspace settings. Opening a workspace writes nothing into it; the strip's UI tab is always there, and a workspace with no `.ethang/ui/Main.cs` shows a placeholder page in it that says what the tab is for and how to build one. The harness compiles the source with the compiler it ships, against the assemblies the desktop already runs, so a workspace UI is a handful of C# files with nothing to install and it reuses every dependency the desktop has. The UI is an Avalonia control in the window's own tree, handed the workspace's seams directly: no port, no token, no HTTP client between them.

### Packaging & Wiring

- Each domain and each ACL is its own project, so any implementation can be swapped without touching domain code.
- Dependency injection wires implementations at the composition root. Domains depend only on interfaces and contain no DI container references.

### Packaging & Release

- **The package is a portable archive, not an installer**: winget extracts it under `%LOCALAPPDATA%\Microsoft\WinGet\Packages` and puts that folder on PATH; nothing requires elevation.
- **The installer is a script over that archive**: `install.ps1` verifies the published SHA-256, extracts to `%LOCALAPPDATA%\Programs\eThangAgent`, puts it on PATH and creates a Start Menu shortcut. It updates an older install, leaves a current one alone, and refuses to touch one that is running.
- **A release is a tag, and the tag is the version**: `v<version>` on a trunk branch runs the release workflow, which publishes the self-contained `win-x64` archive, attaches it to a GitHub Release, emits the winget manifests and submits the new version to `microsoft/winget-pkgs` when the `WINGET_TOKEN` secret is set, which holds a classic personal access token carrying the `public_repo` and `workflow` scopes; the pack step refuses a tag that disagrees with `<Version>`. CI creates the tag once every check on a commit whose `<Version>` carries no tag yet is green.

## Development Conventions

The conventions every change is held to - build and test commands, the test tiers and their
budgets, the coverage, property-coverage and mutation ratchets, the version and release rules,
the branch and pull-request rule, and the code conventions - live in [AGENTS.md](AGENTS.md),
which is the session file loaded into every agent session.

## Glossary

The vocabulary this document and the code share.

- **Harness** — the application as a whole: the desktop window, the `ethang-agent` launcher, the conversation hosts it starts, and the domains and ACLs behind them. The harness decides what runs next; the model does the work it is handed.
- **Workspace** — a directory the user opened. It is identified by its normalized path and nothing else, and opening one writes nothing into it.
- **App database** — the SQLite database at `%LOCALAPPDATA%\eThangAgent\eThangAgent.db`, holding every record the harness keeps: conversations, workspaces, durable state, settings, credentials.
- **Session** (also **agent**) — one conversation with a model in a workspace. A session runs one turn at a time and holds the grants it was given.
- **Turn** — one message and everything that follows from it: model responses and tool calls until an answer or an error.
- **Conversation host** (`eThangAgent.ChildHost`) — the process a session runs in, so a long turn does not block the desktop.
- **Grant** — what a session is allowed to reach. A tool the session was not granted is not offered to the model and is refused if it is asked for.
- **Tool** — a way for the model to read information or make a change, with an input contract. Invalid input comes back to the model as a tool result.
- **Skill** — a procedure the harness loads for a task that matches it.
- **Workflow** — a C# script for a repeatable job, whose harness calls are named checkpoints recorded in a run journal.
- **Durable state** — workspace-scoped keys and values in the app database that outlive a conversation.
- **Experiment ledger** — the record of the scientific loop's hypotheses, predictions, verdicts and observations, kept in durable state.
- **Workspace UI** — a project-specific Avalonia panel in the workspace's `.ethang/ui`, compiled against the desktop's own assemblies.
- **Session file** — a markdown file loaded into every session's context; the global one is `AGENTS.md`.
- **Trusted directory** — an external root a workspace's tools may reach, approved in workspace settings.
- **Domain** — a project that owns its models, its logic and its boundaries.
- **Seam** — the interface a domain owns that an implementation behind it satisfies, so that implementation can be replaced.
- **ACL (anti-corruption layer)** — the project that translates between a domain's language and an external system: a model provider, the file system, the shell, a document format.
- **Capability** — something the operating system provides — a process, a file mutation, code loading, HTTP, native interop — that a domain reaches only through the ACL that owns it.
- **DoctrineTests** — the tests that enforce the architecture rules: the capability boundary, the test tiers, the ceiling.
