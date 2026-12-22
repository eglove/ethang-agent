# Assurance Case

This document argues that eThang Agent meets its security requirements. It
states the requirements, the threat model, the trust boundaries, the design
principles applied, and how each common implementation weakness is countered
and checked.

## Security requirements

1. **The model is untrusted input.** A prompt injection cannot escape the
   grants of a session, reach outside the workspace, or run something the user
   did not give the session permission to run.
2. **A session's grants bound every tool call.** A tool the session was not
   granted is not offered to the model and is refused if it is asked for.
3. **A workspace is confined to its root.** A path that resolves outside the
   workspace is refused, not clamped.
4. **Secrets are encrypted at rest.** Every credential the application stores
   is encrypted with Windows DPAPI at current-user scope before it is written
   to the application database.
5. **Nothing leaves the machine except what the user configured.** No telemetry,
   no analytics, no account.
6. **A release is verifiable.** Every release carries its checksum, its SBOM,
   and a build provenance attestation bound to the workflow run and commit
   that produced it.

The [privacy policy](PRIVACY.md) states what the application stores and what
leaves the machine.

## Threat model

The adversary is anything the harness did not author: a model provider's
output, a web page the agent fetches, a document it reads, an MCP server the
user adds, a skill, workflow, or workspace UI a workspace carries, and the
supply chain that builds the harness.

- **Prompt injection.** A model is steered by content it reads. The harness
  answers with grants, tool contracts, and confined capabilities rather than
  trusting the model's intent.
- **Tool misuse.** A tool call is validated at the boundary: required
  parameters are required, types are exact, unknown input is rejected, and a
  failure comes back to the model as a tool result.
- **Path traversal.** Every path a tool resolves goes through the workspace
  resolver, which refuses anything outside the workspace root.
- **Command injection.** External processes are spawned directly with argument
  arrays; there is no shell intermediary.
- **SQL injection.** Queries are parameterized, and the read-only backstop
  refuses a write through a read-only connection.
- **SSRF.** Network access goes through the web ACL, which is the one place a
  URL is fetched.
- **Malicious MCP server, skill, workflow, or workspace UI.** Each is loaded
  through its ACL and runs with the grants it was given.
- **Supply chain.** Actions are pinned by commit SHA, NuGet packages are
  audited for known vulnerabilities, and the release is attested.
- **Credential leakage.** Secrets are encrypted with DPAPI and `secretlint`
  gates the repository.

## Trust boundaries

- **Model ↔ harness.** The model's output is untrusted input. Tool contracts
  validate it, grants bound what it can reach, and the domain decides.
- **Harness ↔ operating system.** Every file, process, and network capability
  sits behind an anti-corruption layer the domain owns. A domain reaches a
  capability only through that layer; `DoctrineTests` enforces it.
- **Harness ↔ network.** A provider's wire format, a web page, and an MCP
  server each sit behind their own ACL.
- **Workspace ↔ application database.** Opening a workspace writes nothing into
  it; the application's state lives in its own database.

## Secure design principles applied

- **Least privilege.** A session gets the grants it was given and no more; a
  workflow job declares the permissions it needs; the model is offered only the
  tools its grants allow.
- **Complete mediation.** Every tool call passes through the domain and its
  grant policy before it reaches a capability.
- **Defense in depth.** The boundary is checked by the domain, by analyzers at
  build time, by CodeQL, by the property tests, and by the release pipeline.
- **Fail closed.** A path outside the workspace is refused; a write through the
  read-only SQL backstop is refused; an unknown input is rejected.
- **Economy of mechanism.** One resolver for paths, one ACL per capability, one
  place a URL is fetched, one place a process is spawned.

## Common implementation weaknesses countered

| Weakness | Counter | Check |
| --- | --- | --- |
| Path traversal | `WorkspacePathResolver` refuses anything outside the root | Property test over arbitrary paths |
| Command injection | Processes are spawned with argument arrays, no shell | `DoctrineTests` capability rule |
| SQL injection | Parameterized queries; read-only backstop | Property test over SQL text |
| Unsafe deserialization, XXE | Document ACLs parse through vetted libraries | CodeQL |
| SSRF | One web ACL is the only URL fetcher | CodeQL |
| Credential leakage | DPAPI at current-user scope; `secretlint` | CI lint job |
| Supply chain | Actions pinned by SHA; NuGet audit; Dependabot | CI jobs |
| Unreviewable binary artifacts | No binaries in the repository | Scorecard Binary-Artifacts |

## Verification

Each claim is checked mechanically, not by assertion:

- the property tests under `tests/` state the invariants over arbitrary input;
- `DoctrineTests` enforces the capability boundary and the test-tier boundary;
- the build treats every analyzer diagnostic as an error;
- CodeQL analyzes the source with the extended query set on every push and pull
  request;
- the NuGet audit fails on any known-vulnerable package, direct or transitive;
- the release workflow attests the archive and attaches the attestation, the
  checksum, and the SBOM to the release.
