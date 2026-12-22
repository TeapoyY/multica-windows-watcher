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
| `intervalMinutes` | Schedule interval, 1 to 1440. The installer reads this when registering the task. |
| `confirmSeconds`, `cooldownMinutes`, `verifySeconds` | Time between samples, minimum time between attempts, and post-action observation budget. Individual bounded probes may extend the elapsed verification time. |

## Recovery decisions

1. Confirm that Docker is local and returns a valid Linux engine ID, a complete matching inventory and unique roles. A failed inventory does not prove a container is missing.
2. If enabled, require a binding to the same project, context, engine and three container IDs. If a configured daemon is offline, busy or has outstanding reports, service recovery waits. Optional database wait signals also inhibit container actions. Without configured profiles or SQL probes these protections cannot see that work.
3. Start an exited original database, backend or frontend in that order. For service restarts, require two unavailable routes in the same layer on both samples. HTTP 4xx, redirects or a single failing route do not qualify. The frontend additionally requires a healthy backend. No configuration, image or volume changes are made.
4. The instance lock prevents overlapping scheduled runs. Persist an attempt before invoking Docker. Re-read the target and action immediately before the change. Perform at most one change and check the result against the original binding. A partially recovered stack may require another run after cooldown.
5. If a command times out, the client may have exited while Docker is still working. Verify the current engine, containers and previous operation yourself. Only after checking that no previous change is pending, run `watcher.exe acknowledge` for that instance. This clears the timeout latch and preserves cooldown. A normal read-only check does not clear it.

### Dedicated mode

Use only on an exclusively owned Docker Desktop installation. Desktop restart affects the entire local Docker engine and may interrupt other work. Automatic escalation requires an earlier same-service restart failure with exit code 1 within six hours, an elapsed cooldown, a reconfirmed backend or frontend restart decision, an inactive Swarm, and exactly the three bound containers in a fresh all-container inventory. One additional stopped container blocks it. No inventory can exclude work started concurrently or host-side build tasks. Keep this option off on shared machines. A timeout or missing exit event does not authorize killing host processes. If a Desktop restart is insufficient, investigate the host manually.

## Files, privacy and diagnostics

- The task `MulticaWindowsWatcher-<instance>` runs under the signed-in user at limited privilege. The installer copies UI and CLI files into `%LOCALAPPDATA%\MulticaWindowsWatcher\apps\<instance>`.
- State lives under `%LOCALAPPDATA%\MulticaWindowsWatcher\instances\<instance>`. The dashboard reads the latest observation and up to 150 history entries. The 15-second UI refresh does not initiate a new check. Health results older than 1.5 intervals plus two minutes are marked stale.
- `latest.json` and `history.jsonl` contain role names, times, status codes, diagnostic categories and counts. History rolls over at 2 MiB and keeps one backup. In-progress operations are written to the latest snapshot. The lock, cooldown and binding files are local control data.
- Do not publish settings, engine and container identities, profile files, credentials or unfiltered logs. The Markdown export uses structured fields only. Review timestamps and operational data before sharing. A probe failure alone cannot establish the cause of an outage.
- CLI exit codes are 0 for healthy or recovered, 2 for a detected issue and 3 for blocked or invalid runs. Use `watcher.exe status` and `watcher.exe report` to inspect the most recent saved result. Diagnostic categories are defined in `src/Core/Types.cs`.
- This utility runs without an external reporting service. It makes local Docker calls and HTTP requests to loopback only. Running the application does not need a GitHub account.

## Maintenance

Re-run the installer from an extracted release with `-Instance name` to update an existing instance. Close the dashboard first. Settings and bindings are preserved. To pause or resume, use Windows Task Scheduler. To remove the verified task and desktop shortcut, run `.\Uninstall.ps1 -Instance name` from the release. Settings, history and application files are retained so you can inspect or archive them before manually removing the instance. In the source tree, build the release first. The installer expects its adjacent `cli` and `ui` directories.

If the machine runs more than one deployment, assign different instance names. Never configure two recovery tasks or another supervisor to recover the same project. Test a monitor-only installation before enabling scheduled mutations.
