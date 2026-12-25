# Win11 验收指南

在 Windows 11 x64 上安装 .NET 10 Desktop Runtime x64 后，解压 `whscheduler-win11-smoke-x64.zip`。这两个验收模式都不读取主程序的配置，也不操作交易程序。

## 布局与交互

从 PowerShell 运行：

```powershell
.\Win11Smoke.exe --layout .\whscheduler-layout-preview
```

此模式使用模拟数据，不调用 PsSuspend。它检查状态栏与周计划栏等高、计划栏与日志栏等宽、PID 翻页、手动按钮状态和按 PID 触发、日志滚动与历史恢复，以及一次性计划弹窗的标签与布局。进程设置验收也会检查底部按钮布局及下载入口是否随路径有效性更新。输出 `dashboard.png`、`one-shot-dialog.png`、`target-settings-dialog.png` 和 `layout-smoke.json`。建议在常用的显示缩放比例下运行。

## PsSuspend 集成

先按 [微软说明](https://learn.microsoft.com/sysinternals/downloads/pssuspend) 接受许可，再通过 PowerShell 把实际的 PsSuspend 路径传给验收工具：

```powershell
.\Win11Smoke.exe 'C:\WHScheduler\bin\pssuspend.exe'
```

此模式只操作自己创建的两个随机命名的测试子进程：一个没有窗口，另一个有两个窗口。验收会确认挂起前两个窗口都已最小化、恢复后没有弹出。结束后清理子进程，并输出 `whscheduler-win11-smoke.json`；通过时退出码为 0，失败时为非零。

## 主程序人工检查

- 首次启动时「启用计划」应关闭，修改后重启应保留；「登录后自启」只影响当前用户。窗口不可拉伸，关闭后可从托盘重新打开。
- 一次性计划可通过箭头打开日历或从时间列表选择。输入 `2026/12/29` 或 `8:31` 后按 Tab 或点击保存，应在对应字段旁显示错误气泡；改为允许的格式（例如 `20261229` 和 `0831`）后，气泡应消失。
- 在「进程设置」临时填写一个不存在的绝对 `.exe` 路径，不用保存。把鼠标移到右下角「微软官方下载」，应显示缺少 PsSuspend 的说明；点击应使用默认浏览器打开微软的 PsSuspend 下载页。改回能找到文件的路径后，按钮应隐藏。
- 在计划关闭时安排一次近期动作，到点后应显示已错过。**开启计划或触发手动操作前，先在「进程设置」将目标切换到无害的测试进程。**
