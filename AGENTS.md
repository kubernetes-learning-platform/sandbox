# AGENTS.md: sandbox

Instructions for AI coding agents working in this repository. `CLAUDE.md` is a symlink to this file, so Claude Code reads the same instructions.

## What this repo is

Everything that runs a sandbox for kubernetes-learning-platform, a live Kubernetes lab with an optional AI helper. Each session gets its own disposable sandbox: three Sysbox node machines running k3s, plus a workstation for the learner's shell and the harness (ADR 0004).

| Project | What it is | Ships as |
|---|---|---|
| `KubernetesLearning.EnvManager` | `envmgr`: a daemon under systemd on the course VM. Sandbox lifecycle (warm pool, capacity cap, lifetime limit, re-adoption) in one reconcile loop, the RabbitMQ consumers, the harness relay, one gRPC service for `api` | Binary → GitHub Releases |
| `KubernetesLearning.Harness` | Native AOT program inside every sandbox: exec, PTY, files, faults, scenario checks, Kubernetes and Docker watchers, topology, traffic probe | Binary → GitHub Releases, baked into the sandbox template |
| `KubernetesLearning.SandboxClient` | The client `api` uses: `ISandboxSession`, plus `FakeSandboxSession`, a scripted cluster | NuGet → GitHub Packages |
| `KubernetesLearning.Sbx` | Dev CLI: `sbx create \| list \| exec \| watch \| destroy` | Not shipped |

Providers: `SysboxProvider` (per session a Docker network, three node containers and a workstation container, all under Sysbox; the staging sandbox host, `oracle`, now, and the course VM if it has no KVM), `QemuProvider` (a QEMU/libvirt VM per session with the nodes inside; the course VM if it has KVM, tested on a home Proxmox server) and `ProcessProvider` (the harness as a plain process, for tests and quick runs). Which one the course VM runs is OPEN until platform#6.

- **Owner:** Filip.
- **Status:** in progress. `SandboxClient` has `ISandboxSession`, its factory, `AddSandboxClient` and the fake with its `steady`, `rollout`, `crashloop` and `node-down` scripts (sandbox#7, sandbox#17), its boot stages and its terminal (sandbox#28); the harness has its connection and exec on the workstation (sandbox#8) and on nodes, and `ClusterBootstrap` (sandbox#14); `envmgr` has its gRPC service, the `/harness` endpoint, the relay, the state store and the process provider (sandbox#9); `SandboxClient` has the real `SandboxSession` and `EnvironmentManagerClient`, and `sbx` drives `envmgr` through them (sandbox#10); `images/` has the node and workstation images (sandbox#12, sandbox#13), and `SysboxProvider` makes sandboxes from them (sandbox#15), which `envmgr` adopts again after a restart (sandbox#16). There are no tests yet.
- **Design:** `README.md` here, ARCHITECTURE §4.2, §4.3 and §10, and ADR 0003 and ADR 0004 in the `docs` repo. Where they disagree, the `docs` repo wins.

## Layout

```
sandbox/
├── src/
│   ├── KubernetesLearning.EnvManager/     # envmgr: Grpc/, Relay/, Lifecycle/, Providers/{Process,Sysbox}/, Diagnostics/; later Queue/, Providers/Qemu/
│   ├── KubernetesLearning.Harness/        # harness, Native AOT: Hosting/, Transport/, Handlers/, Processes/, Cluster/, Diagnostics/; later Faults/, Watch/, Topology/, Traffic/, Native/
│   ├── KubernetesLearning.SandboxClient/  # ISandboxSession, the factory and AddSandboxClient, Fakes/, Fakes/Scripts/, Fakes/Terminals/, Real/
│   ├── KubernetesLearning.Sbx/            # sbx, the dev CLI: Cli/
│   └── Shared/                            # Attempt.cs, compiled into the harness, envmgr and SandboxClient
├── tests/                                 # from Milestone 2 or 3: SandboxClient, EnvManager, Harness and Integration tests
├── images/
│   ├── node/                              # the node machine: systemd, sshd, k3s
│   ├── workstation/                       # the workstation container for the Sysbox provider
│   ├── base/                              # Packer (QEMU builder) → the qcow2 sandbox template
│   └── scenarios/                         # demo-web, traffic-probe
├── scripts/                               # image builds
├── KubernetesLearning.Sandbox.slnx
├── global.json                            # SDK 10.0
├── nuget.config                           # nuget.org, plus GitHub Packages for KubernetesLearning.*
├── Directory.Packages.props               # package versions, including KubernetesLearning.Contracts
├── Directory.Build.props                  # copy from platform/lint, like .editorconfig; .lint-sync records the commit
└── .github/workflows/                     # ci.yml: platform's dotnet-ci action, plus the harness AOT publish;
                                           # pr.yml: the PR checks;
                                           # contracts-bump.yml, lint-sync.yml: the update bot;
                                           # release.yml: platform's sandbox-release on pushes to main
```

## Build and check

The solution is `KubernetesLearning.Sandbox.slnx`, with SDK 10.0 pinned in `global.json`. There are no tests yet. Before saying a change is done, run what CI runs:

- `dotnet format --verify-no-changes`
- `dotnet build -c Release`
- `../platform/lint/sync.sh --check .`, with `platform` at the commit in `.lint-sync`
- the harness as Native AOT: `dotnet publish src/KubernetesLearning.Harness -c Release -r <rid>`. CI publishes linux-x64 and linux-arm64 on native runners; AOT can't cross-compile from macOS, so locally use `-r osx-arm64` to check the AOT build.

CI (`.github/workflows/ci.yml`) reports `CI / .NET`, `CI / Native AOT (linux-x64)` and `CI / Native AOT (linux-arm64)`, and `pr.yml` reports `PR / Title`; the `main` ruleset requires all four by job name. **The dev loop.** Local development runs no VMs: quick runs use `envmgr` with `Provider=Process` and `sbx`. A `feat` or `fix` merge publishes a release, and `infra` deploys every release to the staging sandbox host, `oracle`, an arm64 Oracle Cloud VM (ADR 0006 §6): it installs it, checks it with `sbx list`, and puts the previous release back if the check fails. Only released versions reach `oracle`. There, `ssh oracle sbx …` drives `envmgr`, and `journalctl -u envmgr` has its log. `oracle` runs `Provider=Sysbox`. The README's Dev loop section has the commands, including a redeploy by hand.

**Lint configs.** `.editorconfig`, `Directory.Build.props` and `.lint-sync` are copies from `platform/lint/`: every warning is an error, `AnalysisLevel=latest-recommended`, and code style is enforced on build and by `dotnet format`. Don't edit them here; change `platform/lint/` instead, and CI fails a hand edit. Build settings for this repo go in the `.csproj` files or a nested `Directory.Build.props` that imports the root one. They were made with `lint/sync.sh --dotnet`. Projects fresh from `dotnet new` don't pass as generated: run `dotnet format` once, because the templates ship CRLF line endings and a byte order mark, then seal the template's types and add their access modifiers.

## Code rules

- **AOT safety in the harness.** No reflection-based serialization: `System.Text.Json` uses source-generated contexts. No `dynamic`, no `Activator.CreateInstance` on unknown types, no `Assembly.Load`. Trim and AOT warnings are errors.
- **Kubernetes watches.** `KubernetesClient.Aot` has no watch support and no kubeconfig loading. Watch through `kubectl get <kind> -A -w --output-watch-events -o json` subprocesses.
- **Processes.** Never call `fork()` from .NET. PTYs use `openpty` through `LibraryImport` P/Invoke.
- **Harness transport.** WebSocket only, for every provider. The first frame is `Hello{sandboxId, token, version}`, and `envmgr` rejects anything before a valid token. Keep the harness endpoint tiny: it runs on the VM host, next to the stack, and is the only address a sandbox can reach. In the harness, only the send loop writes to the socket while the connection runs (a close frame is written after it has stopped), and handlers send only through the `HarnessConnection` their request came in on, so nothing from a dropped connection reaches the next one. Commands run with no shell, `argv[0]` is resolved by the harness (never from its own folder or working directory), and they never see the `Harness__*` variables. Every child process starts through `ChildProcess.Prepare`, which keeps both rules. The README's Harness section lists the timeouts and limits.
- **Commands on nodes.** `SshCommand` runs them as `ssh <node> <argv>`, only for a name in `Harness__Nodes`, with every argument quoted, because ssh gives the node's shell one string. An exit code of 255 means a lost node only when ssh's debug log shows no exit status; never decide it from stderr.
- **Cluster readiness.** `ClusterBootstrap` reports `READY` or `FAILED` once and resends it on every connection. A cluster that was up once never becomes `FAILED`, because scenarios stop nodes on purpose. With no `Harness__Nodes` (the process provider) it does nothing, so a local harness never runs `kubectl` against your own cluster.
- **Isolation.** No secrets or API keys enter a sandbox; it gets only its own one-time token. Nothing is downloaded at runtime: every image is baked into the template. Nodes and workstations run under Sysbox, never `--privileged`. The learner has no sudo and no Docker access on the workstation, and only the `harness` user can read the token (ADR 0004 §3).
- **api link drops.** The `Connect` stream breaks whenever `envmgr` restarts. A dropped api stream must not close the harness connection, and a reattach triggers a `SnapshotRequest`.
- **envmgr's relay.** `/harness` is the only thing served on `Harness__Listen`, and the gRPC service only on `Grpc__Listen`. `HarnessRelay` relays frames unchanged but checks their direction against the proto. One harness connection per sandbox (a second one is refused) and one `Connect` (a new one replaces the old one, which ends with `ABORTED`). Buffers: 256 frames for the harness, then `Connect` waits; 1024 for `api`, then the oldest are dropped. On `envmgr`'s side too, only the send loop writes to the socket while a harness connection runs. The README's envmgr sections list the limits and status codes.
- **Tokens and state.** A sandbox's token is minted at create and lives until destroy. `envmgr` keeps only its SHA-256, in `StateDir/sandboxes/<id>.json` (`0600`), compares in constant time and never logs the token or its hash. Check a sandbox ID with `SandboxIds.IsValid` before it reaches a path, a log line or a provider. The process provider starts the harness with a cleared environment: only `PATH`, `HOME`, `USER`, `LOGNAME`, `LANG`, `TMPDIR` and `DOTNET_ROOT`, plus its three `Harness__*` settings, so none of `envmgr`'s settings reach a sandbox. Destroy isn't done until the provider has really stopped the sandbox; if it can't, the sandbox stays `DESTROYING` and `DestroySandbox` retries.
- **Work queue.** Manual acks, redeliveries handled idempotently by `requestId`, the result published before the ack, never more than `Sandbox__MaxConcurrent`. Only start and teardown use the queue; the harness never touches it.
- **Lifecycle.** libvirt (or Docker) is the source of truth for which sandboxes exist; the state dir holds only tokens and IP leases. After a restart, `SandboxRegistry` adopts running sandboxes instead of recreating them, through `ISandboxProvider.Adopt`, but only when the state file says `finished`. One whose create never finished is destroyed, since nobody has its ID; don't judge that by its containers, because Docker finishes starting them without `envmgr`. An adopted sandbox is `BOOTING` until its harness redials. Failed creates don't leak sandboxes, qcow2 overlays, IP leases, tokens or cloud-init seeds.
- **SandboxClient.** `api` sees only `ISandboxSession`, `ISandboxSessionFactory` and `AddSandboxClient`, and the README shows how it uses them. Adding a member is fine; changing or removing one breaks `api` and needs a `!` PR title. Frames go out as copies, never as objects the fake or the session keeps changing. The fake's UIDs come from the sandbox ID, and its edge IDs are `<type>:<from_id>:<to_id>` with `owns`, `runs_on`, `routes_to`, `selects`, `mounts` or `uses`, which the harness's topology must match. A new fake script goes in `Fakes/Scripts/` and `FakeScripts`, and the README's table. Every script boots through `FakeBoot` first, which sends each `ClusterPhase` the harness will. The fake's terminal (`Fakes/Terminals/`) reads the script's cluster, so it never disagrees with the topology, and it says so when a command didn't run; don't make it pretend. `ISandboxTerminal` returns refusals as an `Error` and never throws for them; the real one comes with sandbox#29. The real `SandboxSession` matches replies by `request_id`, redials with backoff and full jitter after any drop, `ABORTED` included, and stops only when `envmgr` says the sandbox doesn't exist, which ends `State`. It never throws for something the sandbox reports; that goes in the `ExecExit`'s error, as in the fake. The library uses `ConfigureAwait(false)`.
- **sbx.** A dev CLI over `EnvironmentManagerClient` and `SandboxSessionFactory`, so it exercises the same code as `api`. Commands and exit codes are in the README; keep them in step.
- **Faults** go through the `FaultLedger` with their undo action. **Checks** stay cheap: they run in every sandbox every few seconds.
- **Both architectures.** Binaries ship for linux-x64 and linux-arm64. No x64-only assumptions.
- **Folders (Filip, 2026-12-12).** Inside every project, interfaces go in `Abstractions/`, data types (records, enums, event args, results) in `Models/`, exceptions in `Exceptions/` and extension-method classes in `Extensions/`, all at the project's root. Everything else lives in a feature folder, such as `Transport/`, `Handlers/` or `Fakes/`. One type per file, named after the type. A type's namespace is the project plus its feature (`KubernetesLearning.Harness.Transport`); the four kind folders never appear in a namespace, so moving a type into one changes no `using`. Nothing enforces it in CI, so keep to it by hand and in review.
- **Types and config.** Message types come from the `KubernetesLearning.Contracts` package, never hand-written. Config is env vars only; `README.md` lists them. `envmgr` reads `Provider` (`Sysbox` or `Process`), `Grpc__Listen` (default `127.0.0.1:7070`), `Harness__Listen` (`127.0.0.1:7071`), `Sandbox__MaxConcurrent` (`1`), `StateDir` (`/var/lib/kubernetes-learning`) `Process__HarnessPath` (required with `Provider=Process`), and `Sysbox__NodeImage` and `Sysbox__WorkstationImage` (the released images of its own version by default), and exits with code 2 when one is missing or invalid. The harness reads `Harness__Url`, `Harness__SandboxId`, `Harness__Token` and the optional `Harness__Nodes`, which the workstation image sets, not the provider.
- **Errors.** No `try`/`catch` for a failure that's expected, such as a closed connection or a cancelled wait: `Attempt.Run`, `Attempt.RunAsync` and `Attempt.UnlessCancelledAsync` (`src/Shared/`) name the exceptions they expect and hand them back as a value, and anything else still throws. A `catch` is only for a program's top level (`Program.cs`, `SbxCli`), `ErrorInterceptor`, and code that undoes something and rethrows. `src/Shared/` is linked into each project, so the workstation image's Dockerfile and its `.dockerignore` copy it too.
- **Errors in envmgr's gRPC service.** `ErrorInterceptor` turns exceptions into status codes for every method, so the service has no `try`/`catch`. A new kind of failure gets its own exception and a line in `StatusOf`.
- **Logging in envmgr.** Through `ILogger` and `[LoggerMessage]` source-generated methods, because CA1848 is an error; the harness writes its own lines to stderr.
- **Node image** (`images/node/`). Ubuntu 24.04, systemd, sshd and k3s with its airgap images, run only under Sysbox. Its role comes from the hostname (`cp` is the server). The cluster token and SSH keys are mounted read-only per sandbox, never baked in, because the image is public on GHCR (Filip, 2026-12-17). k3s's version and the SHA-256 of every file it downloads are pinned in the Dockerfile, per architecture, and nothing is fetched at runtime. A release publishes it as `sandbox-node` through `platform`'s `container-publish.yml`; `scripts/build-node-image.sh` builds it locally.
- **Workstation image** (`images/workstation/`). Ubuntu 24.04, systemd, `kubectl`, an ssh client and the harness, run only under Sysbox. Everything the VM template will share lives in `setup.sh` and `files/`; only what a container needs goes in the Dockerfile. It has no `sudo` and no Docker. A provider puts `harness.env` and each user's private key in as files with the owner and mode the README lists, never as env vars, which every process started with `docker exec` would see. The image is public, so no token or key is ever baked in. The learner's limits sit on `user-1000.slice`, so anything that starts a learner process must start a login (`su -l learner`, `sudo -u learner -i`); a plain `sudo -u learner bash` escapes them. `kubectl`'s version follows the node image's k3s and is pinned with its SHA-256 in `setup.sh`: bump the two together. A release publishes it as `sandbox-workstation`; `scripts/build-workstation-image.sh` builds it locally.
- **Sysbox provider.** Docker only through `IDocker`, whose implementation runs the `docker` CLI. Everything it makes is labelled `kubelab.sandbox=<id>` and found again by that label. Secrets go in through `docker cp`'s stdin only, never an argument, an env var or a file on the host. Keep `--pull=never`, and keep `--dns=127.0.0.1`: without it Docker's DNS forwards any name to the internet, past the firewall. `docker create`, `cp` and `start` aren't cancelled halfway, because the daemon finishes them anyway and the container would be left behind.
- **Scripts** go in `scripts/`.
- **Doc comments.** No XML doc comments (`///`) in hand-written code; the README documents the public API. gRPC methods are documented by their `rpc` comments in `contracts`' `.proto` files, which the generated base classes carry, so their C# overrides get none. In `api`, controller actions get a short `[EndpointSummary("...")]` instead. Generated code is left as generated.
- **Field names.** Private fields are camelCase with no `_` prefix, from the shared `.editorconfig`. Use `this.` only where a parameter has the same name.

## Releases and dependencies

- Every `feat` or `fix` merge to `main` publishes a release, versioned from the PR title like `contracts`: `.github/workflows/release.yml` calls `platform`'s `sandbox-release.yml`, which pushes the `vX.Y.Z` tag, a GitHub Release with `harness-<rid>`, `envmgr-<rid>` and `sbx-<rid>` for linux-x64 and linux-arm64 plus `SHA256SUMS`, and the `SandboxClient` package. `envmgr` and `sbx` ship as self-contained single files, so they must stay single-file safe (no `Assembly.Location`). `sandbox-release.yml` also builds the node and workstation images, `sandbox-node` and `sandbox-workstation`, next to the binaries, and publishes the release only once everything is built. After a release, `release.yml` sends `infra` a `sandbox-release` dispatch with the version, with the update bot App's token, and `infra` deploys it to `oracle`. It sends `api` a `sandbox-published` dispatch too, and the update bot moves `api` to the new `SandboxClient` without a PR if it builds, so a change in the fake's behaviour reaches Angela and Matea at once. A PR title's type decides whether its merge releases, so pick it with care. The sandbox template is built from the private deploy repo, because public repos can't use the self-hosted runner.
- New `contracts` versions arrive as bot commits, `build: bump contracts to X.Y.Z`, from `.github/workflows/contracts-bump.yml`, which calls `platform`'s update bot on `repository_dispatch`. The bot runs `platform`'s `dotnet-ci` on the commit before it pushes to `main`, not the Native AOT publish, which runs only on PRs. If that fails, it opens a PR here instead; fix the code in that PR.
- New lint configs arrive the same way, as `chore: sync lint configs` from `.github/workflows/lint-sync.yml` after a change to `platform/lint/`. If the new rules break the build, the bot opens a PR instead; fix the code in that PR.
- **Dependabot** (`.github/dependabot.yml`, platform#22) proposes third-party updates weekly, one grouped PR per ecosystem: GitHub Actions as `ci: bump …` and NuGet as `build: bump …`, so neither publishes a release. It ignores `KubernetesLearning.*`, which the update bot handles, and major versions of `Microsoft.*` and `Npgsql*`, which follow the .NET 10 SDK. It reads GitHub Packages through the same Manage Actions access grants as CI.
- `KubernetesLearning.Contracts` is pinned once, on one line in `Directory.Packages.props` (Central Package Management), and every project references it without a version, so the bot can find and bump it. New packages get their version there too. See `platform`'s README, Update bot.
- **Restoring** needs `GITHUB_PACKAGES_TOKEN`, because GitHub Packages wants a token even for public packages: `gh auth refresh --hostname github.com --scopes read:packages` once, then `export GITHUB_PACKAGES_TOKEN="$(gh auth token)"`. `nuget.config` maps `KubernetesLearning.*` to GitHub Packages and everything else to nuget.org. CI passes its `GITHUB_TOKEN`, so every workflow job that restores grants `packages: read`.

## Commits, branches and PRs

- **Always ask the user before creating a branch, committing or pushing.** Show the commit message when you ask.
- **Commits:** Conventional Commits only, one line: `type: short description`, lowercase, no trailing period. No body. No `Co-Authored-By` or any other attribution.
- **Types:** `feat`, `fix`, `docs`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, `revert`, `style`. Add `!` for a breaking change.
- **Branches:** use the name in the `Branch:` line of the issue being worked on. Don't make one up. `gh issue develop <number> --name <branch> --checkout` creates it linked to the issue.
- **Where changes land:** every change goes through a PR from the issue's branch. README, `AGENTS.md` and other doc updates go in the PR of the feature they describe, not in separate commits. When a change in another repo makes this repo's docs wrong, fix them in a small `docs:` PR here. Only the `docs` repo commits straight to `main`.
- **PRs:** the title follows the commit format, at most 72 characters; it becomes the squash commit on `main`. The description is one or two plain sentences, plus `Closes #<number>`. Merging needs one approval from someone other than the author, and the branch must be up to date with `main`. Filip is requested as reviewer on every PR (`.github/CODEOWNERS`), and the author is assigned automatically. Only Filip merges.
- **Public repo:** everything committed is public at once. Never commit secrets, real `.env` files or personal data; push protection only catches known token formats.

## Keep docs in sync

When a change touches this repo's design, layout, commands or conventions, update `AGENTS.md`, `README.md` and `.github/copilot-instructions.md` in the same change. If it changes a design fact, update ARCHITECTURE §4.2–4.3 in the `docs` repo too, and mention it to the user.

## Writing style

Plain, professional wording in docs and comments. No emoji, no marketing tone. Files are UTF-8 with LF line endings, following `.editorconfig`.
