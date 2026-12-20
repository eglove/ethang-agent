---
title: CLI commands
summary: Every switch the ethang-agent launcher accepts.
group: Reference
order: "01"
---

The launcher accepts at most one argument, except `--ui-check`, which takes the workspace it compiles. A second argument anywhere else is a named refusal rather than a silently ignored token.

## Commands

| Command | What it does |
| --- | --- |
| `ethang-agent` | Open the desktop on its workspace launcher |
| `ethang-agent <workspace>` | Open the desktop on that directory |
| `ethang-agent --api` | Print how another agent starts the HTTP API and reads its OpenAPI document |
| `ethang-agent --ui-check <workspace>` | Compile the workspace's `.ethang/ui` source and print the compiler's answer |
| `ethang-agent --help` | Print the usage |

`--ui-check=<workspace>` is accepted as one argument too.

## The workspace argument

The path may be absolute, relative to the current directory, or start with `~/` for the user profile. A path that is not a directory is refused rather than opened.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Success |
| 1 | The desktop could not be launched, or the workspace UI did not compile |
| 2 | The command line was refused; the reason is on stderr as `[Code] message` |

## The API service

The service executable sits beside the launcher and takes its own switches:

| Switch | Meaning |
| --- | --- |
| `--port <n>` | The port to bind, 1-65535; overrides the stored `api_port` preference |
| `--database <path>` | The database to serve |
| `--token <value>` | Require `Authorization: Bearer <value>` on every request |

Once it is accepting requests it prints one line on stdout:

```text
listening http://127.0.0.1:7350/
```text

Read that line for the address actually bound. The service binds `127.0.0.1` only. It serves until it is stopped: Ctrl+C, or killing the process. Exit code 2 means the launch was refused, and the reason is on stderr as `[Code] message`.
