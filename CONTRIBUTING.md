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
4. A pull request is merged by the workflow once every check on it is green.
   It is squashed, so one pull request is one commit on `master`.

## Requirements for an acceptable change

- **The build is green.** `dotnet build` succeeds with no warnings: the
  repository treats every warning as an error.
- **The tests pass.** Run the suite the way CI does:

  ```text
  dotnet test --solution eThangAgent.Batch.slnf --max-parallel-test-modules 4 --retry-failed-tests 2
  dotnet test tests/eThangAgent.Composition.Tests --retry-failed-tests 2
  dotnet test tests/eThangAgent.Storage.ACL.Tests --retry-failed-tests 2
  ```

  A test that passes only on a retry is a flaky test, not a pass: make it
  deterministic in the same change.
- **New behavior has tests.** A change that adds or alters behavior adds or
  alters the tests that state it. A bug fix carries the test that would have
  caught it.
- **A property states the contract for arbitrary input.** The surfaces that
  carry an invariant — path confinement, the read-only SQL backstop, the
  atomic hunk applier, journal identity — are tested as properties rather than
  examples.
- **A surface that accepts arbitrary input is fuzzed.** A parser, resolver, or
  validator fed by a caller or a model is exercised with FsCheck over generated
  input — arbitrary strings included — rather than a table of examples, and the
  generator widens when a class of input reaches the surface that it does not
  yet produce. FsCheck is referenced by `tests/Directory.Build.props`, so a
  fuzz test needs no package reference of its own.
- **Formatting is mechanical.** `dotnet format eThangAgent.slnx` applies it and
  `dotnet format eThangAgent.slnx --verify-no-changes --severity warn` verifies
  it. `.editorconfig` is the coding standard for C#, and the analyzers run at
  build time with every diagnostic escalated to an error.
- **Comments describe code, never decisions.** A comment states what the code
  does and what it guarantees. Why a design was chosen belongs in the change
  that made it.
- **The documentation follows the change.** A change that alters what the
  harness does updates the pages under `site/content` in the same change.
- **The database is the only artifact.** A change that would write a file to
  the user's machine — a config file, a cache, a scratch file — is the wrong
  design; state belongs in the application database.
- **Commits follow Conventional Commits.** `type(scope): description`, with a
  type from the fixed set (feat, fix, docs, style, refactor, perf, test, build,
  ci, chore, revert).

## License

By contributing, you agree that your contributions are licensed under the
[MIT License](LICENSE).
