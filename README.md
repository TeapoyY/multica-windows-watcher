# Multica Windows Watcher

[简体中文](README.zh-CN.md) · [Windows download](https://github.com/TeapoyY/multica-windows-watcher/releases/latest) · [Operations guide](docs/operations.md)

A local health monitor for self-hosted Multica on Windows. It reads Docker Compose labels, finds published loopback ports and checks the backend, frontend, proxy, and PostgreSQL container. The dashboard, CLI, and scheduled checks work without an AI service.

![Windows dashboard with synthetic sample data](docs/demo.png)

The screenshot uses `--demo`. It contains no deployment data.

## Quick start

Use Windows x64 with Docker Desktop in Linux container mode, Docker CLI access, Windows PowerShell 5.1 or later and the **.NET 10 Desktop Runtime (x64)**. Run as the Windows user who owns the Docker Desktop session. An existing local Compose project with one database, one backend, and one frontend is required for live checks.

Download and extract the ZIP from [Releases](https://github.com/TeapoyY/multica-windows-watcher/releases/latest). Compare the ZIP's SHA-256 with the published checksum. In the extracted directory, preview the interface without a Docker connection:

```powershell
.\ui\MulticaWatcher.exe --demo --en
```

For a standard installation, set the Compose project name shown by `docker compose ls`:

```powershell
.\Install.ps1 -Project multica
```

This sets up **monitor-only** checks every 60 minutes and shortly after sign-in. It starts one check immediately. Open the desktop shortcut to view results. Windows must be awake with the user signed in. The window may be closed. The scheduled job is independent of the dashboard.

### Try without scheduling

```powershell
.\cli\watcher.exe init --project multica
.\cli\watcher.exe check
.\cli\watcher.exe run
.\ui\MulticaWatcher.exe
```

`check` only probes. `run` saves history and honors the recovery policy in the settings file. The dashboard's **Check now** button is always read-only. The **History** and **Issue draft** tabs let you review a specific check and save a local Markdown summary. Nothing is filed automatically.

### Enable recovery intentionally

For a **new** instance on a dedicated project:

```powershell
.\Install.ps1 -Project multica -EnableRecovery
```

For an existing instance, first run `watcher.exe check` and `watcher.exe bind` using the CLI above. Inspect the results and set `enableRecovery` to `true` in the local settings. Never run competing recovery tools for the same project. If containers are recreated, inspect them before binding again.

- A repeated fault must select the same action twice. The watcher rechecks the engine, labels and immutable IDs before acting. A cooldown and a persistent timeout latch limit retries.
- It can start an exited original container or restart an unreachable backend or frontend. An unhealthy database restart, Docker Desktop startup and dedicated Desktop restart each require additional opt-in. See [scope and limitations](docs/operations.md).
- It never creates containers, pulls images, deletes volumes, changes firewall rules or reboots Windows.

### When Docker lists containers but inspect times out

Version 0.2.0 checks the original routes using a separate list of published ports when the local Docker Desktop engine can prove its scope. An incomplete inspection stays visible as `InspectTimeout`. You can distinguish an HTTP timeout from a connection failure in the dashboard and offline report.

On a **dedicated** host, set `enableRecovery`, `allowDedicatedDesktopRestart` and `allowStalledDesktopRecovery` to `true` after binding. Run `watcher.exe run` while healthy to establish a local baseline. Repeated outages can then qualify for one Docker Desktop restart and targeted starts of any original services left stopped. The watcher checks three consecutive healthy samples before declaring recovery.

**Advanced host option** — `allowDedicatedWslReset` is separate and off by default. It can shut down WSL and forcibly end a verified WSL service process stuck stopping. It requires an already elevated, exclusively dedicated Docker host. The installer continues to register a limited task. Read the [risks and prerequisites](docs/operations.md#dedicated-wsl-reset) before enabling it.

## Settings and data

Each instance has its own folder under `%LOCALAPPDATA%\MulticaWindowsWatcher\instances\<instance>`. The default instance is `default`. Local settings, IDs and history stay on that computer. [Example configuration](docs/settings.example.json).

Use `-Instance name` in the PowerShell scripts or `--instance name` with the CLI and dashboard. Two projects can have separate tasks and settings. Use `--zh` or `--en` for the interface language.

## Build and test

With the .NET 10 SDK on Windows x64, run `./build.ps1` at the repository root. It runs offline tests and packages the dashboard, CLI, scripts and docs in `artifacts/`. No third-party package feed is required. To run the tests alone:

```powershell
dotnet run --project tests -c Release
```

The optional `--live-read` test uses a local default Compose deployment and a read-only PostgreSQL aggregate query. It does not enable recovery.

## Project status

Independent community utility. It is not affiliated with the upstream Multica, Docker or WSL projects. Contributions and sanitized bug reports are welcome. [MIT License](LICENSE).
