# eThang Agent

[![CI](https://github.com/eglove/ethang-agent/actions/workflows/ci.yml/badge.svg)](https://github.com/eglove/ethang-agent/actions/workflows/ci.yml)
[![CodeQL](https://github.com/eglove/ethang-agent/actions/workflows/codeql.yml/badge.svg)](https://github.com/eglove/ethang-agent/actions/workflows/codeql.yml)
[![MegaLinter](https://github.com/eglove/ethang-agent/actions/workflows/mega-linter.yml/badge.svg)](https://github.com/eglove/ethang-agent/actions/workflows/mega-linter.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/eglove/ethang-agent/badge)](https://scorecard.dev/viewer/?uri=github.com/eglove/ethang-agent)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/18580/badge)](https://www.bestpractices.dev/projects/18580)
[![Release](https://github.com/eglove/ethang-agent/actions/workflows/release.yml/badge.svg)](https://github.com/eglove/ethang-agent/actions/workflows/release.yml)

[![Latest release](https://img.shields.io/github/v/release/eglove/ethang-agent)](https://github.com/eglove/ethang-agent/releases/latest)
[![License: MIT](https://img.shields.io/github/license/eglove/ethang-agent)](LICENSE)
[![.NET 11.0](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows)
[![Docs](https://img.shields.io/badge/docs-agent.ethang.dev-blue)](https://agent.ethang.dev)
[![Stars](https://img.shields.io/github/stars/eglove/ethang-agent)](https://github.com/eglove/ethang-agent/stargazers)
[![Last commit](https://img.shields.io/github/last-commit/eglove/ethang-agent)](https://github.com/eglove/ethang-agent/commits/master)

eThang Agent is an AI agent harness built with .NET and delivered through an Avalonia desktop application.

This document is the project's constitution. It states what the project is for, how it is meant to be built, and the conventions every change is held to. It describes intent, never implementation: what the code contains, which designs were chosen, and how any subsystem works are answered by the code, which is the only source of truth for them. The [glossary](#glossary) at the end defines the vocabulary it uses.

## Documents

Each document owns one subject; this one is the entry point.

| Document | What it covers |
| --- | --- |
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

## Development Conventions

- **No shell intermediary**: repo automation is plain `dotnet` CLI invocations, and anything the harness itself executes is C#. A script committed to the repo is PowerShell when a person runs it directly.
- **Build**: `dotnet build`.
- **The documentation site is its own project**: `site/` is a TypeScript project built with Effect and `@effect/ui`. `pnpm --dir site run check` typechecks it with the Effect language service and builds it, which prerenders every page and fails on a broken internal link. A push to a trunk branch deploys the built assets to Cloudflare from CI; `pnpm --dir site run dev` serves it locally. A change that alters what the harness does updates the pages under `site/content` in the same change, so the published site never describes behaviour the binary does not have. Cut a release once that change is on a trunk branch: bump `<Version>` in `Directory.Build.props` and merge it; CI tags `v<version>` once every check on that commit is green.
- **Formatting & analyzers**: enforced mechanically. `.editorconfig`, `Directory.Build.props`, and the CI lint job are the source of truth, and this document deliberately does not restate their rules. Apply with `dotnet format eThangAgent.slnx`, then verify with `dotnet format eThangAgent.slnx --verify-no-changes --severity warn` before pushing. The subcommand matters: `whitespace` is not a subset of the fixer the verify step needs, and it leaves the import-ordering family (IMPORTS) unfixed, so applying with it and verifying with the full run fails on a finding the apply step could have removed. Some analyzer families only execute in the format host and never surface on `dotnet build`.
- **Security analysis runs in CI, and the agent threat model is part of it.** CodeQL analyzes the C# source with the extended query set, a NuGet audit fails on any known-vulnerable package direct or transitive, zizmor audits the workflows offline, and OpenSSF Scorecard scores the repository's supply-chain posture weekly and publishes the result. The rule that is specific to an agent harness is `Domains_NeverReachCapabilityApis` in `DoctrineTests`: the model is the untrusted input, so a domain reaches a process, a file mutation, code loading, HTTP, or native interop only through the ACL that owns that capability, never by calling the platform API itself.
- **Testing**: xUnit, in three layers. Unit tests use fakes only — a domain test must never know that HTTP or a provider exists. Integration tests exercise real ACL implementations against real files and sandbox endpoints. E2E tests drive the desktop app headless, with the real composition behind the view-model, against a local mock provider server. Aim for 100% coverage; 80% is the minimum.
- **Test selection**: the runner is Microsoft.Testing.Platform, not VSTest. `dotnet test --filter` is rejected — use `--filter-class`, `--filter-method`, `--filter-trait`, or `--filter-query`.
- **The fast loop is a documented command**: the suite is split by trait, and the split is what makes an edit cheap. A test that starts a process, opens a listener, or builds a composed container carries `[Trait("Category", "Process")]`; everything else does not, so the fast command is a negative filter over the whole solution:

  ```text
  dotnet test eThangAgent.slnx --max-parallel-test-modules 4 --filter-not-trait Category=Process
  ```

  Measured on a 24-core machine with the build warm: 7,659 tests in 31 s, against 4 m 15 s for the whole suite. The tier is a boundary, not a label of convenience — a process test that lacks the trait runs on every edit, and a pure test that carries it silently stops running in the fast loop at all. `DoctrineTests` rejects both directions, so the boundary cannot drift: adding a test that spawns something fails the build until it is tagged, and tagging a test that spawns nothing fails it too.
- **The loaded shape is a documented command**: the suite runs as three commands, and CI runs each as its own job. `eThangAgent.Batch.slnf` is every test project except the two heavyweight ones, which run on their own so they stop competing with the other 24 modules for the machine:

  ```text
  dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules 4
  dotnet test tests/eThangAgent.Composition.Tests
  dotnet test tests/eThangAgent.Storage.ACL.Tests
  ```

  Module parallelism is pinned explicitly rather than left at the platform default, so the load a test's ceiling has to survive is a property of the harness instead of a guess inside each test. **The pinned count is the machine's core count, never a constant:** every module here spawns child host processes of its own, so four modules on a four-core runner is eight-way oversubscription, and the symptom is a different process-spawning test timing out on each run. Measured on a 24-core machine, the whole suite in one process costs 2m 34s; the split's longest command is the batch, at 2m 32s, and Composition costs 2m 21s and Storage 12s on their own. The gain is not the arithmetic — three processes sharing one saturated machine measured no faster than one — it is that each command runs on its own runner in CI, where the two heavyweight projects stop competing with 24 other modules for cores. `DoctrineTests` holds the filter to the solution, so a new test project cannot join the suite without joining one of the three commands.
- **Every test command runs with retries, and a retry that passes is a defect to fix**: `--retry-failed-tests 2` is part of the documented commands, supplied by the `Microsoft.Testing.Extensions.Retry` package `tests/Directory.Build.props` references. A single run cannot tell a flaky test from a broken one — both report one failure — and the two have opposite fixes: a broken test needs the code under it repaired, a flaky test needs the race inside the test removed. The retry is what separates them. A run that goes green on a retry names the flaky tests in its own summary, and those names are the work: green on retry is not a pass, it is a report of a race, and the test is made deterministic in the same change rather than left to be retried forever.

  ```text
  dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules <cores> --retry-failed-tests 2
  dotnet test tests/eThangAgent.Composition.Tests --retry-failed-tests 2
  dotnet test tests/eThangAgent.Storage.ACL.Tests --retry-failed-tests 2
  ```

  A retry reruns only the failures, so a suite that is green on its first attempt costs nothing extra. `--retry-failed-tests-max-tests` bounds the rerun for the case where one change breaks many tests at once, which is the case where retrying is pure delay.
- **The check on the check is a number, and it ratchets.** Coverage says a line ran; a mutation score says a test would have noticed. Each test job collects its own coverage with `dotnet-coverage collect`, and the gate fails an assembly that drops below `coverage-baseline.json` (a new assembly must clear the 80% minimum); Stryker mutates the domain projects and fails a trunk push below the project's minimum in `mutation-baseline.json`, scoped to the changed files on a pull request. Both run only in CI, and both ratchet, so the number only ever goes up: a coverage run that measures higher raises its baseline, and a mutation score is measured as a whole percentage rounded down — its baseline rises to a whole number two consecutive trunk runs both reached, and a trunk run commits the raise back. A mutation score one run reached alone never raises the gate. Both are regenerated by hand the same way:

  ```text
  dotnet dotnet-coverage collect "dotnet test eThangAgent.slnx --no-build" -f cobertura -o artifacts/coverage/coverage.xml
  dotnet run --project tools/eThangAgent.CoverageGate -- --baseline coverage-baseline.json --report artifacts/coverage/coverage.xml
  dotnet stryker --project eThangAgent.State.Domain.csproj -t mtp   # from tests/eThangAgent.State.Domain.Tests
  ```

- **A property states the contract for arbitrary input.** CsCheck is referenced by `tests/Directory.Build.props`, so every test project inherits it: a property test needs no package reference of its own. The surfaces that carry an invariant — path confinement, the read-only SQL backstop, the atomic hunk applier, journal identity — are properties rather than examples.
- **A surface that accepts arbitrary input is fuzzed.** FsCheck is referenced by `tests/Directory.Build.props` alongside CsCheck, so a fuzz test needs no package reference either. A path, URL, SQL statement, document, or tool argument that a caller or a model supplies is exercised by a property over generated input — arbitrary strings as well as structured ones — and not by a table of examples. The generator widens whenever a class of input reaches the surface that it does not yet produce: a property that only replays cases someone wrote down is an example test with a generator attached.

- **A command is budgeted so a hang is visible**: every build, test, or format invocation is
  given a bounded time budget, and the budget is set from the documented measurements above
  rather than from a wish not to be interrupted. A single test project gets a few minutes; the
  whole suite gets what its three commands are measured at plus headroom. A budget of fifteen
  minutes or more is not patience, it is the absence of feedback: a hung test and a slow one
  look identical for as long as it lasts, and the orphaned `testhost` that a hang leaves behind
  then has to be cleaned up before anything can be rerun. When a budget elapses, the next move
  is to find what is blocking — a test awaiting something that never settles, a fixture waiting
  on a process — and not to re-issue the same command with a larger number.

- **A wait is a ceiling, never a latency contract**: `TestCeiling.Value` (Tests.TestSupport) is the only wall-clock bound a test may hold, it is set high enough that a loaded machine cannot reach it, and it exists so a broken test fails instead of hanging. A test whose subject really is latency declares it with `[Trait("Category", "LatencyContract")]`. `DoctrineTests` enforces both halves.
- **A hung test fails instead of stalling the run**: every test carries a per-test timeout of
  `TestCeiling.Value` plus a fixed margin, applied by `CeilingTestFramework` — the xUnit
  framework `tests/Directory.Build.props` registers for every test project. A test that awaits
  something that never settles therefore fails with its own name and a stack trace instead of
  silently stopping the module and leaving an orphaned test host behind. The bound is the
  ceiling plus margin, never the ceiling itself: several tests legitimately wait the whole
  ceiling for something to settle and then need time to observe it and tear down, so a bound
  equal to the ceiling would fail tests that are working correctly. Two exemptions are
  properties of the test and are visible where it is written: a test that declares its own
  `Timeout` keeps it, and a `[Trait("Category", "LatencyContract")]` test is exempt because
  its subject is the duration. A test case type the framework does not recognize — Avalonia's
  cases, for instance, which run the body on the UI thread — is left exactly as xUnit built it,
  because rebuilding it as a plain case would drop the behaviour that makes it run.

- **A test runs or is deleted**: a skipped test reports green while asserting nothing. The one exception is an opt-in test — `[Trait("Category", "OptIn")]` plus `OptInTest.SkipUnlessEnabled`, which names the environment variable that turns it on. `DoctrineTests` rejects any other skip.
- **Deadlock vigilance in tests**: a test that can wait forever eventually will. Any test exercising an unbounded or externally-settled await (channels, gates, `TaskCompletionSource`) must have a reachable completion path under the code under test's *current* contract — before running the suite, trace what settles the await. When a contract changes from bounded to unbounded, update every test that relied on the old bound in the same change, asserting the new contract directly rather than scripting the old one. A hung test blocks the whole suite and the agent itself; after fixing the cause, kill the orphaned `testhost` process before rerunning.
- **Never kill a running `eThangAgent.ChildHost` process.** Every agent session runs in its own conversation host, so a host process is a live session — the user's, another agent's, or the one running the command. Killing by image name takes all of them, and no situation makes that the right move. A host reported by `ChildHostLeakGuardFixture` is alive at teardown, and the report names its pid; it is either a test that failed to dispose its session (the fix belongs in that test) or a session that was disposed whose host outlived the bounded teardown wait on a loaded machine. The check observes a presence, not a cause. A host that blocks a rerun is surfaced to the user, who decides.
- **The version follows semantic versioning, and a change that alters the app bumps it against the current release version.** `<Version>` in `Directory.Build.props` is read against the version the current release carries — the value on the trunk branch — and bumped when the work alters what the app does: a fix bumps the patch, a new capability bumps the minor, and a breaking change bumps the major. A change that does not alter the app — CI, tests only, documentation only — leaves the version alone. The bump is what cuts a release, so a change that alters the app and leaves the version untouched ships with the next bump instead of its own release.

  **A branch bumps it once.** A branch that already carries the bump for its own work leaves the version alone, however many commits the branch holds: the bump is measured against the current release, not against what the branch has already done. It moves again only when the work turns out to be a bigger kind of change than the bump states — a minor that is really a major — and then it states the bigger kind, never a second increment of the same kind.
- **A release is a tag, and the tag is the version.** `v<version>` on `main` runs the release workflow: it publishes a self-contained `win-x64` build, packs it into `eThangAgent-<version>-win-x64.zip` with the debug symbols stripped, attaches it to a GitHub Release, and emits the winget manifests describing that archive. `<Version>` in `Directory.Build.props` is the single source of truth and the pack step refuses a tag that disagrees with it. The workflow cannot be chained after CI or MegaLinter — a workflow cannot depend on another workflow's jobs — so the tag itself is the gate, and it belongs on a commit both have already passed. CI creates that tag: a push to master whose `<Version>` carries no tag yet is tagged once every check on the commit is green, and the tag is pushed with a GitHub App token, because a push made with the workflow token starts no workflow run.
- **The package is a portable archive, not an installer.** winget extracts the archive under `%LOCALAPPDATA%\Microsoft\WinGet\Packages` and puts that folder on the user's PATH, so `ethang-agent` resolves to the launcher sitting beside the desktop and the hosts it starts. Nothing requires elevation, and the app database keeps the location it has always had.
- **The installer is a script over that archive.** `install.ps1` at the repo root runs from a single PowerShell command: it verifies the published SHA-256 of the latest release archive, extracts it to `%LOCALAPPDATA%\Programs\eThangAgent`, puts that directory on the user PATH, and creates a Start Menu shortcut. It updates an older install, leaves a current one alone, and refuses to touch one that is running.
- **Every change leaves the build green**: a task is not done if the solution does not build and all tests pass.
- **Green includes a clean tree**: a task is not done while `git status --porcelain` shows output. Intended changes are committed; unintended ones are reverted or surfaced. Uncommitted work is unfinished work.
- **Work happens on a branch, and reaches `master` through a pull request.** `master` refuses a direct push. Cut a branch off `master` — `feat/…`, `fix/…`, `ci/…`, `docs/…` — commit there, push the branch, and open the pull request; CI and MegaLinter run on it and a maintainer merges it squashed, so one pull request is one commit on `master`.
- **Comments describe code, never decisions.** A comment may state what the code does and what it guarantees — preconditions, units, invariants, non-obvious mechanics. It must never record why a design was chosen, what was rejected, which issue or incident prompted a change, or what a future editor is required to do. Design decisions live in the project's history; directives live in the build, where a test or an analyzer enforces them. Comments already in the codebase that carry a decision, a rationale, or a directive are legacy: they are removed, not preserved and not updated.
- **Immutability**: domain models prefer immutability — records, init-only properties, copy constructors.
- **Error handling**: result types, not exceptions, for expected domain failures. Exceptions are for infrastructure and programmer error.
- **Tool design**: tools demand strictly correct input, and a tool error comes back to the model as a tool result so it can self-correct — never as a turn-ending crash. Model-facing output uses explicit format contracts documented verbatim in the tool's description, so the model never has to guess what it is looking at.
- **Performance**: hot paths go through in-process hosting where possible and per-call process spawns are avoided. Stream over loading: read the requested range, then account for the whole. Prefer event-driven flow to polling, and keep steady-state memory small — don't hold what you're not using.
- **Create tools as you work**: when something useful is missing, add a tool for it rather than working around the gap. Tools are the agent's first-class surface, and a missing capability is a missing tool, not a one-off script.
- **Prefer tools over scripts**: one-off glue is what scripting is for. When the same or a similar script keeps being written across sessions — file probing, shell-out patterns, query shapes — that is a signal to promote the pattern into a tool with proper validation and format contracts. The model should spend its effort on decisions, not on re-deriving boilerplate.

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
