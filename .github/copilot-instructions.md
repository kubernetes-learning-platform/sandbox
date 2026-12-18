# Copilot instructions: sandbox

This repo runs the disposable per-session lab of kubernetes-learning-platform, a live Kubernetes lab with an optional AI helper. The full design is in the `docs` repo (ARCHITECTURE.md §4.2–4.3, §10).

## Projects (.NET 10)
- `KubernetesLearning.EnvManager`: daemon under systemd on the course VM. Sysbox, QEMU/libvirt and process providers, one reconcile loop (warm pool, capacity cap, lifetime limit, re-adoption), a RabbitMQ consumer, the harness relay, and one gRPC service for `api` on the same machine.
- `KubernetesLearning.Harness`: **Native AOT** program inside every sandbox. Exec, PTY, files, faults, scenario checks, Kubernetes and Docker watchers, topology, traffic probe.
- `KubernetesLearning.SandboxClient`: NuGet package `api` uses: `ISandboxSession`, `ISandboxSessionFactory` and `AddSandboxClient`, which reads `Sandbox__Mode` and `Sandbox__FakeScript`, plus `FakeSandboxSession`, a scripted cluster, and `SandboxSession`, the real one over `envmgr`'s `Connect` stream.
- `KubernetesLearning.Sbx`: dev CLI: `sbx create | list | watch | exec | destroy`, through `EnvironmentManagerClient` and `SandboxSessionFactory`.
- Message types come from the `KubernetesLearning.Contracts` package. Never hand-write duplicates.

## When reviewing, focus on
- **AOT safety in the harness.** No reflection-based serialization: `System.Text.Json` must use source-generated contexts. No `dynamic`, `Activator.CreateInstance` on unknown types, or `Assembly.Load`. Trim and AOT warnings are errors.
- **Kubernetes watches.** `KubernetesClient.Aot` has no watch support and no kubeconfig loading. Watches use `kubectl get … -w --output-watch-events -o json` subprocesses. Flag attempts to use the client's `Watch` APIs.
- **Process spawning.** Never call `fork()` from .NET. PTYs use `openpty` through `LibraryImport` P/Invoke.
- **Harness transport.** WebSocket only, for every provider (no vsock). The first frame is `Hello{sandboxId, token, version}`, and envmgr rejects anything before a valid token. Keep the harness endpoint small: it runs on the VM host, next to the stack, and is the only address a sandbox can reach. In the harness, flag any write to the socket outside the send loop while the connection runs (close frames are written only after it has stopped), any send that doesn't go through the request's own `HarnessConnection`, and any command run through a shell, started without resolving `argv[0]` through `ExecHandler`'s lookup, or with the `Harness__*` variables in its environment.
- **Isolation.** Secrets and API keys never enter a sandbox; it gets only its own one-time token. The sandbox network reaches nothing but envmgr's harness endpoint. Nothing is downloaded at runtime: every image is baked into the sandbox template. Nodes and workstations run under Sysbox, never `--privileged`. Flag anything that gives the learner sudo or Docker access on the workstation, or lets them read the harness token.
- **api link drops.** The api `Connect` stream breaks whenever envmgr restarts. A dropped api stream must not close the harness connection, and a reattach must trigger a `SnapshotRequest`. Flag code that ties the harness connection's lifetime to the api stream.
- **envmgr's relay.** `/harness` is served only on `Harness__Listen` and the gRPC service only on `Grpc__Listen`. `Connect` names its sandbox in the `sandbox-id` header. Flag frames relayed without `FrameDirections`' check, a second harness connection accepted for a sandbox, a new `Connect` that doesn't replace the old one, unbounded buffers, and writes to the harness socket outside its send loop while the connection runs.
- **Tokens and state.** Only the token's SHA-256 is stored, in `StateDir/sandboxes/<id>.json`, and it's compared in constant time. Flag a token or its hash in a log line, a sandbox ID used in a path or a log before `SandboxIds.IsValid` checked it, and a harness process that gets more of envmgr's environment than the README's short list (`PATH`, `HOME`, `USER`, `LOGNAME`, `LANG`, `TMPDIR`, `DOTNET_ROOT`), which it needs to find and run commands.
- **Work queue.** Manual acks, and redeliveries handled idempotently by `requestId`. Publish the result before acking. Never exceed `Sandbox__MaxConcurrent`. Only start and teardown use the queue, and the harness never touches it.
- **The real session.** `SandboxSession` runs one `Connect` stream, matches exec replies by `request_id`, and redials with backoff and full jitter after any drop except `NOT_FOUND` and `INVALID_ARGUMENT`, which end `State`. Flag a failure the sandbox reports that's thrown instead of returned in the `ExecExit`'s error, a pending exec that can wait forever, concurrent writes to the request stream, and a missing `ConfigureAwait(false)` in the library.
- **SandboxClient's public API.** Changing or removing an `ISandboxSession` member breaks `api`, so it needs a `!` PR title; adding one doesn't. Frames must be copies, not objects the session keeps changing. Edge IDs are `<type>:<from_id>:<to_id>` with `owns`, `runs_on`, `routes_to`, `selects`, `mounts` or `uses`, the same in the fake and the harness.
- **Folders.** Interfaces live only in the project's `Abstractions/`, records, enums, event args and results in `Models/`, exceptions in `Exceptions/`, extension-method classes in `Extensions/`; everything else in a feature folder. Flag a type in the wrong folder, a file with more than one type or named differently from its type, and a namespace that contains `Abstractions`, `Models`, `Exceptions` or `Extensions`.
- **Checks stay cheap.** They run in every sandbox every few seconds. Flag slow or heavy checks.
- **libvirt and Docker.** libvirt only through the `Virsh` wrapper with generated domain XML, and Docker only through the Sysbox provider's `docker` CLI wrapper. Linked clones are qcow2 overlays on the template, never full copies. Wait for a domain to reach the expected state before the next step.
- **The node image.** `images/node/` runs under Sysbox only, never `--privileged`. It's public, so flag any secret, token, SSH key or host key baked into it. k3s's version and the SHA-256 of every downloaded file are pinned per architecture; flag an unpinned download or anything the image fetches at runtime. `learner` and `harness` having full sudo inside a node is by design (ADR 0004 §3).
- **The workstation image.** `images/workstation/` runs under Sysbox only, never `--privileged`, and is public too. Flag a token or key baked into it or passed as an env var instead of a file only its user can read, `sudo` or Docker for `learner`, a learner process started without a login, such as a plain `sudo -u learner bash` (it escapes the limits on `user-1000.slice`), and a `kubectl` version that differs from the node image's k3s.
- **Faults.** Every fault goes through the `FaultLedger` with its undo action, so it can be reverted and marked in the UI. Flag ad-hoc shell commands that break things outside the ledger.
- **Topology.** It's built only from watch events. A snapshot on connect, then diffs with increasing revisions.
- **envmgr restarts.** libvirt (or Docker) is the source of truth for which sandboxes exist (named `kl-sbx-<id>`); the state dir holds only tokens and IP leases. The reconcile loop must re-adopt running sandboxes, not recreate them.
- **Concurrency and cleanup.** Cancellation tokens get passed through, sockets and processes are disposed, and failed creates don't leak sandboxes, qcow2 overlays, IP leases, tokens or cloud-init seeds.
- **Both architectures.** Binaries ship for linux-x64 and linux-arm64. Flag x64-only assumptions.
- Config is env vars only; the README lists them. envmgr: `Provider` (`Process` so far), `Grpc__Listen`, `Harness__Listen`, `Sandbox__MaxConcurrent`, `StateDir`, `Process__HarnessPath`. The harness: `Harness__Url`, `Harness__SandboxId`, `Harness__Token`.
- envmgr logs through `[LoggerMessage]` source-generated methods; CA1848 is an error.
- **Comments and names.** Flag `///` doc comments in hand-written code (gRPC methods are documented in the `.proto` files) and private fields with a `_` prefix.

## Project-wide rules
- PR titles are Conventional Commits (`feat: short description`), one line, at most 72 characters, no trailing period.
- Files are UTF-8 with LF line endings. Scripts go in `scripts/`.
- CI runs `platform`'s `dotnet-ci` (lint copies, format check, Release build) and publishes the harness as Native AOT for linux-x64 and linux-arm64. There are no tests yet.
- Every `feat` or `fix` merge to `main` publishes a release through `platform`'s `sandbox-release.yml`: the binaries for linux-x64 and linux-arm64 and the `SandboxClient` package. `envmgr` and `sbx` ship as self-contained single files, so flag code that breaks single-file publishing, such as `Assembly.Location`.
- `contracts-bump.yml` and `lint-sync.yml` run `platform`'s update bot on `repository_dispatch`, never on PRs. `KubernetesLearning.Contracts` is pinned once in `Directory.Packages.props`; flag a `Version` on a `PackageReference` or a second pin, because the bot bumps only that line. Every workflow job that restores packages grants `packages: read` and passes `GITHUB_PACKAGES_TOKEN`.

## Don't
- Don't comment on formatting that `dotnet format` or `.editorconfig` handles.
- Don't suggest changes to the lint copies (`.editorconfig`, `Directory.Build.props`, `.lint-sync`). They come from `platform/lint/`, and a hand edit fails CI.
- Keep reviews short. Skip praise and summaries of the diff.
