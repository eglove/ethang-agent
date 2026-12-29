# Contributing to eThang Agent

eThang Agent is built in the open under the MIT license. Bug reports, fixes,
documentation corrections, and proposals are welcome through GitHub issues and
pull requests.

## Before you start

Open an issue for anything that changes behavior, adds a tool or a skill, or
touches the release pipeline. A small fix — a typo, a failing test, a broken
link — can go straight to a pull request.

Security reports do not go in the issue tracker: follow [SECURITY.md](SECURITY.md).

## The change process

1. Open an issue describing what should be true and why.
2. Branch or fork, and make the change.
3. Open a pull request. CI builds the solution, runs the test suite, the
   coverage gate, the mutation gate, the NuGet audit, CodeQL, MegaLinter, and
   the documentation site build.
4. The workflow approves a pull request it did not open once every check on it is
   green; a pull request the workflow opened is approved by the maintainer. The
   approval arms auto-merge, which adds the pull request to the merge queue. The
   queue builds the pull request on the latest `master` with the pull requests
   ahead of it, runs the required checks on that merge group, and merges it
   squashed, so one pull request is one commit on `master`.

## Running the gates locally

The build enforces the analyzers as errors; CI runs the rest. These commands reproduce them:

```text
dotnet format eThangAgent.slnx --verify-no-changes --severity warn
dotnet test eThangAgent.slnx --max-parallel-test-modules <cores> --filter-not-trait Category=Process
dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules <cores>
dotnet test tests/eThangAgent.Composition.Tests
dotnet test tests/eThangAgent.Storage.ACL.Tests
dotnet test --solution eThangAgent.slnx --filter-trait Category=Property
pnpm --dir site run check
```

Regenerate the coverage and mutation baselines by hand:

```text
dotnet dotnet-coverage collect "dotnet test eThangAgent.slnx --no-build" -f cobertura -o artifacts/coverage/coverage.xml
dotnet run --project tools/eThangAgent.CoverageGate -- --baseline coverage-baseline.json --report artifacts/coverage/coverage.xml
dotnet stryker --project eThangAgent.State.Domain.csproj -t mtp   # from tests/eThangAgent.State.Domain.Tests
```

The property coverage baseline (`property-coverage-baseline.json`) is regenerated with `dotnet run --project tools/eThangAgent.CoverageGate -c Release -- --property-baseline property-coverage-baseline.json --report artifacts/coverage/property.xml --update` over the Property-trait run's report. Its `assemblies` list names the production assemblies the total is measured over; adding an assembly there and running `--update` widens the scope.

## Requirements for an acceptable change

The conventions every change is held to are the README's [Development
Conventions](README.md#development-conventions): the build, the three test
commands, the coverage and mutation gates, formatting with `dotnet format`, the
property and fuzz tests, the documentation site, and the rules about comments
and the database. CI checks them on every pull request.

Two requirements are specific to a contribution:

- **New behavior has tests.** A change that adds or alters behavior adds or
  alters the tests that state it. A bug fix carries the test that would have
  caught it. A test that passes only on a retry is a flaky test, not a pass:
  make it deterministic in the same change.
- **Commits follow Conventional Commits.** `type(scope): description`, with a
  type from the fixed set (feat, fix, docs, style, refactor, perf, test, build,
  ci, chore, revert).

## License

By contributing, you agree that your contributions are licensed under the
[MIT License](LICENSE).
