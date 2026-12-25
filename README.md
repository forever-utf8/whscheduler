# WHScheduler

WHScheduler 是面向**文华财经赢顺云（文华 6）**的 Windows 11 x64 托盘工具。期货公司盘后停机维护交易前置时，文华 6 客户端可能被剔除登录。WHScheduler 会在相应的盘后时段、前置停机前挂起已运行的客户端，让进程暂停执行并保留内存中的登录状态，再在早盘或夜盘前按计划恢复进程。

挂起只保留客户端的本地状态，**不能维持网络连接或保证服务端会话仍然有效**。恢复后若客户端提示重新登录，请照常登录。挂起期间客户端不会处理行情和交易，请勿在需要客户端持续运行时使用。

## 界面示例

![WHScheduler 主界面：进程状态、固定周计划、下一次计划和执行记录](https://github.com/user-attachments/assets/502ce5fa-aab9-45b8-bee7-e7c3afaa5ee5)

## 依赖

- **.NET 10 Desktop Runtime x64**：不随程序包附带。可以从 [微软下载页](https://dotnet.microsoft.com/download/dotnet/10.0) 安装 Windows Desktop Runtime 的 x64 版本（不是普通的 .NET Runtime），也可以在首次启动提示缺少运行时时，按系统指引下载安装。
- **PsSuspend**：请从 [微软 Sysinternals 官方页面](https://learn.microsoft.com/sysinternals/downloads/pssuspend) 下载 [PsTools.zip](https://download.sysinternals.com/files/PSTools.zip)。解压后，将 `pssuspend.exe` 放到 `WHScheduler.exe` 同目录的 `bin` 文件夹（没有就新建），或在「进程设置」中指定它的绝对路径。路径留空时使用 `bin\pssuspend.exe`；当前路径找不到文件时，进程设置会显示「微软官方下载」。首次使用请按微软提示接受许可。

## 快速上手

1. 将 `whscheduler-win-x64.zip` 解压到可写目录，打开 `WHScheduler.exe`。工具只操作已启动的进程，不会代为启动文华 6。
2. 在「进程设置」核对目标进程名。默认是 `mytrader_whsp`（对应 `mytrader_whsp.exe`）。面板支持批量和按 PID 手动挂起或恢复。
3. 确认固定时段适合你的期货公司后，勾选「启用计划」（首次启动默认关闭）。也可安排或取消一条未来的一次性计划。「登录后自启」可单独开启。关闭面板会缩到托盘；关机、休眠、退出程序或关闭计划导致错过的任务，之后不会补执行。

固定周计划使用 **Windows 本地时间**，不随期货公司维护时间或节假日自动调整：

| 星期 | 时间 | 操作 |
| --- | --- | --- |
| 周二至周六 | 02:31 | 挂起 |
| 周一至周五 | 08:31 | 恢复 |
| 周一至周五 | 15:31 | 挂起 |
| 周一至周五 | 20:31 | 恢复 |

配置保存在 `WHScheduler.exe` 同目录的 `settings.json`，最近 200 条执行记录单独保存在 `execution.log`。退出程序后移动整个目录即可保留这两个文件；自定义 PsSuspend 绝对路径不会随目录移动。程序不读取旧版 `%LOCALAPPDATA%` 中的数据。

## 构建

在 Linux（含 WSL）中使用 Podman 容器交叉构建 Win11 x64。容器使用 .NET 10 SDK，宿主无需安装 .NET SDK。构建前，将获准使用的官方 PsSuspend 原件放到仓库根目录的 `bin/pssuspend.exe`（该二进制不提交 Git），再执行：

```sh
podman build --pull=always --output type=local,dest=artifacts .
```

`artifacts/` 会包含主程序 ZIP、Win11 验收 ZIP、容器场景报告和 `SHA256SUMS`。Windows 实机验收步骤见 [Win11 验收指南](https://github.com/forever-utf8/whscheduler/blob/main/docs/win11-smoke.md)。
