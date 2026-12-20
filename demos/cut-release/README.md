# Cut release

A maintainer's workspace: a small billing library, a release panel and the workflow that cuts
a release.

## What is in here

- `.ethang/ui/Main.cs` - the release panel. It reads the branch, the working tree and the
  workflow journal through the workspace's own seams and shows them in the workspace's UI tab.
- `workflows/cut-release.cs` - the workflow. Branch, log and version are steps; the changelog
  is a session; landing the file and tagging the commit are steps.
- `src/Acme.Billing/`, `VERSION`, `CHANGELOG.md` - the project the workflow acts on.

## Opening it

The demo is plain files, so it is not a git repository on its own and it has no journal yet.
Materialize it into a throwaway directory first:

```
dotnet run --project tools/eThangAgent.Demos -- materialize demos/cut-release %TEMP%\cut-release
ethang-agent %TEMP%\cut-release
```

Materializing copies the files, makes the directory a git repository with history and a
working tree, and records one completed run of the workflow in the app database. That run is
seeded rather than executed: the panel has a journal to read with no provider key and no
tokens spent.

## The screenshot the docs show

```
dotnet run --project tools/eThangAgent.Demos -- shot %TEMP%\cut-release site/public/images/use-cases/workspace-anatomy.png files 560 workflows/cut-release.cs
dotnet run --project tools/eThangAgent.Demos -- shot %TEMP%\cut-release site/public/images/use-cases/release-workflow.png workflows 560
dotnet run --project tools/eThangAgent.Demos -- shot %TEMP%\cut-release site/public/images/use-cases/release-panel.png ui 380
```

The arguments after the PNG are the tab to open, the window height, and a file to open in the
Files viewer. It renders the desktop's own window over this workspace's real seams at twice the
prose width.
