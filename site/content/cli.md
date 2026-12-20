---
title: CLI commands
summary: Launcher commands, service options, path rules, and exit codes.
group: Reference
order: "01"
---

Use `ethang-agent` to open the desktop, print HTTP API instructions, print its version, or check a workspace UI. The launcher rejects unknown switches and extra arguments instead of ignoring them.

## Launcher commands

| Command | Result |
| --- | --- |
| `ethang-agent` | Open the workspace launcher |
| `ethang-agent <workspace>` | Open that directory as a workspace |
| `ethang-agent --api` | Print the API executable path, startup command, OpenAPI address, and request overview |
| `ethang-agent --ui-check <workspace>` | Compile the workspace's `.ethang/ui` source without opening a window |
| `ethang-agent --version` | Print the version this deployment carries |
| `ethang-agent --help` | Print usage |

`--ui-check=<workspace>` is also accepted.

## Workspace paths

A workspace path can be absolute, relative to the current directory, or start with `~/` for your user profile. The launcher refuses a path that does not identify a directory.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | The command succeeded |
| `1` | The desktop could not launch, or the workspace UI did not compile |
| `2` | The command line was refused |

A command-line refusal prints `[Code] message` to stderr, followed by usage.

## HTTP service options

`ethang-agent --api` prints the exact path of the service executable beside the launcher. That executable accepts:

| Option | Meaning |
| --- | --- |
| `--port <n>` | Bind port `1` through `65535`; overrides the stored `api_port` preference |
| `--database <path>` | Serve the specified app database |
| `--token <value>` | Require `Authorization: Bearer <value>` on every request |

If neither the command nor the stored preference supplies a port, the service uses `8787`. It binds only `127.0.0.1`.

After the service starts listening, it prints one line to stdout. With the default port, that line is:

```text
listening http://127.0.0.1:8787/
```

Read the printed line rather than assuming the port. The service runs until you stop it with Ctrl+C or stop the process. A launch refusal exits with code `2` and prints `[Code] message` to stderr.

See [CLI and HTTP API](/docs/cli-and-api) for endpoints, streaming responses, and authentication.
