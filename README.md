# sandbox

> **Everything that runs a sandbox:** the `envmgr` daemon on the course VM, the `harness` inside each sandbox, the `SandboxClient` library that `api` uses, the sandbox template and the scenario images.

Part of [kubernetes-learning-platform](https://github.com/kubernetes-learning-platform/docs), a live Kubernetes lab with an optional AI helper. The [docs repository](https://github.com/kubernetes-learning-platform/docs) describes the overall system.

**Owner:** Filip · **Status:** in progress. There are no tests yet. Built so far:

- **`SandboxClient`:** the fake with its `steady`, `rollout`, `crashloop`, `node-down` and `scenario` scripts (sandbox#7, sandbox#17, sandbox#55), its boot stages and its terminals (sandbox#28, sandbox#49), and the real `SandboxSession`, which `sbx` uses (sandbox#10).
- **The harness:** its connection, exec on the workstation (sandbox#8) and on nodes, and the report that the cluster is up (sandbox#14).
- **`envmgr`:** its gRPC service, harness endpoint and relay on the process provider (sandbox#9), and the Sysbox provider, which makes real sandboxes (sandbox#15) that outlive a restart of `envmgr` (sandbox#16).
- **`images/`:** the node image (sandbox#12) and the workstation image (sandbox#13), which the Sysbox provider uses.

---

## Overview

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/sandbox-dark.svg">
  <img src="assets/sandbox-light.svg" width="100%" alt="On the left, envmgr on the course VM: a gRPC service that api calls, a relay, a reconciler, queue consumers fed by RabbitMQ, and providers that clone sandboxes. On the right, a sandbox: the harness connects to the relay over WebSocket, runs kubectl and ssh against the three Sysbox node machines cp, w1 and w2, and its watchers turn cluster events into topology diffs.">
</picture>

Each session runs in its own disposable sandbox with a 3-node Kubernetes cluster. The nodes are small machines: Sysbox system containers running systemd, sshd and k3s, so `ssh w2` and `systemctl` work. Next to them, the workstation holds the learner's shell and the harness: the sandbox VM itself when the host has KVM, or a Sysbox container when it doesn't ([ADR 0004](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0004-node-machines-in-the-sandbox.md)). This repo holds the software that creates the sandbox, talks to it and deletes it.

- **`envmgr`** runs as a systemd service on the course VM. It creates a sandbox when a session starts, deletes it when the session ends, and enforces the host's capacity limit. It also relays every message between `api` and the sandbox.
- **`harness`** runs on every sandbox's workstation, as its own user. It runs commands, provides the terminal, reads and writes files, injects faults for scenarios, runs their checks, and watches the cluster to report changes.
- **`SandboxClient`** is the library `api` uses to work with a sandbox. It has one interface, and a fake sandbox for development without a real one.

We treat a sandbox as untrusted, because the learner has a shell in it. It holds no secrets, it can reach only one address (`envmgr`'s harness endpoint), and it can be destroyed without losing the session, because `api` holds the session's state.

### Sandbox lifecycle

1. A start request arrives from the work queue. `envmgr` takes it only when there is room.
2. The provider creates a sandbox: a set of Sysbox containers on their own Docker network, or a linked clone of the template VM. Each gets a one-time token.
3. The sandbox boots and the cluster starts. The harness connects to `envmgr`'s WebSocket endpoint and proves itself with the token.
4. `api` opens a `Connect` stream on the gRPC service. The relay pairs this stream with the harness connection.
5. Frames flow in both directions: commands and terminal input to the sandbox, output and cluster changes back. The watchers turn Kubernetes and Docker events into a topology snapshot followed by diffs.
6. When the session ends, a teardown request deletes the sandbox, which makes room for the next start.

`api` runs in the stack on the same VM and never talks to a sandbox directly. [ADR 0003](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0003-course-vm-hosting.md) describes the hosting, and [ADR 0002](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0002-learner-driven-scenarios-and-scale-target.md) explains the queue.

## Projects

| Project | What it is | Ships as |
|---|---|---|
| `KubernetesLearning.EnvManager` | Daemon under systemd on the course VM. Sandbox lifecycle through Docker with Sysbox, or libvirt, with the capacity cap, the lifetime limit and re-adoption after a restart. Consumes start and teardown requests. Harness relay. | Binary → GitHub Releases |
| `KubernetesLearning.Harness` | Native AOT program inside every sandbox. Exec, PTY, files, faults, scenario checks, Kubernetes and Docker watchers, topology, traffic probe | Binary → GitHub Releases, baked into the sandbox template |
| `KubernetesLearning.SandboxClient` | The .NET client `api` uses: `ISandboxSession`, plus `FakeSandboxSession`, a scripted cluster for `api` tests and `web` development | NuGet → GitHub Packages |
| `KubernetesLearning.Sbx` | Dev CLI: `sbx create \| list \| watch \| topology \| shell \| exec \| destroy` | Not shipped |

## envmgr's gRPC service

One service, `EnvironmentManagerService`, on `Grpc__Listen`, a host address that only the stack can reach (CALL). Plain HTTP/2 without TLS, since `api` is on the same machine. Built so far: every method below (sandbox#9), on the process and Sysbox providers. The QEMU provider comes later.

| Method | Purpose |
|---|---|
| `CreateSandbox` | Creates a sandbox and returns it, `BOOTING`. At `Sandbox__MaxConcurrent` it fails with `RESOURCE_EXHAUSTED`. Used by the `sbx` dev CLI; `api` goes through the work queue. |
| `DestroySandbox` | Closes the sandbox's harness connection and `Connect` stream, has the provider delete the sandbox, then deletes its state file and with it the token. |
| `GetSandbox` / `ListSandboxes` | The sandbox's phase, its nodes and its `host`, which is `http://` and `Grpc__Listen`. `ListSandboxes` is for debugging and the demo. |
| `WatchSandbox` | The current status, then every change. The stream ends when the sandbox is gone. |
| `Connect` | Bidirectional `HarnessFrame` stream that `envmgr` relays to and from the harness. The sandbox is named in the `sandbox-id` metadata header. Its response headers come once the stream is attached, so a client knows when it's live. |

- Sandbox IDs are 12 lowercase hex characters. Any other ID is `INVALID_ARGUMENT`, and an unknown one `NOT_FOUND`.
- A sandbox is `BOOTING` until it's ready: one with no nodes (the process provider) once its harness connects, one with nodes when its harness reports `ClusterStatus` `READY`. It's `FAILED` when the harness reports `FAILED` or when the sandbox stops on its own: its harness process exits, or its workstation container stops. `DESTROYING` lasts until the provider has deleted it. `IN_USE` comes with the work queue.
- A failed create removes whatever it made. If that cleanup fails too, the sandbox stays listed as `DESTROYING`, and `DestroySandbox` retries it.

### Connect and the relay

- Frames are relayed unchanged. `api` may send only the frames the proto marks as going to the harness, such as `ExecRequest` and `SnapshotRequest`; anything else ends the stream with `INVALID_ARGUMENT`. Frames from the harness that aren't for `api`, such as a second `Hello`, are logged and dropped. `ClusterStatus` also sets the sandbox's phase.
- Each side is buffered until the other is there: up to 256 frames for the harness, after which `Connect` stops reading, and up to 1024 for `api`, after which the oldest are dropped and their count is logged when `api` reattaches.
- One `Connect` per sandbox. A new one replaces the old one, which ends with `ABORTED`, and starts reading only after the old one has stopped, so no frame goes to both.
- When `api`'s stream drops or ends, the harness connection stays open and the sandbox keeps running. Every `Connect` after the first sends the harness a `SnapshotRequest`.
- Closing the request stream doesn't end the call: `envmgr` keeps sending until `api` cancels it. The stream ends with `NOT_FOUND` when the sandbox is destroyed, and with `UNAVAILABLE` when `envmgr` shuts down.

### The harness endpoint

`/harness`, a WebSocket over HTTP/1.1 on `Harness__Listen`. Nothing else is served on that port.

- The first message must be a `Hello` with a known sandbox and its token, within 10 s. Otherwise the connection is closed with 1008 (policy violation), without saying whether the sandbox or the token was wrong, or dropped at 10 s.
- One harness connection per sandbox: a second one is closed with 1008 while the first is still there.
- One `HarnessFrame` per binary message, at most 4 MiB, as in the harness. A text message closes the connection with 1003, a bigger one with 1009, and one that isn't a `HarnessFrame` with 1007.
- `envmgr` pings every 20 s and drops the connection when no pong comes within 20 s, so a dead connection is gone within about 40 s and its harness can redial.
- A destroyed sandbox's connection is closed with 1000, and all of them with 1001 when `envmgr` shuts down. The harness redials either way.
- Only the send loop writes to the socket while the connection runs; a close frame is written after it has stopped.

### Tokens and the state dir

- A token, 32 random bytes in base64url, is made when the sandbox is created and belongs to it until it's destroyed; redials reuse it. `envmgr` stores only its SHA-256, compares in constant time and never logs either.
- `StateStore` keeps one file per sandbox, `StateDir/sandboxes/<id>.json`, with the ID, the token's hash, the creation time, the ID of the start request it's for, and whether creating it finished. The folder and the files are set to `0700` and `0600` on every start and write, even when they already exist. A file is written before the provider creates the sandbox and deleted after the provider has deleted it.
- At start, `envmgr` deletes the state files of sandboxes its provider doesn't list. The ones it does list are adopted, as below.

### After a restart

Sandboxes keep running while `envmgr` is down, and nothing is recreated when it's back. For each one the provider lists at start:

- **Known and finished:** its state file says creating it finished. It's adopted with its ID, token, creation time and start request, and is `BOOTING` until its harness redials, within about 30 s, and reports the cluster again. `WatchSandbox` and `Connect` work at once. The first `Connect` counts as a reattach, so the harness gets a `SnapshotRequest`.
- **Known, but its workstation has stopped:** it's adopted and becomes `FAILED`, as when that happens while `envmgr` runs.
- **Unknown or never finished:** it has no readable state file, or `envmgr` stopped in the middle of creating it, so nobody has its ID. Its containers can't tell: Docker finishes starting them without `envmgr`. It's destroyed in the background. It shows as `DESTROYING` and counts towards `Sandbox__MaxConcurrent` until it's gone, and `envmgr` answers meanwhile.

### envmgr settings

| Setting | Default | What it is |
|---|---|---|
| `Provider` | none | `Sysbox` or `Process`. `Qemu` (sandbox#19) isn't built yet; anything else fails at startup. |
| `Grpc__Listen` | `127.0.0.1:7070` | The gRPC service's IP address and port. `envmgr` sends it to `api` as each sandbox's `host`, so with `RabbitMq__Url` it must be one address `api` can reach, and all addresses are refused. |
| `Harness__Listen` | `127.0.0.1:7071` | The harness endpoint's IP address and port, on a port of its own. `Provider=Sysbox` needs one address that sandboxes can reach, and refuses loopback and all addresses. |
| `Sandbox__MaxConcurrent` | `1` | The most sandboxes at once, counting each one until it's destroyed |
| `Sandbox__MaxLifetime` | `04:00:00` | How long a sandbox may exist, as hours, minutes and seconds, less than a day. Keep it above `api`'s `Session__MaxLifetime`, so it acts only when `api` didn't end the session. |
| `RabbitMq__Url` | none | The work queue, an `amqp://` or `amqps://` address with its user and password. Without it, sandboxes come only from `CreateSandbox`. |
| `StateDir` | `/var/lib/kubernetes-learning` | Where the `sandboxes/` folder of state files goes |
| `Process__HarnessPath` | none | With `Provider=Process` only, and required: the harness executable |
| `Sysbox__NodeImage` | `ghcr.io/kubernetes-learning-platform/sandbox-node:v<envmgr's version>` | With `Provider=Sysbox` only: the node image |
| `Sysbox__WorkstationImage` | `ghcr.io/kubernetes-learning-platform/sandbox-workstation:v<envmgr's version>` | With `Provider=Sysbox` only: the workstation image |

`Libvirt__Uri`, `Qemu__TemplateImage`, `Qemu__StoragePool` and `Sandbox__Subnet` come with later issues. A missing or invalid setting, or a `StateDir` that can't be created, is named on stderr, and `envmgr` exits with code 2. When Docker can't be reached at start, it exits with code 1, so systemd tries again. It logs to the console, with only warnings from ASP.NET Core itself.

## Work queue

`api` publishes start and teardown requests to RabbitMQ in the stack, and `envmgr` connects to it with its own credentials. The queues, their settings and the rules are in [work-queue.md](https://github.com/kubernetes-learning-platform/docs/blob/main/plans/work-queue.md); a setting that differs from `api`'s makes RabbitMQ refuse the queue. Only these requests use the queue; everything live streams directly ([ADR 0002](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0002-learner-driven-scenarios-and-scale-target.md)).

- **One start at a time.** `WorkQueueWorker` waits until there's room, takes one message from `sandbox.provision` and stops consuming, creates the sandbox, publishes the `ProvisionResult`, waits for the broker to confirm it, and acks. So at `Sandbox__MaxConcurrent` the other starts wait in the queue, and any sandbox that goes away, by whatever route, lets the next one in.
- **Teardowns** have their own channel, so they're taken even when there's no room. A sandbox that doesn't exist counts as done. A destroy that fails goes back to the queue after 5 s.
- **Redeliveries.** The start request's ID is kept with the sandbox, in its state file too. The same request again gets the same sandbox, unless that one is being destroyed.
- **`ProvisionResult`** has the sandbox's ID and its `host`, `http://` and `Grpc__Listen`. A create that fails is an answer too: a `failed` result with a message for the learner, and the cause is only in `envmgr`'s log.
- **Messages it can't read,** or whose IDs aren't valid, go straight to the dead-letter queue. After four deliveries, any message does. `api` reads those queues and marks the session failed.
- **The connection.** `envmgr` starts and serves gRPC without the broker. When the connection, a channel or a consumer closes, it drops everything and connects again after 5 s. It doesn't use the client's automatic recovery, which covers neither a failed first connection nor a channel the broker closed.
- A second sandbox host later is one more consumer of `sandbox.provision`, with no scheduler to write, but it needs a teardown queue per host.
- The harness never touches the broker, and sandboxes can't reach it.

## Harness

One connection, one frame router. Built so far: the connection, `Exec` (sandbox#8, sandbox#14), the terminal (sandbox#29), the cluster's readiness (sandbox#14), and the Kubernetes watchers with the topology (sandbox#30). The rest of this list is planned.

- **Connection:** reads `Harness__Url`, `Harness__SandboxId` and `Harness__Token` (from `/etc/kubernetes-learning/harness.env`, readable only by the `harness` user, or from env vars in the process provider), dials `envmgr`'s WebSocket endpoint and sends `Hello{sandboxId, token, version}`. One `HarnessFrame` per binary message.
- **Handlers:** `Exec`, `Pty`, `File`, `Fault`, `Check`. `Exec` runs a command on the workstation, or on a node through `ssh <node>`. `Check` runs a scenario's `resource`, `http` and `command` checks inside the sandbox.
- **Fault ledger:** records every fault (`StopNode`, `StopService`, `DeletePod`, `BadImage`, and later `Partition`) with its undo action, so it can be reverted and the UI can mark it.
- **Watchers:** Kubernetes (nodes, pods, deployments, replicasets, services, EndpointSlices, ingresses and events so far, with more kinds added as scenarios need them) and later Docker events for the node containers.
- **Topology:** a normalized graph. A snapshot on connect and on every `SnapshotRequest`, then revisioned diffs.
- **Traffic probe:** a probe pod curls a scenario's service, and the harness turns its logs into `TrafficSample` messages about once a second.

### Harness settings

| Setting | What it is |
|---|---|
| `Harness__Url` | `envmgr`'s harness endpoint, `ws://` or `wss://` |
| `Harness__SandboxId` | The sandbox this harness belongs to |
| `Harness__Token` | The sandbox's own token, sent in `Hello` and never logged |
| `Harness__Nodes` | Optional: the cluster's node names, separated by commas. The workstation image sets `cp,w1,w2` in `harness.service`, so a provider doesn't. Without it the sandbox has no nodes, as on the process provider. |

Environment variables win over `/etc/kubernetes-learning/harness.env`, which holds `KEY=VALUE` lines (`#` starts a comment, values may be quoted). If a setting is missing, the harness names it and exits with code 2. It logs one line per event to stderr. On SIGINT or SIGTERM it closes the connection, waits up to 5 s for its running commands to be killed, and exits.

### The connection

- One `HarnessFrame` per binary WebSocket message. A text message, a message that isn't a `HarnessFrame`, or one over 4 MiB closes the connection.
- `Hello` is the first frame on every connection, with the version the release built in.
- Connecting, including `Hello`, gives up after 10 s and counts as a failed attempt.
- Keepalive: a ping after 20 s without anything from `envmgr`, and the connection is dropped if no pong comes back within 20 s.
- After any drop, the harness redials with exponential backoff from 1 s, doubling to at most 30 s, with full jitter. The backoff resets only after a connection has stayed up for 30 s, so an `envmgr` that refuses the token is never hammered.
- Only the send loop writes to the socket while the connection runs; a close frame is written after it has stopped. Handlers send through the connection their request came in on, over a queue of 256 frames; when it's full, they wait. Only the terminal carries on with the next connection. Frames the harness doesn't handle yet are logged and ignored.

### Exec

- On the workstation: runs `argv` directly, with no shell, as the harness's own user, in `$HOME`, with the `Harness__*` variables removed from its environment. `stdin` is written, then closed.
- `argv[0]` is looked up like a shell does: a name with a `/` relative to `$HOME`, any other name in the absolute directories of `PATH` only. Never in the harness's own folder or working directory.
- Removing `Harness__*` is hygiene, not a boundary: commands run as the harness user, who can read the token. Which user runs the helper's commands is decided with the helper.
- On a node: runs `ssh <node> <argv>` as the harness's own user, with the image's ssh settings. `ssh` hands the node's shell one string, so every argument is quoted and arrives as it was sent. A program the node doesn't have ends with exit code 127.
- `ssh` exits with 255 when it fails, and so can a command. The harness sends ssh's debug log to a temporary file, and only reports a lost node when that log has no exit status from the command.
- Streams stdout and stderr as `ExecOutput` chunks of up to 16 KiB, then sends `ExecExit` with the exit code and duration, always last. Several commands can run at once.
- Without `ExecRequest.timeout` the timeout is 60 s; when it's set, it must be more than 0 and at most 60 minutes. On timeout, the whole process tree is killed. On a node that ends `ssh`, and a command that neither reads nor writes can run on there until it finishes.
- If the process has exited but a background child still holds its output open, `ExecExit` follows after 2 s.
- `ExecExit.error`: a missing target, an empty `argv`, an argument with a NUL character, a timeout out of range, or a program that can't be found or started is `INVALID_ARGUMENT`; a timeout is `UNAVAILABLE` and retryable, and so is a node that can't be reached or is lost while the command runs; a node that isn't in `Harness__Nodes` is `NOT_FOUND`; a failure inside the harness is `INTERNAL`, after the process tree is killed.
- When the connection drops, every command started on it is killed and nothing more is sent for it. A request that arrives just as its connection closes isn't started.

### The learner's shell

`PtyOpen` starts a shell on a pseudo-terminal, as `learner`: the login shell on the workstation, or `ssh <node>` when its `Target` is a node.

- **The command** is `sudo -n -u learner -i`, with `ssh cp`, `ssh w1` or `ssh w2` after it for a node in `Harness__Nodes`. One sudoers rule in the workstation image lets `harness` run only those four, and nothing as root. The `-i` makes it a login, so the [learner's limits](#the-workstation-image) hold. The shell gets `TERM` and `LANG` and nothing else from the harness.
- **How it starts:** `posix_openpt` for the pair, then `posix_spawn` with a new session, where the shell's side of the pair is opened first and so becomes the controlling terminal. .NET can't do either, so they're P/Invoke in `Native/`, for Linux only. On a Mac the terminal says so and closes.
- **Up to 6 terminals at once,** each with its own `pty_id`, and several can be on the same machine. One more, or a node the sandbox doesn't have, prints the reason and closes with 127.
- **`PtyClose`** hangs up one terminal, or all of them when its `pty_id` is empty. `SandboxSession` sends the empty one before it opens its first terminal, so an `api` that restarted doesn't leave shells behind.
- **It outlives the connection.** While `envmgr` is away the shell keeps running and its output waits; the next connection carries on with it.
- **Output** goes out in `PtyOutput` frames of up to 16 KiB, at most about 3 MB a second, so `yes` can't fill the link. Input and new window sizes are applied as they arrive, also while output is waiting.
- **The end:** `PtyClosed` comes after the last output, with the shell's exit code, or 128 plus the signal that ended it. A shell that was hung up reports 129, and so does input for a terminal the harness doesn't have, such as one from before it restarted. If the shell can't start, the reason is printed in the terminal and it closes with 127. A node that can't be reached, or is lost later, ends its terminal with `ssh`'s own message and 255.
- **Closing** means hanging up: the harness closes its side of the pair, and the kernel sends `SIGHUP`. It can't signal the shell itself, because `sudo` runs as root.

### Cluster readiness

`ClusterBootstrap` checks the cluster every 2 s from the harness's start and reports each phase once, as a `ClusterStatus`. Phases only move forward, and one can be skipped:

| Phase | When |
|---|---|
| `BOOTING` | The harness started |
| `NODES_UP` | Every node in `Harness__Nodes` accepts a connection on port 22 |
| `CONTROL_PLANE_READY` | `kubectl get nodes` says the first node is Ready |
| `READY` | It says every node is |

After 5 minutes (CALL) without `READY` it reports `FAILED` instead, with the nodes that aren't Ready, or that they couldn't be listed at all. Until then the harness logs why `kubectl` fails, once per reason. It then stops polling: a node that goes down later is the learner's to fix, not a failed sandbox.

- The current phase is sent again on every new connection and on every `SnapshotRequest`, so an `envmgr` or `api` that restarted learns it too.
- A cluster that came up is remembered in `~/.cluster-ready`, so a harness that restarts while a node is down still reports `READY`.
- Without `Harness__Nodes` nothing is polled or sent.

### Watchers and the topology

Once the cluster is Ready, the harness watches it and sends what the canvas draws. Without `Harness__Nodes` it watches nothing.

- **One `kubectl proxy`, eight streams.** `KubernetesClient.Aot` can't watch, so the harness runs `kubectl proxy` on a Unix socket in its own private folder and reads one HTTP watch per kind from it: nodes, pods, deployments, replicasets, services, EndpointSlices, ingresses and events. `kubectl` keeps the kubeconfig and TLS. A `kubectl get -w` per kind can't say where its first list ends, so after a restart the harness couldn't tell which objects had been deleted meanwhile.
- **Lists and changes.** Each watch asks for `sendInitialEvents`: the API server sends every object, then a bookmark that ends the list, then changes. A stream that ends is opened again after 2 s with a new list, which replaces the old one. `kubectl proxy` is restarted the same way.
- **`TopologyBuilder`** turns the current objects into entities and edges. An entity's ID is its Kubernetes UID, and an edge's is `<type>:<from_id>:<to_id>`: `owns` from owner references, `runs_on` from a pod to its node, `selects` from a service's selector to its pods, `NOT_READY` until an EndpointSlice lists the pod as ready, and `routes_to` from an ingress to each service it names. When that service doesn't exist, the edge is `BROKEN`, has no `to_id`, and names the service in `missing_target` (`Service shop/web`), also at the end of its ID. Creating the service replaces it with a working edge.
- **Revisions.** Changes within 150 ms become one new graph, and only a graph that differs gets a new revision.
- **What a connection gets,** always in this order: the cluster's phase, a `TopologySnapshot` once every kind is listed, then `TopologyDiff`s and `ClusterEvent`s. A diff is made against the last graph that connection was sent, so a slow connection gets fewer, bigger diffs and never a gap. A `SnapshotRequest` starts over from the phase.
- **Events** that were there before the harness started watching aren't sent. A repeated event is sent again with its new count. `involved_id` is empty when the object isn't in the topology.

Health follows what the learner sees in `kubectl get`:

| Kind | Health |
|---|---|
| Node | `OK` when Ready, `WARNING` when cordoned, `ERROR` when not Ready |
| Pod | `OK` when every container is ready or the pod succeeded, `PROGRESSING` while it starts, `WARNING` when it can't be scheduled or stopped being ready, `ERROR` with the container's reason (`CrashLoopBackOff`, `ImagePullBackOff`), `UNKNOWN` when its node isn't Ready, `TERMINATING` while it's deleted |
| ReplicaSet, Deployment | `OK` when all replicas are ready (for a deployment, also updated), `PROGRESSING` on the way there, `WARNING` when a pod of theirs is in trouble, `ERROR` when Kubernetes gave up on the rollout or can't create pods |
| Service | `OK`; its edges show which pods are ready |

## sbx

The dev CLI for `envmgr`. It calls the gRPC service on `--host`, `http://127.0.0.1:7070` by default, and runs commands through `SandboxSession`, as `api` will.

```bash
dotnet run --project src/KubernetesLearning.Sbx -- create
```

| Command | What it does |
|---|---|
| `sbx create` | Creates a sandbox and prints its ID |
| `sbx list` | The sandboxes, with their phase, creation time and nodes |
| `sbx watch <id>` | Prints each status change until the sandbox is destroyed |
| `sbx topology <id>` | Prints the cluster's phase, its snapshot, then every diff and event, until the sandbox is destroyed. It uses the sandbox's one `Connect` stream, so don't run it against a sandbox that `api` is using: the two would keep taking the stream from each other. |
| `sbx shell <id> [--node <name>]` | Opens a terminal as the learner, on the workstation or on a node with `--node`, until its shell exits. It uses the sandbox's one `Connect` stream and hangs up the terminals that are open, so it takes both from an `api` that is using the sandbox. |
| `sbx exec <id> [--node <name>] [--every <seconds>] [--] <command> [<args>...]` | Runs the command on the workstation, or on a node with `--node`, prints its stdout and stderr, and exits with its exit code. With `--every`, it runs the command again every few seconds on one session until Ctrl-C, and prints the link's changes, which shows a redial at work. |
| `sbx destroy <id>` | Destroys a sandbox |

The command runs with no shell, so quote a pipeline as `/bin/sh -c '...'`. `sbx exec` ends its `Connect` stream once it has the `ExecExit`. Exit codes: 2 for a usage error, 125 when `envmgr` or the sandbox reports an error, 130 after Ctrl-C, otherwise the command's own.

## Providers

Every provider uses the same harness WebSocket endpoint, `Hello` handshake and one-time token. There is no vsock. The nodes are the same on every path: Sysbox system containers from `images/node/` ([ADR 0004](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0004-node-machines-in-the-sandbox.md)).

| Provider | Where | How |
|---|---|---|
| `SysboxProvider` | The staging sandbox host, `oracle`, now, and the course VM if it has no KVM | Per session: its own Docker network, `cp`, `w1` and `w2` from the node image and a workstation container from `images/workstation/`, all under Sysbox and never `--privileged`. Built first. |
| `QemuProvider` | The course VM if it has KVM. Tested on `home-sbx`, a nested Ubuntu VM on a small home Proxmox server. | A linked clone per session: a qcow2 overlay on the template image, run by libvirt as `kl-sbx-<id>` and driven through `virsh`. A cloud-init NoCloud seed sets its IP and writes `harness.env`. The nodes run inside it, and libvirt keeps it running through `envmgr` restarts. |
| `ProcessProvider` | Quick local runs, and tests later | The harness as a child process of `envmgr`, with no nodes |

Which one the course VM runs depends on nested virtualization (OPEN until platform#6).

### The node image

`images/node/` is the node machine from ADR 0004 §1, the same on every provider: Ubuntu 24.04 with systemd as init, openssh-server, and k3s with its airgap images inside, so a cluster starts with nothing pulled from the internet. It runs only under Sysbox, never `--privileged`.

- **Role by hostname:** the node named `cp` runs the `k3s` server unit; any other hostname runs `k3s-agent` and joins `https://cp:6443`. Each node's Kubernetes name is its hostname, so a sandbox's nodes are `cp`, `w1` and `w2`.
- **What a provider mounts, read-only:** `/etc/kubelab/cluster-token`, the cluster's join token, made for each sandbox, and `/etc/kubelab/ssh/`, which holds one authorized-keys file per user, named after the user. Sysbox maps the host's owners into the node, so both must be owned by root on the host and not writable by group or others, or `sshd` refuses the keys. The image holds no secret: it's public.
- **Users:** `learner` and `harness`, both with passwordless sudo. SSH accepts keys only: no passwords and no root login. Each node makes its own SSH host keys at first boot.
- **k3s:** v1.37.4+k3s1, k3s's stable channel on 2026-12-17. The Dockerfile pins the version and the SHA-256 of the binary and the airgap tarball for each architecture. The build puts that tarball's images, without k3s's Helm image, and the learner's into one archive, `/opt/kubelab/images.tar`. It's linked into k3s's import folder before k3s starts, because Sysbox mounts its own volume over `/var/lib/rancher/k3s`. CoreDNS, the local-path provisioner, the metrics server and ServiceLB come from k3s itself.
- **Traefik** comes from `kubelab-traefik.yaml`, a plain manifest, with the image k3s ships, the same `traefik` ingress class as the default and the same ports. k3s installs it with Helm jobs instead, which retried until their CRDs existed, so a site answered only about 100 s after the start. With the manifest it took 51 s, measured once on `oracle` (2027-01-02). So k3s's own Traefik and Helm controller are off, and a cluster has no Gateway API and no Traefik CRDs: `Ingress` works, `HTTPRoute`, `IngressRoute` and `HelmChart` don't. Keep the file's name: k3s deletes a manifest called `traefik.yaml` when its own is disabled. After a k3s bump, the build fails until the manifest names the new Traefik version.
- **Images for the learner:** sandboxes have no internet, so a fixed set is baked in, in the same archive. Any other image ends in `ImagePullBackOff`.

  | Image | Tags |
  |---|---|
  | nginx | `1.30`, `1.31` and `latest`, which is 1.31, so a rollout has two versions |
  | busybox | `1.38` and `latest` |

  To add one, give its index digest an `ARG` in the Dockerfile's `images` stage and a line `add <name> <tag> "$<ARG>"`, then add it here. Every image makes every boot a little slower, on three nodes at once, so measure that on `oracle`. This set takes k3s about 5 s to import on a node there. Three nodes were Ready after 48 s in the median of four runs, with it and without it (2027-01-01).
- **`imagePullPolicy`:** for an image without a version, Kubernetes sets `Always`, which fails without the internet. `kubelab-local-images.yaml`, a `MutatingAdmissionPolicy` that k3s applies at start, turns `Always` into `IfNotPresent` on every new pod, so `kubectl create deployment web --image=nginx` works. The Deployment itself still says `Always`.
- **Build:** `scripts/build-node-image.sh` builds it for this machine's architecture, or another with `--platform`, as `kubelab/node:dev` (`--tag` changes it). A release publishes `ghcr.io/kubernetes-learning-platform/sandbox-node` for linux/amd64 and linux/arm64 through `platform`'s `container-publish.yml`, tagged `vX.Y.Z` and with the commit SHA. The image is public (Filip, 2026-12-17), so a host pulls it without logging in.

**Checked on the staging sandbox host** (2026-12-17, risk 14 in ARCHITECTURE §10): three nodes under `sysbox-runc` on `oracle`'s arm64 7.0 kernel, on a network from the sandbox pool, which has no route out. systemd reaches `running` with no failed units. All three nodes are Ready about 40 s after start, and CoreDNS, Traefik, the metrics server and the local-path provisioner run, every image "already present on machine", with nothing pulled. SSH as `learner` with a key works, while passwords and root are refused. `sudo systemctl stop k3s-agent` on `w1` makes it NotReady after about 50 s, and starting it again makes it Ready within 15 s. A restarted `cp` comes back with the cluster intact.

To try three nodes by hand on a Sysbox host, with `cluster-token` and `ssh/` in the current folder:

```bash
docker network create kl-try && for n in cp w1 w2; do docker run -d --runtime=sysbox-runc --name "kl-try-$n" --hostname "$n" --network kl-try --network-alias "$n" -v "$PWD/cluster-token:/etc/kubelab/cluster-token:ro" -v "$PWD/ssh:/etc/kubelab/ssh:ro" kubelab/node:dev; done
```

```bash
docker exec kl-try-cp k3s kubectl get nodes
```

### The workstation image

`images/workstation/` is the workstation from ADR 0004 §2 as a container, for the Sysbox provider: Ubuntu 24.04 with systemd as init, `kubectl`, an ssh client and the harness. It runs only under Sysbox, never `--privileged`. On the QEMU path the sandbox VM is the workstation, so everything the two share is in `setup.sh` and `files/`, which the VM template can run too; the Dockerfile adds only the harness and what a container needs.

**What a provider puts in, before the first start.** The image is public and holds no secret:

| File | Owner, mode | What it is |
|---|---|---|
| `/etc/kubernetes-learning/harness.env` | 1001 (`harness`), `0600` | The [harness settings](#harness-settings), the token included |
| `/etc/kubelab/ssh/id_learner` | 1000 (`learner`), `0600` | The learner's private key. Its public half is the nodes' `/etc/kubelab/ssh/learner`. |
| `/etc/kubelab/ssh/id_harness` | 1001 (`harness`), `0600` | The harness's private key, with its public half in the nodes' `/etc/kubelab/ssh/harness` |

They are files and not env vars on the container, because every process started with `docker exec` gets the container's env vars, the token with them.

- **Users:** `learner` and `harness`, with the same uids as on the nodes. There is no Docker, and `learner` may run nothing through `sudo`. `harness` may run `learner`'s login shell as `learner`, alone or with `ssh` to one of the three nodes, through `/etc/sudoers.d/learner-shell`: that's how [the terminal](#the-learners-shell) opens, and it gives `harness` no root. The learner's root is inside the nodes: `ssh cp`, `ssh w1` and `ssh w2` work as either user with its own key, and `sudo` works there. A node's host key is trusted the first time it's seen.
- **The harness** runs as `harness.service`, as its own user, with `Harness__Nodes` set to the three nodes, and restarts if it stops. With a setting missing it exits with code 2 and stays down, and `journalctl -u harness` names the setting.
- **kubeconfig:** at boot, `kubeconfig@learner` and `kubeconfig@harness` fetch the cluster's admin kubeconfig from `cp` over ssh, point it at `https://cp:6443`, and write each user's own `~/.kube/config` once the API server answers. They retry every 2 s until then, and never overwrite a config that's there.
- **The learner's limits:** 512 MiB of memory, one CPU and 256 processes, on systemd's `user-1000.slice` (CALL). They hold for every login session, so a learner's shell must be started as a login, with `su -l learner` or `sudo -u learner -i`. A plain `sudo -u learner bash` stays in the caller's cgroup and escapes them.
- **kubectl** is v1.37.4, the version of the nodes' k3s. `setup.sh` pins it with its SHA-256 for each architecture; bump it together with k3s.
- **Build:** `scripts/build-workstation-image.sh` builds it for this machine's architecture, or another with `--platform`, as `kubelab/workstation:dev` (`--tag` changes it). It compiles the harness as Native AOT inside the build, so it needs `GITHUB_PACKAGES_TOKEN` (see [Packages](#packages)). A release publishes `ghcr.io/kubernetes-learning-platform/sandbox-workstation` for linux/amd64 and linux/arm64, tagged `vX.Y.Z` and with the commit SHA.

**Checked on the staging sandbox host** (2026-12-18, v0.1.6 pulled from GHCR): the workstation and three nodes under `sysbox-runc` on `oracle`, on a network from the sandbox pool. The files went in with `docker cp` from a tar that sets their owners, between `docker create` and `docker start`, so the container needs no key or token mounted from the host. systemd reaches `running` with no failed units, and the harness dials the address in its settings and sends `Hello` with its release version. As `learner`, reading `harness.env`, the harness's environment or its SSH key is refused, and so is stopping the harness. Both users reach all three nodes over ssh, with `sudo` there, and `kubectl` works about 20 s after start; the internet doesn't answer. Going over 512 MiB kills the learner's process, the 257th process is refused, and two busy loops share one CPU, while the harness keeps running. A stopped node doesn't disturb the workstation, and a restarted workstation keeps its kubeconfig and redials.

### The Sysbox provider

`Provider=Sysbox` makes a sandbox from containers on the host's Docker, through the `docker` CLI behind `IDocker`. `envmgr`'s user needs access to Docker, which makes it as powerful as root on that host.

- **What it creates:** the network `kl-sbx-<id>`, then at the same time `kl-sbx-<id>-cp`, `-w1` and `-w2` from the node image and `kl-sbx-<id>-workstation` from the workstation image, all with the `sysbox-runc` runtime and never `--privileged`. Everything carries the label `kubelab.sandbox=<id>`, which is how it's found again.
- **Never pulled:** it uses images already on the host (`--pull=never`), which the deploy puts there. By default they have `envmgr`'s own version, so the harness inside matches it.
- **Files:** a sandbox gets its own cluster token and its own two SSH key pairs (ECDSA P-256), made in memory. They go into each container with `docker cp`, from a tar that sets their owners, between `docker create` and `docker start`. So they're never on the host's disk outside the container, in an env var or in a command line. The workstation's files are listed under [The workstation image](#the-workstation-image), and the nodes get the public keys and the cluster token.
- **Limits** (CALL): 2 GiB of memory, 1.5 CPUs and 4096 processes for each node, 1 GiB, one CPU and 1024 processes for the workstation, with no swap.
- **Isolation:** a container reaches its own sandbox and `envmgr`'s harness endpoint, nothing else. Docker keeps the sandbox networks apart, and the host's firewall, set up by `infra`'s `envmgr` role, blocks the rest. `--dns=127.0.0.1` leaves Docker's own names (`cp`, `w1`, `w2`) working and stops it forwarding any other name, which would be a way out past the firewall.
- **The harness address:** every sandbox network has its own gateway, so `Harness__Listen` is Docker's default bridge address, `172.20.0.1` on our hosts. Every sandbox reaches it, and it isn't on a public interface.
- **When something stops:** a workstation that stops makes the sandbox `FAILED`. A node that stops doesn't, because scenarios stop nodes on purpose.
- **Destroy** removes everything with the sandbox's label and can be repeated. It takes about 2 s with Sysbox's `--disable-inner-image-preload` option, which `infra` sets. Without it, Sysbox copies each node's k3s data back into the container first, 5 to 10 s a node; our images don't need that copy.

**Measured on the staging sandbox host** (2026-12-18, `oracle`: 2 arm64 cores, 12 GB):

| | Result |
|---|---|
| Memory of one settled sandbox | About 1 GiB in use (`cp` 0.7 GiB, each worker 0.17 GiB, the workstation 13 MiB), up to 2.7 GiB with page cache |
| CPU of one settled sandbox | About 10 % of one core |
| `sbx create` until `READY`, alone | About 50 s |
| Two created at the same time | About 1 min 45 s |
| Three created at the same time | 4 min 14 s, close to the 5-minute limit |
| `envmgr` restarted with a sandbox running | Answers after about 4 s, and the sandbox is `READY` again after about 8 s |

Booting is what limits the host, not memory: every node unpacks k3s's images, so boots compete for the cores and the disk. So `oracle` runs at most 2 (`Sandbox__MaxConcurrent`, set in `infra`).

### The process provider

- `Provider=Process` starts `Process__HarnessPath` for each sandbox, with its settings in env vars. It dials `ws://<Harness__Listen>/harness`, through the loopback address when `envmgr` listens on all addresses.
- The harness's environment holds only `PATH`, `HOME`, `USER`, `LOGNAME`, `LANG`, `TMPDIR`, `DOTNET_ROOT` and its three `Harness__*` settings, so none of `envmgr`'s own settings reach it.
- Its stderr lines go to `envmgr`'s log, prefixed with the sandbox ID.
- `DestroySandbox` and stopping `envmgr` kill its process tree. If the harness still runs 5 s later, `DestroySandbox` fails with `INTERNAL` and the sandbox stays `DESTROYING` until a retry stops it. If the harness exits on its own, the sandbox is `FAILED` until it's destroyed.

### Sandbox network

- With the QEMU provider, sandboxes sit on their own isolated libvirt network (`10.67.0.0/24`), with no route to the internet or the host network. With the Sysbox provider, each session gets its own Docker network under the same rule.
- `envmgr`'s harness endpoint listens on `10.67.0.1:7071` there, and on Docker's bridge address, `172.20.0.1:7071`, with the Sysbox provider. It is the **only** address outside itself that a sandbox can reach. nftables rules (in `platform/deploy/vm/`) drop traffic to the internet, the Tailscale address, the stack and other sandboxes.

### Sandboxes that stay too long

`envmgr` doesn't use Terraform or similar for sandboxes. libvirt (or Docker) is the source of truth for which ones exist, and `envmgr` stores only their tokens and state. At start it [adopts or destroys](#after-a-restart) what it finds. After that, `SandboxSweep` looks every 30 s and destroys a sandbox that is older than `Sandbox__MaxLifetime`, counted from its creation and across restarts, and tries again when an earlier destroy failed, so a stuck one doesn't take up room for good.

### When the api link drops

The `Connect` stream to `api` breaks when `envmgr` restarts or the stream fails. If it breaks, `envmgr` keeps the harness connection open and the sandbox keeps running. When `api` reattaches, `envmgr` sends the harness a `SnapshotRequest`, so `api` starts again from a full topology instead of stitching diffs across the gap. `SandboxClient` redials with backoff and reports the drop to `api`.

## SandboxClient

`api` uses a sandbox only through `ISandboxSession`, on the contracts types. Only this repo implements it, so adding a member doesn't break `api`; changing or removing one does, and needs a `!` release.

| Member | What it does |
|---|---|
| `SandboxId` | The sandbox the session is attached to |
| `State` | `IAsyncEnumerable<HarnessFrame>`: cluster status, snapshots, diffs and events, in order. While the cluster boots, only `ClusterStatus` frames arrive, one per phase; diffs and events always follow a snapshot: the first one once the cluster is ready, and a fresh one after `RequestSnapshotAsync` and after the link comes back. Frames are kept from the moment the session opens until they are read; one reader; it ends when the session is disposed. |
| `Link`, `LinkChanged` | `Live` or `Reconnecting`. The event carries `ReconnectAttempt` and `LastStateAt`, the fields of `SessionStatus` while reconnecting. |
| `ExecAsync(target, argv, actor)` | Runs a command and returns `ExecResult`: stdout, stderr and the `ExecExit`. A failure the sandbox reports (unknown node, timeout, link down) is the `ExecExit`'s error, not an exception. |
| `OpenTerminalAsync(target, cols, rows)` | Opens a terminal as the learner, on the workstation or on a node (without a target, the workstation), and returns `TerminalOpenResult`: the `ISandboxTerminal`, or the `Error` that stopped it ([The terminal](#the-terminal)) |
| `OpenTerminalAsync(terminalId, target, cols, rows)` | The same, under an id that `api` chooses and can use again after a restart: if that terminal is still open in the sandbox, its shell carries on ([After a restart](#after-an-api-restart)) |
| `CheckAsync(checks)` | Runs a step's checks once and returns `CheckRunResult`: one `CheckResult` per check in the same order, or the `Error` that stopped the round. A check that doesn't pass isn't an error. |
| `ApplyAsync(yaml, actor)` | Applies YAML as `kubectl apply` does and returns `ApplyResult`: a line per object, or its `Error` |
| `ReadManifestAsync(entityId)` | Reads one resource's YAML and returns `ManifestResult`: the `Manifest`, or its `Error`, `NOT_FOUND` when the resource is gone |
| `RequestSnapshotAsync()` | Asks for a fresh snapshot, which arrives on `State` |

`api` registers it once, and `Sandbox__Mode` picks the implementation:

```csharp
builder.Services.AddSandboxClient(builder.Configuration);
```

Then a `LiveSession` opens one session per live session and disposes it when the session ends. In fake mode `api` has no sandbox ID, so it passes the session's ID; the fake ignores the host.

```csharp
await using var sandbox = await factory.OpenAsync(session.SandboxId ?? session.Id.ToString(), session.SandboxHost, cancellationToken);
sandbox.LinkChanged += OnLinkChanged;
await foreach (var frame in sandbox.State.WithCancellation(cancellationToken))
{
    var message = frame.BodyCase switch
    {
        HarnessFrame.BodyOneofCase.Snapshot => new ServerMessage { TopologySnapshot = frame.Snapshot },
        HarnessFrame.BodyOneofCase.Diff => new ServerMessage { TopologyDiff = frame.Diff },
        HarnessFrame.BodyOneofCase.ClusterEvent => new ServerMessage { ClusterEvent = frame.ClusterEvent },
        _ => null,
    };
}
```

| Setting (in `api`) | Values |
|---|---|
| `Sandbox__Mode` | `Fake` or `Real`. Anything else fails at startup. Real mode needs the sandbox's `host` in `OpenAsync`, the `http://` address of its `envmgr`. |
| `Sandbox__FakeScript` | `steady`, the default, or `rollout`, `crashloop`, `node-down` or `scenario` ([The fake](#the-fake)). |

`AddSandboxClient` uses the `TimeProvider` registered in `api`, or the system clock. Tests can skip it and create `new FakeSandboxSession(id, "steady", fakeTimeProvider)` directly.

### The terminal

`ISandboxTerminal` follows the harness's `PtyOpen`, `PtyInput`, `PtyResize`, `PtyClose`, `PtyOutput` and `PtyClosed`:

| Member | What it does |
|---|---|
| `Output` | `IAsyncEnumerable<ByteString>`: what the shell prints, as raw terminal bytes. Kept from the moment the terminal opens until it's read; one reader. It ends when the shell exits or the session is disposed. |
| `WriteAsync(data)` | Sends keystrokes as the browser sent them. They may arrive in any pieces, even halfway through a character. |
| `ResizeAsync(cols, rows)` | Changes the window size, 1 to 65535 each |
| `CloseAsync()` | Hangs the shell up. `Output` ends and `ExitCode` is 129. Closing a closed terminal does nothing. |
| `ExitCode` | The shell's exit code once it has exited. Not set while it runs, or when the session closed the terminal. |

`WriteAsync`, `ResizeAsync` and `CloseAsync` return an `Error`, or null when it worked, so `api` can pass a refusal on: a retryable `UNAVAILABLE` while the link is down, `NOT_FOUND` once the terminal is closed, `INVALID_ARGUMENT` for a bad size. A terminal stays open through a link drop. After the shell exits, such as when the learner types `exit`, `OpenTerminalAsync` opens a new one.

A session has at most `TerminalLimits.MaxOpen` (6) terminals open, on any machines. One more is refused with `CONFLICT`; a terminal that exited or was closed doesn't count.

```csharp
var opened = await sandbox.OpenTerminalAsync(resize.Cols, resize.Rows, cancellationToken);
if (opened.Terminal is not { } terminal)
{
    return opened.Error;
}

await foreach (var data in terminal.Output.WithCancellation(cancellationToken))
{
    var message = new ServerMessage { Actor = Actor.Learner, TerminalOutput = new TerminalOutput { Data = data } };
}
```

#### After an api restart

Shells live in the sandbox, so they outlast `api`. To get one back, open it under the id it had: the harness ignores the request to open a terminal that is already open, and the new session simply becomes its reader, at the new size. What the shell printed while `api` was away arrives first, up to 256 KiB in the session and 1024 frames in `envmgr`. If the shell has exited meanwhile, a new one starts under the same id. An id that this session has open already is refused with `CONFLICT`. Don't reuse an id right after `CloseAsync`, or the old shell's end may close the new one.

Without an id, a terminal gets a random one, and the first of a session hangs up everything an earlier session left open. So use one way or the other, not both.

In the real session, losing the sandbox closes them all with exit code 129. A node that's down isn't refused there: the terminal opens, prints `ssh`'s message and ends with 255. A reader that falls behind by more than 1024 chunks of output loses the oldest.

### The real session

`SandboxSession` (`Sandbox__Mode=Real`) runs one `Connect` stream to the sandbox's `envmgr`, through `EnvironmentManagerClient`, which also wraps the other RPCs for `sbx`. `SandboxSessionFactory` keeps one gRPC channel per host.

- `OpenAsync` returns once the first dial has connected or failed, at most 10 s, so `Link` is already `Live` or `Reconnecting`. A dial counts as connected when `envmgr` sends the stream's response headers.
- After a drop, it redials with exponential backoff from 1 s, doubling to at most 30 s, with full jitter, reset after a connection has stayed up for 30 s. Every failed dial raises `LinkChanged` with the next `ReconnectAttempt`, and every reattach raises it with `Live`. A stream that another `Connect` replaced (`ABORTED`) redials too, so after a short `sbx exec` against a sandbox that `api` holds, `api`'s session takes the stream back.
- When `envmgr` says the sandbox doesn't exist (`NOT_FOUND`, or `INVALID_ARGUMENT` for a malformed ID), it stops redialing: `State` ends, and every exec, waiting or new, fails with that error.
- Exec replies are matched by `request_id`. A command that's running when the link drops keeps waiting, because `envmgr` keeps the harness's replies until the stream is back. Without a reply within 90 s, the 60 s default timeout plus a margin, it fails with a retryable `UNAVAILABLE` that says the command may have run. A new exec while the link is down fails at once with a retryable `UNAVAILABLE` and the reason.
- Checks, applies and manifest reads are matched by `request_id` too. Without an answer within 30 s, 90 s for an apply, they return a retryable `UNAVAILABLE`, and losing the sandbox answers them at once. The harness doesn't answer them yet (sandbox#56, sandbox#57).
- `State` gets `TopologySnapshot`, `TopologyDiff`, `ClusterEvent` and `ClusterStatus`. Diffs and events are dropped after each (re)connect and after `RequestSnapshotAsync` until a snapshot arrives, so a snapshot always comes first. `RequestSnapshotAsync` does nothing while the link is down, since `envmgr` asks for a snapshot on every reattach.
- Keepalive: an HTTP/2 ping after 20 s of silence, and the connection is dropped if no answer comes within 20 s.

### The fake

`FakeSandboxSession` needs no `envmgr`. Every script boots its cluster first, as the harness reports a real one, in 6 seconds instead of about 50:

| Seconds after opening | On `State` |
|---|---|
| 0 | `ClusterStatus` `BOOTING` |
| 2 | `NODES_UP` |
| 4 | `CONTROL_PLANE_READY` |
| 6 | `READY`, then the first snapshot |

The `steady` script is three nodes (`cp`, `w1`, `w2`), a Deployment `web` with three nginx pods, one per node, through a ReplicaSet, and a Service `web` that selects them. The first snapshot is revision 1. Then, every 20 seconds, one pod is replaced, oldest first, in three diffs that each move the revision on by one:

| Seconds into the cycle | Diff | Events after it |
|---|---|---|
| 15 | The oldest pod goes Terminating and its `selects` edge `NOT_READY`. Its replacement appears Pending, with `owns` and a `NOT_READY` `selects` edge. The Deployment and ReplicaSet show 2 of 3 ready, Progressing, and the Service 2 endpoints. | `Killing`, `SuccessfulCreate` |
| 17 | The old pod and its edges are removed. The replacement is ContainerCreating, with a `runs_on` edge to the old pod's node. | `Scheduled` |
| 20 | The replacement is Running and ready, its `selects` edge OK, the workloads 3 of 3 and Available, and the Service 3 endpoints. | `Pulled`, `Created`, `Started` |

Three other scripts start from the same cluster and loop forever too:

| Script | What it acts out | Events |
|---|---|---|
| `rollout` | 15 seconds in, the Deployment's image changes from `nginx:1.27` to `nginx:1.28`, and a second ReplicaSet scales up one pod at a time, with one extra pod and none unavailable. Each new pod is scheduled at once and is Running and ready 3 seconds later, when one old pod goes Terminating; it's removed 2 seconds after that. The Service keeps 3 endpoints throughout, and the old ReplicaSet stays at 0 of 0. After 15 seconds on `nginx:1.28` it rolls back the same way, scaling the first ReplicaSet up again, as Kubernetes does when the template matches an earlier one. | `ScalingReplicaSet`, `SuccessfulCreate`, `Scheduled`, `Pulled`, `Created`, `Started`, `SuccessfulDelete`, `Killing` |
| `crashloop` | 15 seconds in, the pod on `w1` exits with an error: Error, not ready, its `selects` edge `NOT_READY`, the Deployment and ReplicaSet Warning at 2 of 3 (`MinimumReplicasUnavailable`), and the Service 2 endpoints. It goes `CrashLoopBackOff`, restarts and crashes again after 10 and then 20 seconds, and 20 seconds later it stays Running. Its restarts keep rising from cycle to cycle. | `BackOff` warnings with a rising count, and `Pulled`, `Created`, `Started` on each restart |
| `node-down` | 15 seconds in, the worker running the most pods goes NotReady (an Error cross) and its pods Unknown and not ready, with the Deployment and ReplicaSet Warning. 10 seconds later those pods are marked for deletion and stay Terminating, because their node is gone, while replacements start on the least loaded other nodes and are ready 3 seconds after that. 20 seconds later the node is Ready again and the stuck pods disappear. The next cycle takes down whichever worker then runs the most pods. | `NodeNotReady` on the node, and as warnings on its pods; `TaintManagerEviction`, `SuccessfulCreate`, `Scheduled`, `Pulled`, `Created`, `Started`, `NodeReady` |

**`scenario`** is for building the scenario engine, its panel and the inspector. It doesn't loop: it waits for you. Namespace `shop` has the Deployment `web` with its three pods, and an Ingress `web` for `shop.localhost` whose Service doesn't exist, so its edge is `BROKEN`.

- **Checks** of any kind fail while it's broken and pass once it's fixed, so every scenario can be played through on it. They don't look at the cluster. `observed` is what a real check would say, such as `404`, then the status the check expects.
- **`fix`** in the workstation's terminal repairs it: the Service appears with its edges, and the checks pass.
- **`ApplyAsync` as `ACTOR_SCENARIO`** breaks it again, as starting or resetting a step does. As the learner or the helper it only answers, like `kubectl`, and changes nothing. A document without an `apiVersion`, a `kind` or a name is `INVALID_ARGUMENT`.
- On the other scripts, checks and `ApplyAsync` as `ACTOR_SCENARIO` return `INVALID_ARGUMENT`, because nothing there is a scenario.

And for every script:

- Every kind of change shows up: entities and edges added, changed and removed.
- An event that happens again keeps its ID, and its count rises, as Kubernetes counts repeated events.
- UIDs are version 8 UUIDs derived from the sandbox ID and the object's name, so one sandbox ID always gives the same UIDs. Edge IDs are `<type>:<from_id>:<to_id>`, with `owns`, `runs_on`, `routes_to`, `selects`, `mounts` or `uses` as the type; the harness's topology uses the same names.
- `ReadManifestAsync` writes YAML from the script's cluster at that moment, so it matches the canvas.
- Exec returns `fake: ran <argv> on the workstation` (or `on w2`) and exit code 0. An unknown node is `NOT_FOUND`, an empty command or a missing actor `INVALID_ARGUMENT`.
- **The terminal** is a small line editor with a prompt: it echoes what's typed and handles Enter, Backspace, Ctrl+C, Ctrl+D, Ctrl+L and Ctrl+U, and ignores arrow keys and Tab. It answers `kubectl get pods`, `nodes`, `deployments`, `replicasets`, `services` and `ingresses` (and their short names) from the script's cluster at that moment, so it matches the canvas, plus `whoami`, `hostname`, `stty size` (the size from the last resize), `clear`, `help` and `exit`. Anything else answers that it's a fake and nothing ran. Each `OpenTerminalAsync` opens a separate terminal, whose prompt names its machine (`learner@w1`). On a node it answers no `kubectl`. An unknown node is `NOT_FOUND`, and one that hasn't booted or that the script has taken down is a retryable `UNAVAILABLE`; a terminal that's open when its node goes down ends with 255.
- `DropLink()` and `RestoreLink()` act out a link drop: `Reconnecting`, no frames, and exec and the terminal fail with a retryable `UNAVAILABLE`; then `Live`, the current `ClusterStatus` and, once the cluster has booted, a fresh snapshot. The script keeps running meanwhile, so that snapshot has a later revision. `RequestSnapshotAsync` does nothing while the link is down or the cluster boots, since a snapshot follows either way.

## Layout

```
sandbox/
├── src/
│   ├── KubernetesLearning.EnvManager/     # envmgr: Grpc/, Queue/, Relay/, Lifecycle/, Providers/{Process,Sysbox}/, Diagnostics/; later Providers/Qemu/
│   ├── KubernetesLearning.Harness/        # harness, Native AOT: Hosting/, Transport/, Handlers/, Processes/, Terminals/, Native/, Cluster/, Watch/, Topology/, Diagnostics/; later Faults/, Traffic/
│   ├── KubernetesLearning.SandboxClient/  # ISandboxSession, the factory and AddSandboxClient, Fakes/, Fakes/Scripts/, Fakes/Terminals/, Real/
│   ├── KubernetesLearning.Sbx/            # sbx, the dev CLI: Cli/, Native/
│   └── Shared/                            # Attempt.cs, compiled into the harness, envmgr and SandboxClient
├── tests/                                 # from Milestone 2 or 3
│   ├── SandboxClient.Tests/
│   ├── EnvManager.Tests/
│   ├── Harness.Tests/
│   └── Integration.Tests/                 # envmgr + real harness + SandboxClient on the process provider
├── images/
│   ├── node/                              # the node machine: systemd, sshd, k3s
│   ├── workstation/                       # the workstation container for the Sysbox provider
│   ├── base/                              # Packer (QEMU builder) → the qcow2 sandbox template
│   └── scenarios/                         # custom scenario images, until the `scenarios` repo exists
│       ├── demo-web/                      # v1, v2; replies with its pod name
│       └── traffic-probe/                 # tiny curl loop used by the traffic probe
├── scripts/                               # image builds
├── KubernetesLearning.Sandbox.slnx
├── global.json                            # SDK 10.0
├── nuget.config                           # nuget.org, plus GitHub Packages for KubernetesLearning.*
├── Directory.Packages.props               # package versions, including KubernetesLearning.Contracts
├── Directory.Build.props                  # copy from platform/lint, like .editorconfig; .lint-sync records the commit
└── .github/workflows/                     # ci.yml (platform's dotnet-ci action and the harness AOT publish), pr.yml (the PR
                                           # checks), contracts-bump.yml and lint-sync.yml (the update bot), release.yml
```

Inside every project, interfaces go in `Abstractions/`, data types (records, enums, event args, results) in `Models/`, exceptions in `Exceptions/` and extension-method classes in `Extensions/`, all at the project's root. Everything else lives in a feature folder, such as `Transport/`, `Handlers/` or `Fakes/`. One type per file, named after the type. A type's namespace is the project plus its feature (`KubernetesLearning.Harness.Transport`); the four kind folders never appear in a namespace, so moving a type into one changes no `using`.

## Packages

`KubernetesLearning.Contracts` comes from GitHub Packages, which needs a token even to read a public package. `nuget.config` maps `KubernetesLearning.*` to the organization's feed and reads the token from `GITHUB_PACKAGES_TOKEN`; everything else comes from nuget.org. Once, give the GitHub CLI the `read:packages` scope, then export the token before restoring:

```bash
gh auth refresh --hostname github.com --scopes read:packages
```

```bash
export GITHUB_PACKAGES_TOKEN="$(gh auth token)"
```

A classic personal access token with `read:packages` works too. CI passes its own `GITHUB_TOKEN`. The version is pinned once, in `Directory.Packages.props` (Central Package Management), and the projects reference the package without a version, so the update bot can bump it.

## Local development

Set `GITHUB_PACKAGES_TOKEN` first (see [Packages](#packages)). Build with `dotnet build -c Release` and check formatting with `dotnet format --verify-no-changes`. CI also publishes the harness as Native AOT for linux-x64 and linux-arm64; on a Mac, `dotnet publish src/KubernetesLearning.Harness -c Release -r osx-arm64` checks the AOT build. There are no tests yet.

No VMs run on your machine. For quick runs, start `envmgr` with `Provider=Process`: the harness runs as a plain process and dials `envmgr` over WebSocket, as it does in a real sandbox, with no nodes. From the repo's root, after `dotnet build`:

```bash
Provider=Process Process__HarnessPath=src/KubernetesLearning.Harness/bin/Debug/net10.0/harness StateDir="$TMPDIR/envmgr" dotnet run --project src/KubernetesLearning.EnvManager
```

Then drive it with `sbx` from another terminal, as the [sbx](#sbx) section shows.

### The dev loop

1. **On your own machine:** build, start `envmgr` on the process provider as above, and drive it with `sbx`. It needs no VM and no Docker. `api` and `web` don't need any of this: they run on the fake.
2. **Merge to `main`:** a `feat` or `fix` merge publishes a release (see [Releases](#releases)). Only released versions reach the staging sandbox host, because servers only install what CI built.
3. **On the staging sandbox host:** a few minutes later the release runs on `oracle`, an arm64 Oracle Cloud VM ([ADR 0006 §6](https://github.com/kubernetes-learning-platform/docs/blob/main/adr/0006-staging-and-infra-as-code.md#6-the-sysbox-sandboxes-move-to-oracle-decided-2026-12-08)). `infra`'s `deploy-sandbox.yml` installs it, restarts `envmgr` and checks it with `sbx list`, or puts the previous release back. `sbx` is on the path there and talks to `envmgr` on `127.0.0.1:7070`, and `journalctl -u envmgr` has the log:

   ```bash
   ssh oracle sbx list
   ```

   `oracle`'s `envmgr` runs `Provider=Sysbox`, set by `infra`, so each sandbox there is a set of Sysbox containers with `cp`, `w1`, `w2` and a workstation.
4. **Redeploy or go back:** run `deploy-sandbox.yml` in `infra` by hand with a version, from the Actions tab or with `gh`:

   ```bash
   gh workflow run deploy-sandbox.yml -R kubernetes-learning-platform/infra -f version=X.Y.Z
   ```

The QEMU path is tested later on `home-sbx`, a nested Ubuntu VM on a small home Proxmox server with KVM.

- envmgr settings are env vars only: `Provider`, `Grpc__Listen`, `Harness__Listen`, `Sandbox__MaxConcurrent`, `StateDir`, `Process__HarnessPath`, `Sysbox__NodeImage` and `Sysbox__WorkstationImage` (see [envmgr settings](#envmgr-settings)).
- Harness settings: `Harness__Url`, `Harness__SandboxId`, `Harness__Token` and optionally `Harness__Nodes`, as env vars or in `/etc/kubernetes-learning/harness.env` (see [Harness settings](#harness-settings)).

## Releases

Every `feat` or `fix` merge to `main` publishes a release, versioned from the PR title like `contracts`: `release.yml` calls `platform`'s `sandbox-release.yml`, and `platform`'s README has the version rules. A `docs`, `chore`, `ci` or `build` merge publishes nothing. Each release has:
- the `vX.Y.Z` tag, made by CI
- a GitHub Release with `harness-<rid>` (Native AOT), `envmgr-<rid>` and `sbx-<rid>` (self-contained single files) for **linux-x64 and linux-arm64**, and `SHA256SUMS`. Release files lose their executable bit, so the installer sets it.
- `KubernetesLearning.SandboxClient` at the same version → GitHub Packages
- the node image, `ghcr.io/kubernetes-learning-platform/sandbox-node:vX.Y.Z`, for linux/amd64 and linux/arm64 (see [The node image](#the-node-image))
- the workstation image, `ghcr.io/kubernetes-learning-platform/sandbox-workstation:vX.Y.Z`, for the same two (see [The workstation image](#the-workstation-image)); later also the scenario images (`demo-web`, `traffic-probe`)

After a release, `release.yml` sends a `sandbox-release` dispatch with the version to the private `infra` repo, with the update bot App's token, and `infra`'s `deploy-sandbox.yml` installs that release's `envmgr`, `sbx` and harness on the staging sandbox host, `oracle`, for its architecture (infra#3). It sends `api` a `sandbox-published` dispatch the same way, and the update bot there moves `api` to the new `SandboxClient`, or opens a PR if `api` doesn't build with it.

The qcow2 sandbox template (x64), with the matching harness baked in, is built by Packer through `platform`'s `sandbox-template.yml`. It needs KVM, so it runs on the self-hosted runner on the course VM. This repo is public and can't use that runner, so the private deploy repo starts the build. The template stays on the VM, where the provider picks it up.

Nothing is downloaded at runtime: every image the cluster needs is baked into the sandbox template.

## Known technical risks

Most of the [technical risks](https://github.com/kubernetes-learning-platform/docs/blob/main/ARCHITECTURE.md#10-technical-risks-read-before-milestone-1) land in this repo:
- `KubernetesClient.Aot` has **no watch support**, so the harness reads HTTP watches through one `kubectl proxy` ([Watchers and the topology](#watchers-and-the-topology)).
- .NET has no PTY API. The harness uses `posix_openpt` and `posix_spawn` through P/Invoke ([The learner's shell](#the-learners-shell)), and **never calls `fork()`** from .NET.
- The `api` link breaks whenever `envmgr` restarts. The relay must keep the harness connection open through a drop and resend a full snapshot on reattach. Build this in Milestone 1, not as polish.
- `envmgr` runs on the VM host, next to the stack, and is the only thing a sandbox can reach. Keep the harness endpoint tiny: token check, then frames.
- Scenario checks run real commands in every sandbox every few seconds, so each one must stay cheap.
- Nested virtualization on the course VM is unknown. Without it, the Sysbox provider runs there, and sandboxes share the kernel with the stack. Sysbox running nodes with systemd, sshd and k3s was checked first, on the staging sandbox host's arm64 7.0 kernel, and works (sandbox#12, see [The node image](#the-node-image)).

## Further reading

- [ARCHITECTURE §4 Services](https://github.com/kubernetes-learning-platform/docs/blob/main/ARCHITECTURE.md#4-services-and-their-entry-points) (envmgr and harness internals)
- [ARCHITECTURE §6 Key flows](https://github.com/kubernetes-learning-platform/docs/blob/main/ARCHITECTURE.md#6-key-flows)
- [PROJECT-BRIEF](https://github.com/kubernetes-learning-platform/docs/blob/main/PROJECT-BRIEF.md): the original sandbox design

## License

[MIT](LICENSE)
