# Operations guide

## Supported deployment

The defaults cover the standard Docker Desktop layout for Multica. The watcher uses the selected local Docker context, Compose project and service labels, then inspects the published ports. The API and frontend must accept direct HTTP on IPv4 loopback. Port numbers in the configuration are **container ports**. The host port can differ. Ambiguous bindings, duplicate replicas, missing roles and remote Docker endpoints fail closed. Other Compose services are ignored for normal checks.

Copy [the example](settings.example.json) to the instance directory if editing settings manually. Keep all keys in camelCase. Unknown keys fail validation. Stop or disable the scheduled task when editing binding and policy files. Reinstall the task to apply changes to the schedule.

| Setting | Meaning |
| --- | --- |
| `project`, `context` | Compose project label and local CLI context. The accepted endpoints are Docker Desktop's Linux named pipe and the local Docker engine pipe. |
| `databaseService`, `backendService`, `frontendService` | Three distinct service labels. Do not enter container names. |
| `backendContainerPort`, `frontendContainerPort` | Map these TCP ports to one local host port each. IPv4 wildcard and loopback bindings are supported. |
| `readyPath`, `webPath`, `apiPath` | HTTP GET paths. The API path is checked directly and through the frontend. HTTP 200 is expected. Redirects and system proxies are disabled. |
| `profiles` | Optional local daemon profile names, up to 12. Reads the port marker and checks local health, PID, process name and workload counters. No agent task is created. |
| `databaseProbe` | Run an aggregate read-only query against the Compose PostgreSQL container with a three-second SQL timeout. Requires the image's sh, psql, POSTGRES_USER and POSTGRES_DB. No SQL text or individual tasks are retrieved. |
| `enableRecovery` | Opt into mutations only after binding. Default false. |
| `allowDatabaseRestart` | Also allow restarting an unhealthy database if readiness is unavailable. A running database can contain uncommitted work. Default false. |
| `allowDesktopStart` | On a previously bound desktop-linux engine, allow a normal Desktop start if both Docker Desktop processes are absent. Default false. |
| `allowDedicatedDesktopRestart` | See dedicated mode below. Default false. |
| `allowStalledDesktopRecovery` | Enables the additional [stall checks](#stalled-desktop-recovery) on a dedicated desktop-linux engine. Requires `allowDedicatedDesktopRestart`. Default false. |
| `allowDedicatedWslReset` | Allows the [dedicated WSL reset](#dedicated-wsl-reset) sequence, including a possible forced termination of WslService. Requires both dedicated options and an already elevated process. Default false. |
| `intervalMinutes` | Schedule interval, 1 to 1440. The installer reads this when registering the task. |
| `confirmSeconds`, `cooldownMinutes`, `verifySeconds` | Time between samples, minimum time between attempts, and post-action observation budget. Individual bounded probes may extend the elapsed verification time. |

## Recovery decisions

1. Confirm that Docker is local and returns a valid Linux engine ID, a complete matching inventory and unique roles. A failed inventory does not prove a container is missing.
2. If enabled, require a binding to the same project, context, engine and three container IDs. If a configured daemon is offline, busy or has outstanding reports, service recovery waits. Optional database wait signals also inhibit container actions. Without configured profiles or SQL probes these protections cannot see that work.
3. Start an exited original database, backend or frontend in that order. For service restarts, require two unavailable routes in the same layer on both samples. HTTP 4xx, redirects or a single failing route do not qualify. The frontend additionally requires a healthy backend. No configuration, image or volume changes are made.
4. The instance lock prevents overlapping scheduled runs. Persist an attempt before invoking Docker. Re-read the target and action immediately before the change. Ordinary recovery performs one change per run. A partially recovered stack may require another run after cooldown.
5. A timed-out Docker request can still be running inside the engine. The default timeout latch requires manual confirmation. Check the engine and containers and verify no earlier change is pending before running `watcher.exe acknowledge` for that instance. This preserves cooldown. Read-only checks never clear the latch. The optional stall policy below handles one specific timeout on its own.

### Dedicated mode

Use only on an exclusively owned Docker Desktop installation. Desktop restart affects the entire local Docker engine and may interrupt other work. The original dedicated mode requires an earlier same-service restart failure with exit code 1 within six hours, an elapsed cooldown, a reconfirmed backend or frontend restart decision, an inactive Swarm, and exactly the three bound containers in a fresh all-container inventory. One additional stopped container blocks it. No inventory can exclude concurrent changes or host-side builds. Keep all dedicated options off on shared machines.

### Stalled Desktop recovery

1. Enable recovery, bind the original containers and turn on both `allowDedicatedDesktopRestart` and `allowStalledDesktopRecovery`. Run `watcher.exe run` during a healthy period. Confirm `scopeCheck` is null and the instance has a recent `scope.json`. A missing or expired baseline requires another healthy bound run. The two options are disabled in older settings until explicitly added.
2. A full inspection pins the engine, project and three immutable IDs. A separate unfiltered list checks the same IDs, Compose service and configuration labels, named mounts and published ports. A local digest records the layout without saving raw paths. Results older than 24 hours are rejected. Port ranges, one-off containers, unknown mappings and other workloads can prevent verification.
3. A timed-out inspection can use the independently verified list to probe HTTP. It cannot bind, run SQL or issue a container restart. Alternatively, when inspection works but all backend routes time out, the watcher can compare threads in uninterruptible sleep inside the database and backend containers. That optional check requires a shell, awk and a readable proc filesystem. A long query alone cannot trigger this sequence.
4. The web route must return 200 while readiness, direct API and proxied API all **time out**. The two samples and final preflight must match. A refused connection, authentication error or single bad URL is insufficient. Configured agents must be reachable with zero active tasks. Existing terminal reports can wait for the API to return. No daemon is killed, registered or restarted. SQL waits continue to inhibit ordinary container restarts. This separate host recovery can interrupt database work.
5. A failed or timed-out direct backend restart on the same binding since the baseline can qualify after cooldown. Timeout recovery requires a confirmed client exit. Unknown clients, interrupted attempts, earlier release latches and unrelated commands remain blocked. Without an earlier restart, the same stall must be confirmed in two runs separated by cooldown. The watcher waits briefly for concurrent Docker clients, then checks again.
6. The normal action is one Docker Desktop restart. Each previously running original container left exited can be started once, in dependency order. The original IDs, layout, fresh start times and three consecutive healthy observations are required. An unresolved recovery leaves an explicit latch. Check the host before acknowledging it.

HTTP codes in local JSON use `-1` for a timeout, `0` for an unreachable route and `null` when a probe was unavailable. `probeExit` records the failing Docker CLI exit code. `kernelWaits` is null when no reliable count is available. `WaitingForRepeat` means the first confirmed stall is recorded. `NoRecentScope`, `ScopeChanged`, `HostBusy` and `WslScopeUnknown` identify distinct reasons for declining a reset.

### Dedicated WSL reset

**Potential interruption and data loss.** Enable `allowDedicatedWslReset` only on an isolated machine reserved for this deployment, with tested backups and no other WSL users, sessions, builds, containers or compute systems. This replaces the normal restart in the stalled branch. It can shut down all WSL activity and forcibly end the WSL service if a normal stop hangs. Other recovery modes do not use this branch.

The installer registers a limited task. The watcher never requests elevation. Use a trusted, administrator-controlled build and an already elevated interactive process for this option. Establish a fresh healthy baseline in that context. Do not elevate a scheduled task pointing at user-writable binaries or scripts. Windows PowerShell runs the bundled helper with a process-local RemoteSigned policy. Machine policies still apply.

The helper requires the local Desktop Linux engine, a single registered docker-desktop distribution in the loaded user hives, a matching single running WSL VM, verified process paths and an exclusive service. It waits for Docker Desktop to stop, verifies the old VM, requests targeted termination, then checks whether the VM actually disappeared. Only if the same VM survives does it request WSL shutdown. Only a shutdown timeout with that same VM still present permits a normal service stop. After at least 25 seconds in Stop Pending the helper rechecks service type, PID, executable, process start time, handle, VM and workload scope before ending the stuck service process once. The service and Docker Desktop must return and a different VM must be verified. A failed reset can leave Desktop stopped. Inspect the host before retrying.

## Files, privacy and diagnostics

- The task `MulticaWindowsWatcher-<instance>` runs under the signed-in user at limited privilege. The installer copies UI and CLI files into `%LOCALAPPDATA%\MulticaWindowsWatcher\apps\<instance>`. Local `scope.json`, `binding.json` and `attempt.json` can contain identifiers. Keep them private. The desktop dashboard and offline draft use only the observation fields.
- State lives under `%LOCALAPPDATA%\MulticaWindowsWatcher\instances\<instance>`. The dashboard reads the latest observation and up to 150 history entries. The 15-second UI refresh does not initiate a new check. Health results older than 1.5 intervals plus two minutes are marked stale.
- `latest.json` and `history.jsonl` contain role names, times, status codes, diagnostic categories and counts. History rolls over at 2 MiB and keeps one backup. In-progress operations are written to the latest snapshot. The lock, cooldown and binding files are local control data.
- Do not publish settings, engine and container identities, profile files, credentials or unfiltered logs. The Markdown export uses structured fields only. Review timestamps and operational data before sharing. A probe failure alone cannot establish the cause of an outage.
- CLI exit codes are 0 for healthy or recovered, 2 for a detected issue and 3 for blocked or invalid runs. Use `watcher.exe status` and `watcher.exe report` to inspect the most recent saved result. Diagnostic categories are defined in `src/Core/Types.cs`.
- This utility runs without an external reporting service. It makes local Docker calls and HTTP requests to loopback only. Running the application does not need a GitHub account.

## Maintenance

Re-run the installer from an extracted release with `-Instance name` to update an existing instance. Close the dashboard first. Settings and bindings are preserved. To pause or resume, use Windows Task Scheduler. To remove the verified task and desktop shortcut, run `.\Uninstall.ps1 -Instance name` from the release. Settings, history and application files are retained so you can inspect or archive them before manually removing the instance. In the source tree, build the release first. The installer expects its adjacent `cli` and `ui` directories.

If the machine runs more than one deployment, assign different instance names. Never configure two recovery tasks or another supervisor to recover the same project. Test a monitor-only installation before enabling scheduled mutations.
