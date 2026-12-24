# WHScheduler

Win11 x64 托盘工具。它不负责启动目标程序，只按 Windows 本地时间调用官方 PsSuspend 挂起或恢复已经存在的进程。

## 安装与使用

1. 使用微软 **.NET 9 Desktop Runtime x64**（不是普通的 .NET Runtime）；如已安装，无需再装 .NET 8。微软已结束对 .NET 9 的官方支持。
2. 解压 `whscheduler-win-x64.zip` 到固定目录。从 [微软 Sysinternals](https://learn.microsoft.com/sysinternals/downloads/pssuspend) 获取 PsSuspend，放入同一目录（默认文件名 `pssuspend.exe`），或在「进程设置」选择官方可执行文件。请先按 Sysinternals 提示接受许可；工具不会代你接受，也不会随包分发该程序。
3. 打开 `WHScheduler.exe`。默认目标为 `mytrader_whsp`，默认**不启用计划**。确认目标和权限后再勾选「启用计划」。此开关和一次性计划会保存到 `%LOCALAPPDATA%\WHScheduler\settings.json`。
4. 「登录后自启」只在当前用户登录时从托盘启动，不会改变「启用计划」。关闭面板会缩到托盘；从托盘选择「退出并停止调度」才真正退出。移动或删除程序前先取消自启。工具不会绕过 UAC；如果目标权限较高，自启实例可能不能操作它，此时应检查执行记录及使用账户。
5. 双列仪表板的窗口和各栏高度固定。「当前状态」按 PID 顺序显示实际的 PID 和 Name，进程较多时用栏内翻页按钮。只有底部「执行记录」可纵向滚动，按时间、动作、结果展示最近 200 条，重启后仍保留。

| 星期 | 本地时间 | 动作 |
| --- | --- | --- |
| 周二至周六 | 02:31 | 挂起 |
| 周一至周五 | 08:31 | 恢复 |
| 周一至周五 | 15:31 | 挂起 |
| 周一至周五 | 20:31 | 恢复 |

从「下一次计划」右上角可安排或取消一次性计划。日期框可直接输入，也可点框内箭头打开日历。日期只接受 `YYYY-MM-DD` 或 `YYYYMMDD`（如 `2026-12-29` 或 `20261229`）；时间只接受 `HHMM` 或 `HH:MM`（如 `0831` 或 `08:31`），也可从列表选择。格式有误时，离开该输入框或点击保存会在对应字段旁显示气泡。保存时统一为 `yyyy-MM-dd HH:mm`。同一分钟已有固定计划时，动作相同或相反都不能保存。已错过的计划不补执行：包括关机、休眠、程序退出，或开关未开启。计划在调用外部命令前记账，所以中途退出也不会重放；时钟向后调整时，不重复执行早于或等于最近已处理的固定时点。结果为「无需执行」时，没有再次调用 PsSuspend。

工具先匹配进程名、再逐 PID 读取 Win11 线程挂起计数，确认动作必要才调用 `pssuspend.exe PID` 或 `pssuspend.exe -r PID`，之后复核。状态未知、同 PID 内线程状态混合、或者恢复目标有多层挂起时，跳过并报告，不盲目循环。读取计数依赖 Win11 的原生查询，若权限或系统不支持则不会猜测。外部程序并发修改进程状态时，检查和外部命令之间仍可能有竞态；不要同时用其他工具操作同一目标。

## WSL 容器编译

每次先从本地同步源码到 `wsl:~/dev/whscheduler`（排除 `.git`、密钥、本地数据和产物），再在该目录执行：

```sh
# 只交叉编译与打包，不运行验收场景
podman build --pull=always --target compile-output --output type=local,dest=artifacts-compile .
# 最终构建，运行容器验收，只导出产物
podman build --pull=always --output type=local,dest=artifacts .
```

宿主只运行 Podman，不需要 `dotnet`，不会在宿主安装 SDK、运行时或 NuGet 包。SDK 10 在容器内编译，发布目标为 framework-dependent .NET 9 / Win11 x64。最终输出两个 ZIP、可重复的 `whscheduler-scenarios.json` 和 `SHA256SUMS`。

## Win11 验收

先按微软指引接受 PsSuspend 许可，再解压 `whscheduler-win11-smoke-x64.zip` 并从 PowerShell 运行：

```powershell
.\Win11Smoke.exe 'C:\Tools\pssuspend.exe'
```

另外可以用模拟数据生成仪表板截图 `dashboard.png`、一次性计划弹窗截图 `one-shot-dialog.png` 和 `layout-smoke.json`，不读取主程序设置、不调用 PsSuspend：

```powershell
.\Win11Smoke.exe --layout .\whscheduler-layout-preview
```

布局验收检查状态与周计划等高、计划与日志等宽、PID 翻页、日志滚动、历史记录恢复，以及一次性计划弹窗的完整标签和共用边框。建议在常用显示缩放下运行，再在主面板人工检查：用日期框内箭头选日期、用时间列表选时间；分别输入 `2026/12/29` 和 `8:31` 后按 Tab 或保存，应见对应气泡而非格式错误弹窗；改为允许的格式后，原气泡应消失。

验收只操作自己创建的两个随机命名的子进程，并在结束后清理它们，输出 `whscheduler-win11-smoke.json`。正常退出码为 0；失败时为非零。验收不读生产配置，不控制交易程序。主面板另做人工验收：首次启动开关为关闭，切换后重启能保留；窗口不可拉伸，关闭后可从托盘重新打开；自启开关只影响当前用户；在开关关闭时安排近期的一次性动作，到点后应显示已错过。开启开关做人工动作验收前，务必在进程设置切换到无害的测试进程。
