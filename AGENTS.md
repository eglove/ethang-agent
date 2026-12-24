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
- **Packaging & wiring** - each domain and each ACL is its own project; dependency injection wires implementations at the composition root; domains depend only on interfaces and contain no DI container references.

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


## Where the rest lives

[README.md](README.md) carries the narrative: the overall goal, the guiding philosophy, the
architecture principles, the desktop startup behaviour, the packaging, and the glossary.
