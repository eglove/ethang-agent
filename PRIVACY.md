# Privacy Policy — eThang Agent

**Applies to:** eThang Agent, the desktop application and the `ethang-agent` command.
**Effective:** 2026-12-13
**Source:** https://github.com/eThang-Org/ethang-agent

eThang Agent runs entirely on your own computer. It has no account system, no server operated
by its author, and no telemetry. The only data that leaves your machine is what you direct it
to send to a model provider or service you configure.

## What it stores on your machine

The application keeps one SQLite database at `%LOCALAPPDATA%\eThangAgent\eThangAgent.db`.
It contains:

- conversations and the messages exchanged with the model;
- the workspaces you have opened, and the recent-workspace list;
- agent and session state, including status and usage records;
- records of the commands and tools the agent ran, and the files it claimed;
- workflow definitions, runs, steps and reviews;
- state keys and their transitions;
- MCP server definitions and their OAuth tokens;
- your preferences, including the retention window.

Nothing is written into the workspaces you open.

## Credentials

Every secret the application stores — the OpenRouter API key, the OpenRouter management key, the
Cloudflare account ID and API token, and the OAuth access and refresh tokens for MCP servers you
add — is encrypted with Windows DPAPI at current-user scope before it is written to the
application database. Only the Windows user who entered a secret can decrypt it, and the
ciphertext never leaves that user's profile.

## What leaves your machine

Only what you configure it to send:

- **Your model provider.** Conversations, model instructions, message history, tool definitions
  and session identifiers are sent to OpenRouter, to Cloudflare Workers AI, or to a local model
  server on your machine, depending on which you configure. Requests to OpenRouter carry
  attribution headers identifying the application: a repository URL, the application name, and
  a category.
- **MCP servers you add.** Tool calls and their results are sent to the servers you configure.
- **Web pages the agent fetches**, when a web tool is used. The URL requested is sent to that
  site.
- **The skills directory** at skills.sh, when you search it.
- **Language-server downloads**, when you install a language server.
- **A local HTTP API**, when you start it, which listens on your machine.

Your provider's own privacy policy governs what it does with what it receives.

## What it does not do

- No telemetry, analytics, crash reporting or usage reporting is sent to the author or to
  anyone else.
- No account is created and no identifier is assigned.
- Nothing is transmitted until you configure a provider and start a conversation.

## Retention and deletion

Records are kept for **30 days by default**, after which a retention sweep removes them. The
window is configurable in settings. The sweep covers conversation transcripts, agent events and
usage records, command runs, state keys with their events and transitions, watchdog events,
workflow run history and reviews, MCP decisions, and archived tool output. Records that are
current state rather than history — workflow definitions, preferences, MCP servers and their
OAuth tokens, installed skills, workspace identities, the recent-workspace list, file claims,
the model catalog cache and migration reports — are kept until you change or delete them.

To delete everything, close the application and delete `%LOCALAPPDATA%\eThangAgent`.
Uninstalling removes the application; your data directory is yours to remove separately.

## Your choices

You choose the provider, the credentials, the workspaces and the MCP servers. A stored
credential can be removed from settings at any time, which deletes it from the database.

## Children

eThang Agent is a developer tool and is not directed at children.

## Changes

Changes to this policy are made in the repository's history, which is public.

## Contact

Open an issue at https://github.com/eThang-Org/ethang-agent/issues.
