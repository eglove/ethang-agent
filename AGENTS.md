# AGENTS.md

The rules for an agent working in this repository. This file is the session file: it is
loaded into every session's context. [README.md](README.md) describes the project for
people - what it is for, the guiding philosophy, the architecture principles, the desktop
product, and the glossary.

## Constraints

- **Windows only** - path handling, process execution, and scripting assume Windows.
- **.NET 11 and C#**, delivered through an Avalonia desktop application.
- **AI providers: OpenRouter.** The domain speaks provider-neutral concepts, each provider's ACL implements them, and a session is wired to one provider.

## Architecture rules

- **Seams over commitments** - every external dependency (provider, shell, file system, UI) sits behind an interface the domain owns, so an implementation behind a seam is replaceable without touching domain code.
- **Strict correctness at the boundaries** - inputs crossing into the domain are validated completely: required parameters are required, types are exact, unknown input is rejected, and nothing is silently coerced, defaulted, or clamped. An exception is acceptable only as a named decision that carries its reasoning.
- **Reversibility by construction** - never foreclose an alternative frontend, platform, provider, storage engine, or orchestration topology; choose the seam.
- **The codebase is not the standard** - existing code records what was done, not what is right. Improve what you touch; do not launch unrelated refactors.
- **Lean, event-driven operations** - react to what happened instead of polling, stream instead of loading, and don't hold what you're not using.
- **The database is the only artifact** - the harness adds nothing to the user's machine outside its own database: no config files, marker files, artifact directories, scratch files, or caches on disk. A workspace is identified by its directory path and nothing else, so opening one writes nothing into it.
- **Mechanical solutions first** - when a task can be done by a tool, a validation, a specification, or an automated gate, build that instead of asking the model to do it by hand.
- **Proven libraries over custom logic** - reach for a library first; a bespoke implementation is the exception that has to justify itself. Adding, removing, and updating packages are normal engineering decisions, not changes that need approval. A library still sits behind an ACL the domain owns, and it is adopted because its actual contract was read and tested against.
- **DDD** - organize around business domains, not technical concerns. Each domain owns its models, logic, and boundaries and communicates through well-defined contracts, never by reaching into another domain's internals. Enforce consistency through aggregate roots, and communicate cross-domain side effects through domain events.
- **CQRS** - commands mutate state and return nothing, going through domain logic, validation, and specification evaluation; queries return data with no side effects.
- **Specification pattern** - business rules and validation logic live in composable Specification objects evaluated against domain objects before mutations are applied.
- **Anti-corruption layers** - every external system sits behind an ACL implementing an interface the domain owns, translating between the domain's ubiquitous language and the external system's concepts. ACLs share no domain code with each other; shared infrastructure may live in its own infrastructure project.
- **Packaging & wiring** - each domain and each ACL is its own project; dependency injection wires implementations at the composition root; domains depend only on interfaces and contain no DI container references. `DoctrineTests.Architecture` checks the project graph - every src project is classified, a domain references only domains and the shared kernel, and an ACL reaches another ACL only through the allowlisted shared infrastructure - and the build fails first on a domain referencing an ACL or the DI container.

## Development Conventions

- **No shell intermediary**: repo automation is plain `dotnet` CLI invocations, and anything the harness itself executes is C#. A script committed to the repo is PowerShell when a person runs it directly. The `ProcessLaunchAnalyzer` fails the build on a literal shell executable.
- **Build**: `dotnet build`.
- **The documentation site is its own project**: `site/` is a TypeScript project built with Effect and `@effect/ui`. `pnpm --dir site run check` typechecks it with the Effect language service and builds it, which prerenders every page and fails on a broken internal link. A push to a trunk branch deploys the built assets to Cloudflare from CI; `pnpm --dir site run dev` serves it locally. A change that alters what the harness does updates the pages under `site/content` in the same change, so the published site never describes behaviour the binary does not have. Cut a release once that change is on a trunk branch: bump `<Version>` in `Directory.Build.props` and merge it; CI tags `v<version>` once every check on that commit is green.
- **Formatting & analyzers**: enforced by the build (analyzers are errors), the pre-commit hook and CI. Apply with `dotnet format eThangAgent.slnx`, verify with `dotnet format eThangAgent.slnx --verify-no-changes --severity warn` - the full command, since `whitespace` leaves IMPORTS unfixed.
- **Security analysis runs in CI**: CodeQL, the NuGet audit, zizmor, OpenSSF Scorecard and secretlint report on their own. The agent-specific rule is `Domains_NeverReachCapabilityApis` in `DoctrineTests`: the model is the untrusted input, so a domain reaches a process, a file mutation, code loading, HTTP or native interop only through the ACL that owns that capability.
- **Testing**: xUnit, in three layers. Unit tests use fakes only — a domain test must never know that HTTP or a provider exists. Integration tests exercise real ACL implementations against real files and sandbox endpoints. E2E tests drive the desktop app headless, with the real composition behind the view-model, against a local mock provider server. Aim for 100% coverage; 80% is the minimum.
- **Test selection**: the runner is Microsoft.Testing.Platform, not VSTest. `dotnet test --filter` is rejected — use `--filter-class`, `--filter-method`, `--filter-trait`, or `--filter-query`.
- **The fast loop is a documented command**: a test that starts a process, opens a listener, or builds a composed container carries `[Trait("Category", "Process")]`; everything else does not. `DoctrineTests` rejects both directions, so the boundary cannot drift.

  ```text
  dotnet test eThangAgent.slnx --max-parallel-test-modules 4 --filter-not-trait Category=Process
  ```
- **The loaded shape is a documented command**: the suite runs as three commands, each its own CI job; `eThangAgent.Batch.slnf` is every test project except the two heavyweight ones. `DoctrineTests` holds the filter to the solution, so a new test project cannot join the suite without joining one of the three. Module parallelism is the machine's core count, never a constant: every module spawns child host processes, so four modules on a four-core runner is eight-way oversubscription.

  ```text
  dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules <cores>
  dotnet test tests/eThangAgent.Composition.Tests
  dotnet test tests/eThangAgent.Storage.ACL.Tests
  ```
- **Every test command runs with `--retry-failed-tests 2`, and a retry that passes is a defect to fix**: a run that goes green on retry names the flaky tests in its summary, and those names are the work — a broken test needs the code under it repaired, a flaky one needs the race inside it removed. Make the test deterministic in the same change. `--retry-failed-tests-max-tests` bounds the rerun when one change breaks many tests at once.
- **The check on the check is a number, and it ratchets**: CI collects coverage per test job and fails an assembly below `coverage-baseline.json` (a new assembly must clear the 80% minimum); Stryker mutates the domain projects and fails a trunk push below `mutation-baseline.json`. Both ratchet up only. Regenerate by hand:

  ```text
  dotnet dotnet-coverage collect "dotnet test eThangAgent.slnx --no-build" -f cobertura -o artifacts/coverage/coverage.xml
  dotnet run --project tools/eThangAgent.CoverageGate -- --baseline coverage-baseline.json --report artifacts/coverage/coverage.xml
  dotnet stryker --project eThangAgent.State.Domain.csproj -t mtp   # from tests/eThangAgent.State.Domain.Tests
  ```

- **A property states the contract for arbitrary input.** CsCheck is referenced by `tests/Directory.Build.props`, so every test project inherits it: a property test needs no package reference of its own. The surfaces that carry an invariant — path confinement, the read-only SQL backstop, the atomic hunk applier, journal identity — are properties rather than examples.
- **A surface that accepts arbitrary input is fuzzed.** FsCheck is referenced by `tests/Directory.Build.props` alongside CsCheck, so a fuzz test needs no package reference either. A path, URL, SQL statement, document, or tool argument that a caller or a model supplies is exercised by a property over generated input — arbitrary strings as well as structured ones — and not by a table of examples. The generator widens whenever a class of input reaches the surface that it does not yet produce: a property that only replays cases someone wrote down is an example test with a generator attached.

- **A command is budgeted so a hang is visible**: every build, test or format invocation gets a bounded budget set from the documented measurements — a single test project a few minutes, the whole suite what its three commands measure at plus headroom. A budget of fifteen minutes or more is not patience, it is the absence of feedback: a hung test and a slow one look identical for as long as it lasts. When a budget elapses, find what is blocking rather than re-issuing the same command with a larger number.

- **A wait is a ceiling, never a latency contract**: `TestCeiling.Value` is the only wall-clock bound a test may hold; a test whose subject really is latency declares `[Trait("Category", "LatencyContract")]`. `DoctrineTests` and the `TimedWaitAnalyzer` enforce both halves.
- **A hung test fails instead of stalling the run**: `CeilingTestFramework` gives every test a per-test timeout of `TestCeiling.Value` plus a fixed margin, so a test that awaits something that never settles fails with its own name and a stack trace instead of stopping the module and leaving an orphaned test host behind. A test that declares its own `Timeout` keeps it, and a `LatencyContract` test is exempt.

- **A test runs or is deleted**: a skipped test reports green while asserting nothing. The one exception is an opt-in test — `[Trait("Category", "OptIn")]` plus `OptInTest.SkipUnlessEnabled`, which names the environment variable that turns it on. `DoctrineTests` rejects any other skip.
- **Deadlock vigilance in tests**: a test that can wait forever eventually will. Any test exercising an unbounded or externally-settled await (channels, gates, `TaskCompletionSource`) must have a reachable completion path under the code under test's *current* contract — before running the suite, trace what settles the await. When a contract changes from bounded to unbounded, update every test that relied on the old bound in the same change, asserting the new contract directly rather than scripting the old one. A hung test blocks the whole suite and the agent itself; after fixing the cause, kill the orphaned `testhost` process before rerunning.
- **Never kill a running `eThangAgent.ChildHost` process.** Every agent session runs in its own conversation host, so a host process is a live session — the user's, another agent's, or the one running the command. Killing by image name takes all of them, and no situation makes that the right move. A host reported by `ChildHostLeakGuardFixture` is alive at teardown, and the report names its pid; it is either a test that failed to dispose its session (the fix belongs in that test) or a session that was disposed whose host outlived the bounded teardown wait on a loaded machine. The check observes a presence, not a cause. A host that blocks a rerun is surfaced to the user, who decides. The `ProcessLaunchAnalyzer` fails the build on `Process.GetProcessesByName("eThangAgent.ChildHost")`.
- **The version follows semantic versioning, and a change that alters the app bumps it against the current release version.** `<Version>` in `Directory.Build.props` is read against the version the current release carries — the value on the trunk branch — and bumped when the work alters what the app does: a fix bumps the patch, a new capability bumps the minor, and a breaking change bumps the major. A change that does not alter the app — CI, tests only, documentation only — leaves the version alone. The bump is what cuts a release, so a change that alters the app and leaves the version untouched ships with the next bump instead of its own release.

  **A branch bumps it once.** A branch that already carries the bump for its own work leaves the version alone, however many commits the branch holds: the bump is measured against the current release, not against what the branch has already done. It moves again only when the work turns out to be a bigger kind of change than the bump states — a minor that is really a major — and then it states the bigger kind, never a second increment of the same kind. A pull request that touches `src/` without a bump fails the `version-bump` CI job, and so does a bump that is not higher than the version on `master` - two branches that bump to the same version would ship one release.
- **A release is a tag, and the tag is the version**: `v<version>` on `main` runs the release workflow, which publishes the self-contained `win-x64` archive, attaches it to a GitHub Release and emits the winget manifests; the pack step refuses a tag that disagrees with `<Version>`. CI creates the tag once every check on a commit whose `<Version>` carries no tag yet is green.
- **The package is a portable archive, not an installer**: winget extracts it under `%LOCALAPPDATA%\Microsoft\WinGet\Packages` and puts that folder on PATH; nothing requires elevation.
- **The installer is a script over that archive**: `install.ps1` verifies the published SHA-256, extracts to `%LOCALAPPDATA%\Programs\eThangAgent`, puts it on PATH and creates a Start Menu shortcut. It updates an older install, leaves a current one alone, and refuses to touch one that is running.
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


## Gates and standards

Half of this file is a gate and half is a standard, and the difference matters when you are
deciding whether to argue with a rule or satisfy it.

- **Gates** fail mechanically and name what to fix: the build's analyzers, `dotnet format`,
the pre-commit hook, the CI jobs, `DoctrineTests`, the `TimedWaitAnalyzer` and the
`ProcessLaunchAnalyzer`. Where a bullet above says a rule is enforced, the check is the
source of truth and this file is its summary.
- **Standards** are judgment the harness cannot check: seams over commitments, strict
correctness at the boundaries, reversibility, mechanical solutions first, proven libraries,
immutability, error handling, tool design, deadlock vigilance, and preferring tools over
scripts. They are held by review, not by a test.

## Where the rest lives

[README.md](README.md) carries the narrative: the overall goal, the guiding philosophy, the
architecture principles, the desktop startup behaviour, the packaging, and the glossary.
