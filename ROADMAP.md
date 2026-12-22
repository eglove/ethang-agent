# Roadmap

What the project intends to do over the next year, and what it does not intend
to do. The [README](README.md) states what the project is for and the direction
it takes; this page states where the work is now.

## Where the work is

- **The winget package.** The release workflow emits the manifests for every
  release. The first submission to `microsoft/winget-pkgs` is a pull request made
  by hand; once its token is set, later releases update the package themselves.
- **A workspace that carries its own tools.** `.ethang/ui` holds a project's own
  interface and `.ethang/workflows` its own workflow scripts, both versioned with
  the project and both reachable from workspace settings.
- **A session without the window.** `ethang-agent --api` prints how another agent
  starts the HTTP service and reads its OpenAPI document, so a local program can
  open and drive a session.
- **The documentation site.** `site/` is built and deployed from CI on every push
  to a trunk branch, and a change that alters what the harness does updates it in
  the same change.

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
