# #27 Sprint 1：真实登录实施交接

## 当前状态

2026-12-13 已确认 #27 按成果拆分 Sprint、WIP = 1；首张 tracer-bullet 子票为 [#55](https://github.com/voidweapon/Bliss/issues/55)。本次仅准备实施交接，#55 尚未实施，其 Demo 命令尚不存在。#27 的 [PRD 草案](../../../epics/27-automated-testing/PRD.md)已获用户确认作为规划依据，但仍为 `draft`；Sprint 2–4 的具体 ticket 和 Demo 待各 Sprint 启动前制定。

交接时分支为 `develop_issue_31`，HEAD 为 `77a47b2`，工作区干净。新会话以实际 Git 状态和最新 issue 为准，保留其后的用户改动。

## 新会话开工门槛

1. 按[会话启动流程](../../workflows/Bliss.AgentSessionStartup.md)确认根目录、分支与工作区；读取根、Server、Unity 的 `AGENTS.md`，以及共享源码适用的 `CODING_STANDARDS.md`。
2. 读取 [PRD](../../../epics/27-automated-testing/PRD.md)、[大任务工作流](../../large-task-workflow.md)、[issue 工作流](../../issue-tracker.md)，用 `gh issue view 55` 和 `gh issue view 27` 重新核对验收与依赖。#55 是 #27 的子票，不以 #32 完成为前置；#34 仍依赖 #32，不要更改该依赖或把本票完成等同于 #34 完成。
3. 从仓库根目录执行 `bash scripts/check-ticket.sh 55`。结合实际代码及资源准备情况，按 issue 工作流制作验收映射，列出本票各项的范围、验证命令与断言、平台、预期证据及延期项，并给出预算范围、建议上限和检查点。展示给用户并取得**本次实施切片与预算上限**的明确批准后，再修改代码。旧任务已结算，不沿用其预算或计费基线；仅在用户要求时开启新的消耗跟踪。
4. 确认与项目版本匹配的 Unity Editor、许可证、开发者预备的客户端资源、Server 资源和端口；具体命令及运行边界见 [Unity 工作流](../../workflows/Bliss.UnityClientWorkflow.md)和 [Server 验证流程](../../workflows/Bliss.ServerValidationWorkflow.md)。环境不可用时报告阻碍，不把编译、进程存活或历史记录当作真实登录通过。

## 已确认的 Sprint 1 目标

在 macOS Apple Silicon 上，一条命令构建当前工作区的真实 Server，以现有生产 MainThread 配置启动它，再用 Unity 生产 `Init` 场景和开发者预先准备的资源完成真实登录；同时断言 `ClientSessionComponent`、`Player` 和 `Event_LoginSuccess`。使用合成账号，等待本次 Server 的就绪信号及客户端可靠就绪，不以固定延时或旧日志冒充就绪。

预定 Demo，从仓库根目录执行；**入口尚待实现**：

```bash
python3 SpintTest/real-server-login/Sprint-1/run.py \
  --editor "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"
```

使用项目指定版本和本机实际 Editor 路径。构建、启动、就绪或测试失败必须非零退出并保留本次诊断；只清理本次启动的进程，不关闭其他人的进程或修改开发配置。证据应包括测试报告、Server 和 Unity 本次日志，以及三个断言和清理结果。

Sprint 验收编排脚本放在 `SpintTest/real-server-login/Sprint-1/`；Server 和 Unity 测试保留各自现有位置。#55 当前写域为该目录、`Unity/Assets/Scripts/PlayModeTests/**` 和 `Unity/Tests/**`；若真实启动链需要修改域外文件，先更新 ticket 并重新确认。单票目标不超过 300 行 diff；若无法容纳完整端到端窄路径，先与用户重新讨论切片，不截断验收。

## 可复用入口与延期范围

- `Unity/Tests/run_protocol_playmode_tests.py` 和 `Unity/Assets/Scripts/PlayModeTests/` 是测试入口与登录断言的参考；现有协议组使用 fake 端点和轻量 bootstrap，不能替代生产 `Init`、真实 Server 和真实网络登录。
- 真实 Server 当前须使用完整解决方案构建及正确输出、资源和工作目录；`Server/App/CodeLoader.cs` 在运行时加载 Logic。复用现有启动链，不以进程内集成测试替代真实进程。
- 完整 Server 登录/进图 #32、完整 Unity 联调 #34、Dedicated 调度全面验证、其他平台、性能、资源自动准备及非阻塞负向覆盖留待后续 Sprint。直接阻塞本次主流程的问题优先处理；已实现的检查不因调整而删除，原始验收要求继续保留。

## 交付与提交

按 [completion gate](../../issue-tracker.md#completion-gate) 逐项记录实现位置、实际命令、平台、断言和证据；区分本票、Sprint 与 #27 的完成状态。Sprint 结束前不开始后续 Sprint 实施。完成代码修改后展示变更及引用 #55 的拟提交 Summary/Description，获得明确批准前不提交或关闭 issue。
