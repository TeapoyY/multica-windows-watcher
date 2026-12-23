# Multica Windows Watcher

[English](README.md) · [下载 Windows 版](https://github.com/TeapoyY/multica-windows-watcher/releases/latest) · [运维指南](docs/operations.md)

面向 Windows 上自托管 Multica 的本机巡检工具。通过 Docker Compose 标签识别部署，自动发现映射端口。支持桌面界面、命令行、计划任务、受限恢复和离线问题草稿。无需模型、订阅或 API 令牌。

![使用模拟数据的示例窗口](docs/demo.png)

## 快速开始

准备好 Windows x64、Docker Desktop 的 Linux 容器模式、Docker CLI、Windows PowerShell 5.1 或更新版本，以及 **.NET 10 桌面运行时 x64**。使用运行 Docker Desktop 的 Windows 用户。请先部署好 Multica。

从 [Releases](https://github.com/TeapoyY/multica-windows-watcher/releases/latest) 下载 ZIP，核对 SHA-256 后解压。打开解压目录，在 PowerShell 里先看演示界面。演示模式使用模拟数据，不访问本机部署。

```powershell
.\ui\MulticaWatcher.exe --demo --zh
```

用 `docker compose ls` 查看项目名。假设项目名为 `multica`，安装命令如下。

```powershell
.\Install.ps1 -Project multica
```

默认只监控。安装后立即检查一次，以后每 60 分钟检查一次，登录两分钟后也会检查。关闭监控窗口不影响定时检查。用户需要保持登录，关机和睡眠期间无法执行。

### 仅试用，不注册计划任务

```powershell
.\cli\watcher.exe init --project multica
.\cli\watcher.exe check
.\cli\watcher.exe run
.\ui\MulticaWatcher.exe --zh
```

`check` 和界面的“立即检查”只读取状态。`run` 保存结果并遵守配置文件里的恢复策略。“事件日志”可以查看历史，在“问题草稿”中复制或保存脱敏报告。程序不会自动提交内容。

### 启用恢复

新实例可用 `.\Install.ps1 -Project multica -EnableRecovery` 创建并绑定容器。已有实例请先用上面的 CLI 执行 `check`，确认项目正确后执行 `bind`，再将配置文件中的 `enableRecovery` 改为 `true`。容器被重建后需要重新核实、绑定。请勿同时运行两个主动修复同一项目的工具。

连续复测后才允许操作已绑定的原容器，带冷却和超时阻断。可启动已退出的容器、定向重启故障后端或前端。数据库重启、Docker Desktop 启动、专用 Docker Desktop 重启需要分别另行开启。不会删除数据卷、重建容器、修改防火墙或重启电脑。

### Docker 能列出容器，但详情查询超时

从 0.2.0 起，在能核实本机专用 Docker 环境的情况下，程序会通过独立的容器列表读取映射端口，继续检查原有 HTTP 路径。容器详情仍标为未知。界面与离线报告分别显示查询阶段、超时、连接失败和未检测状态。

**仅限专用主机**。绑定后将 `enableRecovery`、`allowDedicatedDesktopRestart` 和 `allowStalledDesktopRecovery` 设为 `true`，在健康时运行一次 `watcher.exe run` 建立可信记录。持续故障经多次核实后才允许恢复 Docker Desktop。若仍有原容器退出，会依次检查数据库、后端、前端，每个原容器最多启动一次。连续三次复验通过才标为已恢复。

**高级选项** `allowDedicatedWslReset` 独立控制 WSL 恢复，默认关闭。它可以关闭 WSL，在停止服务持续卡住时定向结束已经核实的 WSL 服务进程。仅供只有 Docker 发行版、没有其他负载且当前进程已有管理员权限的专机使用。安装程序仍创建普通权限的计划任务，不会自行提权。启用前请阅读[风险和前置条件](docs/operations.md#dedicated-wsl-reset)。

升级时先关闭旧版窗口，从新版解压目录运行 `.\Install.ps1 -Instance default`，实例名按实际配置替换。原有配置和绑定会保留，新增选项默认关闭。

## 本机文件

默认实例的配置与记录位于 `%LOCALAPPDATA%\MulticaWindowsWatcher\instances\default`。通过脚本的 `-Instance` 或程序的 `--instance` 区分多个部署。[配置示例](docs/settings.example.json) 和 [运维指南](docs/operations.md) 说明了端口发现、可选 PostgreSQL 探针、执行端、故障处置和卸载。

在 Windows x64 上安装 .NET 10 SDK 后，从源码根目录执行 `.\build.ps1` 可测试并打包。项目采用 [MIT 许可证](LICENSE)，由社区独立维护。
