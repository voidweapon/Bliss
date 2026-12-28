## 环境预检 — <日期时间> — #<issue> — <W1/W2>

<!--
这是开工前预检记录，不是新增验收范围。实际结果不进版本库；放在 issue 评论里，并从 acceptance map / worker 开工提示链接过来。
-->

- 记录时间（时区）：
- 结论：READY / BLOCKED（缺什么）
- 物理机 / OS / arch：
- worktree（绝对路径）：
- branch / HEAD：
- Gate A headAtApproval / 用户同意的 Gate B base：
- planHash：
- Git hooks（`git config --get core.hooksPath`）：

| 检查项 | 预期 / 命令形状 | 本机实际值与实测命令 | 结果 / 证据 |
|---|---|---|---|
| worktree / HEAD / base / planHash 一致 | 当前 worktree 与本题一致；base 用用户同意的值 |  |  |
| Git hooks 启用状态 | `git config --get core.hooksPath`；需要 WorkflowGate 门禁时显式设为 `.githooks` |  |  |
| .NET SDK + Server build / 单测命令 | `dotnet --version`；`dotnet build Server/Server.sln --configuration Debug`；`dotnet test Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj` |  |  |
| Unity 项目版本 | `Unity/ProjectSettings/ProjectVersion.txt` = 6000.3.6f1 |  |  |
| Unity license | `unity license status` / `unity preflight --format json` |  |  |
| Unity Editor 安装路径 | `unity editors --installed --format json` → 完整 `.app` bundle 路径 |  |  |
| `--editor-path` 参数形式 | 当前 CLI 实际接受的形式；记录示例命令 |  |  |
| Editor 批处理启动 / 超时 | 实际 CLI 调用、超时值、退出码 |  |  |
| 日志路径可写 | 本任务独立路径、可写 |  |  |
| 预期验证证据 | Server build / 定向测试数 / Unity 编译日志判据 |  |  |
| 未覆盖 / 环境缺项 | 缺什么、影响哪个验收 |  |  |

新 worktree 的 .NET 预检第一次使用正常的 `dotnet test` / `dotnet build`（允许 restore）或先 `dotnet restore`，不要一开始加 `--no-restore`；`NETSDK1004 / obj/project.assets.json not found` 是 restore 尚未运行的预期信号，正常 restore 不是需要用户审批的环境变更。

除上述正常 NuGet restore 外，失败时：停止并报告“未验证”；不得自动切换 Editor、安装或登记版本。需要一次修正重试时由用户明确批准，并记录结果。

证据位置：<这条 issue 评论的 URL；acceptance map / worker 开工提示引用它。>
