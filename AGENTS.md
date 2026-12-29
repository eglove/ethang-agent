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

- **Seams over commitments** - an implementation behind a seam is replaceable without touching domain code.
- **Strict correctness at the boundaries** - inputs crossing into the domain are validated completely: required parameters are required, types are exact, unknown input is rejected, and nothing is silently coerced, defaulted, or clamped. An exception is acceptable only as a named decision that carries its reasoning.
- **Reversibility by construction** - never foreclose an alternative frontend, platform, provider, storage engine, or orchestration topology; choose the seam.
- **Lean, event-driven operations** - stream instead of loading, and don't hold what you're not using.
- **DDD** - organize around business domains, not technical concerns. Enforce consistency through aggregate roots, and communicate cross-domain side effects through domain events.
- **CQRS** - commands mutate state and return nothing, going through domain logic, validation, and specification evaluation; queries return data with no side effects.
- **Specification pattern** - business rules and validation logic live in composable Specification objects evaluated against domain objects before mutations are applied.

## Development Conventions

- **No shell intermediary**: repo automation is plain `dotnet` CLI invocations, and anything the harness itself executes is C#. A script committed to the repo is PowerShell when a person runs it directly.
- **Formatting & analyzers**: the build enforces analyzers as errors; CI verifies `dotnet format eThangAgent.slnx --verify-no-changes --severity warn`. Apply with `dotnet format eThangAgent.slnx`.
- **The documentation site**: `pnpm --dir site run check` typechecks, tests and builds it, which prerenders every page and fails on a broken internal link; CI runs the same command and deploys a trunk push. A change that alters what the harness does updates the pages under `site/content` in the same change.
- **Test commands**: the fast loop is `dotnet test eThangAgent.slnx --max-parallel-test-modules <cores> --filter-not-trait Category=Process`; the full suite is the three commands CI runs:

  ```text
  dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules <cores>
  dotnet test tests/eThangAgent.Composition.Tests
  dotnet test tests/eThangAgent.Storage.ACL.Tests
  ```

  Every test command runs with `--retry-failed-tests 2`; a retry that passes names a flaky test to make deterministic in the same change.
- **Property and fuzz tests**: a property states the contract for arbitrary input, and a surface that accepts arbitrary input is fuzzed. CsCheck and FsCheck are inherited by every test project; property and fuzz tests carry `[Trait("Category", "Property")]`, and `property-coverage-baseline.json` ratchets the line coverage the property run reaches over the production assemblies the baseline names, rising only to a total two consecutive master runs both reached; its scope changes only when the baseline's `assemblies` list is edited. The generator widens whenever a new class of input reaches the surface.
- **A command is budgeted from the documented measurements**: a single test project a few minutes, the whole suite what its three commands measure at plus headroom.
- **Version**: a change that alters the app names its release with one `release:` label on the pull request — `release:patch` for a fix, `release:minor` for a new capability, `release:major` for a breaking change, `release:none` for a change that ships in no release of its own. The tag job on master computes the next version from the last tag and the labels merged since it, and tags the release; no branch edits `<Version>`.
- **Every change leaves the build green and the tree clean**: a task is not done while the build fails, a test fails, or `git status --porcelain` shows output.
- **Work happens on a branch, and reaches `master` through a pull request.** Cut `feat/…`, `fix/…`, `ci/…` or `docs/…` off `master`, push the branch, and open the pull request; it enters the merge queue and is merged squashed.
- **Comments describe code, never decisions.** A comment states what the code does and what it guarantees — preconditions, units, invariants, non-obvious mechanics — never why a design was chosen, what was rejected, or what a future editor must do. Legacy comments that carry a decision are removed, not updated.
- **Immutability**: domain models prefer immutability — records, init-only properties, copy constructors.
- **Error handling**: result types, not exceptions, for expected domain failures; exceptions are for infrastructure and programmer error.
- **Tool design**: tools demand strictly correct input, and a tool error comes back to the model as a tool result so it can self-correct. Model-facing output uses explicit format contracts documented verbatim in the tool's description.
- **Performance**: hot paths go through in-process hosting where possible and per-call process spawns are avoided; stream over loading; keep steady-state memory small.
- **Deadlock vigilance in tests**: a test exercising an unbounded or externally-settled await must have a reachable completion path under the code under test's current contract; when a contract changes from bounded to unbounded, update every test that relied on the old bound in the same change.


## Gates and standards

Half of this file is a gate and half is a standard, and the difference matters when you are
deciding whether to argue with a rule or satisfy it.

- **Gates** fail mechanically and name what to fix: the build's analyzers, `dotnet format`,
the pre-commit hook, the CI jobs, `DoctrineTests`, the `TimedWaitAnalyzer` and the
`ProcessLaunchAnalyzer`. The check is the source of truth and this file is its summary.
- **Standards** are judgment the harness cannot check: seams over commitments, strict
correctness at the boundaries, reversibility, immutability, error handling, tool design,
and deadlock vigilance. They are held by review, not by a test.

## Where the rest lives

[README.md](README.md) carries the narrative: the overall goal, the guiding philosophy, the
architecture principles, the desktop startup behaviour, the packaging, and the glossary.
