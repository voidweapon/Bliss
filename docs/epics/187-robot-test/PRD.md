# PRD: Robot Test 与 AIBrainRuntime 接缝

## Meta

- Epic: #187
- Owner: voidweapon+agent#187
- Status: draft
- Milestone: Robot Test v0
- Related ADR: none
- Created: 2026-12-27

> 本 PRD 是 2026-12-27 经 grill-with-docs 确认的共识落盘。它是实现判据，不是实施授权。

## Problem Statement

现有自动化测试已覆盖 Unity EditMode、客户端协议模拟、真实登录、Server E2E 等层级，但真实 Unity 客户端联调目前只到登录，Server E2E 则直接组合协议消息，没有经过客户端角色输入链路。两种验证之间缺少一条由预编排 Robot 流程驱动真实角色、经过真实 Server 的流程验收层。

未来的 Gameplay Bot 还需要可替换的决策与控制来源；目前没有 `AIComponent` / `AIBrainRuntime` 这样的接缝，测试专用策略也不应进入生产代码或另造一套输入管线。

## Goals

- 在真实 Unity 客户端与真实 Server 上跑通第一条 Robot 流程：登录 → 进图 → 移动 → 松开停止 → Jump → 断言客户端可观察生产状态 → 清理。
- 建立薄且生产安全的 `AIComponent` / `AIBrainRuntime` 接缝；首切片只实现测试侧 `ScriptedBrainRuntime`。
- 保持现有测试分层、生产输入语义和现有回归不变；不引入测试后门、Server 内部探针或通用 Robot 流程格式。

## Non-goals

- 不实现 Behavior Tree / StateTree 运行时、Gameplay Bot 或外部 Brain 接入协议。
- 不实现无视图 Robot，不做 ViewLogic 批量拆分。
- 不做 UI 自动化、多客户端、战斗、场景切换、Player 构建自动化、CI 或跨平台 Unity 验证。
- 不直接改 Transform / RuntimeData，不以协议重放或测试专用 Server 接口代替生产输入路径。

## User Stories

1. 作为测试作者，我希望用真实 Server 和生产 Init 启动一条 Robot 流程，以便验证真实路径而不是 fake 或协议替身。
2. 作为测试作者，我希望通过生产登录入口取得真实 Session 与 Player，以便 Robot 流程从和玩家相同的登录状态开始。
3. 作为测试作者，我希望通过生产进图入口进入一个有效地图，并等待地图切换完成信号，以便后续步骤针对已启用的 LevelScene。
4. 作为测试作者，我希望取得当前 LevelScene 的本地 Unit 及其 CharacterController，以便把 Robot 输入挂到真正的本地角色上。
5. 作为测试作者，我希望通过现有 `IInputSource` 接缝安装 Robot 输入，以便驱动经过 `InputIntentProcessPipeline` 的真实角色路径。
6. 作为测试作者，我希望 `AIComponent` 在 `GameplayWorld` 的固定逻辑 tick 驱动 `AIBrainRuntime`，以便决策与输入采样按确定的时间基准运行。
7. 作为 `AIBrainRuntime` 作者，我希望只读取当前 Unit 的最小只读观察，以便决策不依赖任意 World 搜索或测试专用状态。
8. 作为 `AIBrainRuntime` 作者，我希望产出输入 intent 而不是直接写状态，以便决策来源不承担移动、碰撞或网络职责。
9. 作为测试作者，我希望 `ScriptedBrainRuntime` 按 Robot 流程的预编排步骤产生 intent，以便首切片不需要通用 AI 运行时。
10. 作为测试作者，我希望 Robot 流程以普通 PlayMode C# 测试代码与少量 helper 编写，以便不引入专用流程格式、配置或编辑器。
11. 作为测试作者，我希望输入持续时长用固定逻辑 tick 衡量，以便结果不受渲染帧率影响。
12. 作为测试作者，我希望每个等待都基于生产状态条件和有界超时，以便失败可诊断且不会固定 Sleep 或卡死。
13. 作为测试作者，我希望 Robot 按住一个方向的移动输入后能断言方向正确的可观察位移，以便证明输入确实进入了真实移动路径。
14. 作为测试作者，我希望松开输入后能等待并断言角色停止收敛，以便证明移动不是一次性设置或未受控漂移。
15. 作为测试作者，我希望触发一次 Jump 输入边沿并断言可观察的跳跃状态变化，以便覆盖非持续动作的真实输入语义。
16. 作为测试作者，我希望动作的 Down/Pressed/Cancel 边沿与时间戳被生产输入管线正确消费，以便 Robot 不绕过跳跃 grace time、pending jump 等生产行为。
17. 作为测试作者，我希望失败信息包含当前步骤、等待条件、超时和可观察上下文，以便定位是输入、移动还是场景问题。
18. 作为测试作者，我希望成功、失败、超时和取消都取消运行、清除输入并复用现有清理路径，以便不残留 World、Session、网络线程或输入。
19. 作为测试作者，我希望断言基于客户端可观察的生产状态而非测试专用字段，以便验收不把测试后门当成产品能力。
20. 作为测试作者，我希望首切片不读取 Server 内部状态，以便 Server 只是通过真实网络参与验证。
21. 作为测试作者，我希望现有 EditMode、协议模拟、真实登录和 Server E2E 仍保持通过，以便新增层级不破坏已有测试环境。
22. 作为维护者，我希望 Robot 流程不点击登录或选图 UI，以便首切片不依赖 Unity UI 自动化。
23. 作为维护者，我希望沿用真实 Server 的启动、就绪、结果归档与只清理本次进程约定，以便新增入口不复制一套 runner 规则。
24. 作为未来的 Gameplay Bot 作者，我希望用同一 `AIComponent` / `AIBrainRuntime` 接缝接入 Behavior Tree 或 StateTree，以便测试用策略与生产策略共用宿主而无需重写输入管线。
25. 作为未来的外部决策源作者，我希望通过同一 `AIBrainRuntime` 接缝提供决策而不改变 `IInputSource`，以便外部 Brain 可以替换实现而不替换主接缝。
26. 作为未来的无视图 Robot 作者，我希望它复用同一 Robot 流程与输入模型，但先单独验证客户端业务代码可从 ViewLogic 拆出，以便不把共享业务代码和视图逻辑混在一起。
27. 作为审查者，我希望 Robot 流程只在 `IInputSource` 和公开生产状态这两个接缝上断言行为，以便测试不依赖实现细节。
28. 作为操作者，我希望每次显式运行都产生新鲜的 NUnit XML、Unity Editor 日志和 Server 日志，以便旧结果不能冒充本次成功。

## Solution

新增一层 Robot Test：在真实 Unity PlayMode 客户端 + 真实 Server 上，由 `ScriptedBrainRuntime` 按 Robot 流程产生 intent，经 `AIComponent`、`RobotInputSource : IInputSource` 和 `InputIntentProcessPipeline` 驱动本地 Unit，再对客户端可观察的生产状态做条件等待和断言。

`AIComponent` 挂在本地 Unit 上，在 `GameplayWorld` 的固定逻辑 tick 中调用 `AIBrainRuntime.Tick(observation) → intent`。`AIBrainRuntime` 只读取当前 Unit 的最小只读观察快照并产出 intent，不做断言、不写状态；`RobotInputSource` 缓存最新 intent，由生产输入管线在 EarlyUpdate 采样。首切片只提供测试侧 `ScriptedBrainRuntime`；BT/StateTree 与外部 Brain 留待后续，复用同一接缝。

Robot 流程直接写成 PlayMode C# 测试代码与少量 helper。首条流程覆盖 Login、进入有效地图、安装 `AIComponent` / `ScriptedBrainRuntime` / `RobotInputSource`、移动、松开停止、Jump、断言和清理。等待使用生产状态条件和有界超时，输入时长按固定逻辑 tick；不做 UI 自动化、不直接改状态、不新增 Server 内探针。

## Implementation Decisions

1. **主接缝保持 `IInputSource`。** 新增 `RobotInputSource` 适配器，由它缓存最新 intent 并提供 `IInputSource` 读取；通过既有 `InputIntentProcessPipeline.SetInputSource` 安装。不得直接写 `CharacterRuntimeData`、Transform 或另造输入管线。
2. **新增薄决策接缝 `AIBrainRuntime`。** `AIComponent` 在固定逻辑 tick 调用 `AIBrainRuntime.Tick(observation) → intent`；`AIBrainRuntime` 不实现 `IInputSource`，不承担等待、超时、断言或清理。
3. **首切片只实现测试侧 `ScriptedBrainRuntime`。** Robot 流程与断言只在测试侧；`AIComponent`、`AIBrainRuntime` 和 `RobotInputSource` 放在共享生产代码中。暂不实现 Behavior Tree / StateTree 运行时。
4. **观察面最小化且不可变。** 每个逻辑 tick 把当前 Unit 的身份、Transform 位置/朝向、`CharacterRuntimeData` 与 `CharacterMovementComponent` 的必要移动状态复制为不可变值观察快照；不把活动组件引用交给 Brain，不开放任意 World 搜索、目标选择、感知或寻路。
5. **AIComponent 挂在本地 Unit。** 进入地图并取得本地 Unit 后，由测试通过公开安装路径创建并绑定；Robot 流程不要求新的场景级管理器或全局 AI 注册表。
6. **输入语义与 `PlayerInputComponent` 同形。** `AIBrainIntent` 包含持续移动/视角/相机朝向和一次性 Down/Pressed/Cancel 边沿；边沿由 `AIBrainRuntime` 产出。`RobotInputSource` 在 `GetActionStatus` 首次交付每条边沿时，把它转换为 `GameplayInputActionStatus`，时间戳使用 `TimeInfo.Instance.ClientFrameTime()`（与 `PlayerInputComponent` 相同），随后清除该边沿；`GetActionDown` 返回当前按住状态。逻辑 tick 只决定 Brain 何时产出，不能替代客户端帧时间戳；`GetActionStatus` 的一条边沿至多被消费一次。不能只实现 `GetActionDown`。
7. **首条流程固定为窄路径。** 生产 Init → `LoginHelper.Login` → 等待登录成功 → `MapHelper.EnterMap`（沿用当前配置的有效地图）→ 等待地图切换完成 → 取得本地 Unit → 安装 AI 接缝与 Robot 输入 → 记录初始状态 → 移动 → 松开停止 → Jump → 断言 → 清理。不做 UI 自动化。
8. **测试只替换输入源，不改生产输入语义。** 进图后通过公开 `SetInputSource` 把本地角色的输入源替换为 `RobotInputSource`；不修改既有 `PlayerInputComponent` 的行为。场景切换后的重新绑定不在首切片范围。
9. **逻辑时间优先。** 输入持续时长通过固定逻辑 tick 观测（例如 `CharacterMovementComponent.LogicTimeStamp`），不使用渲染帧时长；等待是“生产状态条件 + 有界超时”，墙钟只作超时上限。
10. **只断言客户端可观察的生产状态。** 可观察字段是本地 Unit 的 `TransformComponent` 位置/朝向、`CharacterMovementComponent` 的移动状态，以及 `CharacterRuntimeData` 的跳跃/消费状态；断言方向性位移、松开后的停止收敛和一次 Jump 边沿的可观察效果。它们是客户端可观察状态，不能称为 Server 内部确认；客户端预测值也不单独当作 Server 已确认。Server 真值仍由既有 Server E2E 覆盖；若以后需要服务端确认字段，另立只读观察设计。
11. **错误路径显式化。** 缺少输入源、本地 Unit、地图完成信号，或等待超时/取消时，步骤必须显式失败并保留步骤上下文；任何路径都要清理本次输入、World、Session 和网络线程。
12. **运行与证据沿用既有约定。** 复用 #27 的真实 Server 启动、就绪、显式运行、唯一进程清理以及新鲜 NUnit XML / Editor 日志 / Server 日志约定；不新增 CI。
13. **复用现有测试夹具。** 生产 Init、登录等待、World 清理和 PlayMode 帧泵沿用现有真实登录助手的模式，优先复用或提取共享 helper，不复制整套启动器。
14. **不新增流程格式。** Robot 流程是 PlayMode C# 测试代码 + 少量 helper；不新增专用 Robot 流程格式、JSON 配置、可视化编辑器或 StateTree 资产。
15. **`RobotInputSource` 的归属理由。** 它只做 intent → `IInputSource` 的适配，没有等待、断言或测试依赖；它让 Robot Test 与未来 Gameplay Bot 共用生产输入管线。名称来自首个消费者 Robot Test；若 v0 后仍无第二个消费者，再在后续评审其名称与存放位置，不把它扩成测试专用状态接口。

## Testing Decisions

- 好的测试只验证外部行为：从 `IInputSource` 送入输入，观察生产输入意图、移动状态与客户端可观察状态的变化；不测试私有字段、内部调用顺序或测试专属后门。
- 主验证走现有最高接缝：真实 PlayMode 客户端 + 真实 Server。单元级测试只用于 `RobotInputSource` 的输入/边沿/时间戳，以及 `ScriptedBrainRuntime` 的步骤状态，避免借此替代真实链路。
- 测试预期以可观察结果为目标：方向性位移、松开后的停止收敛、Jump 边沿的可观察跳跃状态变化；使用有界条件等待和适当容差，不绑定固定墙钟睡眠或渲染帧数。
- 先例：真实登录 PlayMode 测试用于生产 Init + 真实 Server 的启动/等待/清理；`PhysicalSceneClientTests` 的 `TestInputSource` 证明 `IInputSource` 可替换；Server E2E 已证明有效地图与进图流程可运行。
- 失败路径也要测试：无输入源、未取得本地 Unit、等待超时、取消时必须明确失败并清理；不留下 World、Session、网络线程或输入状态。
- 现有 EditMode、协议模拟、真实登录与 Server E2E 继续作为回归门。首次 Robot 测试只新增自己的入口与结果，不替换或放宽这些测试。
- 每次显式运行必须产生新鲜 NUnit XML、Unity Editor 日志和 Server 日志；旧结果不得冒充本次输出。测试只清理本次启动的 Server 进程。
- 不在测试中点击登录/选图 UI，不读取 Server 内部状态，不新增测试专用观察 API。

## Delivery Plan

### 切片策略

Robot Test v0 拆为三张按顺序交付的 ticket；具体票号在 `/to-tickets` 生成。以下为每张票的 diff 增删合计上限；已由用户在 [#187 评论](https://github.com/voidweapon/Bliss/issues/187#issuecomment-8124798323) 确认并写入拆票 Meta；T1 是端到端 tracer bullet。

| 切片 | 目标 | 范围概览 | 预算上限（diff 增删合计） |
|---|---|---|---:|
| T1 — Robot Test tracer bullet | 真实客户端路径的最窄闭环 | Login → EnterMap → 测试侧最小 `IInputSource` → 移动 → 松开停止 → Jump → 断言 → 清理；新增独立 Robot PlayMode runner 入口与结果校验 | 800 行 |
| T2 — AI 接缝 | `AIComponent` / `AIBrainRuntime` / `RobotInputSource` 进入路径 | 固定逻辑 tick、不可变观察快照、intent 与一次性边沿、`ScriptedBrainRuntime`、相关单元测试；用这条接缝替换 T1 的输入源 | 400 行 |
| T3 — 失败、取消与诊断 | 对边界与失败路径的验收 | 超时、断言失败、TearDown 取消（仅取消测试体返回后仍存活的后台任务）、重复取消、迟到 tick/边沿、清理残留、步骤诊断与事件时序矩阵回填 | 300 行 |

- 预算估算依据：现有真实登录测试约 245 行测试 + 244 行 helper；T1 还要加入进图、本地 Unit 查找、最小输入源与独立 runner 入口。T1 上限因此显式定为 800 行，不沿用默认 300 行；T2/T3 各自独立验收。
- T1 不提前实现 `AIComponent` / `AIBrainRuntime`、BT/StateTree 空壳或完整负向路径；T2/T3 不重做 T1 的真实 Server 启动与登录。
- 不按“先写完 AI 框架，再接测试”的横向切法；每张票都要有自己的可演示结果。
- 未完成 `/to-tickets` 前，ticket 编号留空；本 PRD 不代表已拆票或已获实施批准。

### Sprint 计划

| Sprint | 目标（一句话） | 包含 ticket | Demo 命令 |
|---|---|---|---|
| Sprint 1 | Robot Test v0：真实客户端与真实 Server 的输入到可观察结果闭环 | 待 `/to-tickets`：T1 → T2 → T3 | `python3 SpintTest/robot/Sprint-1/run.py --editor "<Unity Editor 可执行文件>" --confirm-resource-compatibility`（实现后提供） |

Demo 的期望结果：退出码 0；本次运行目录中的新鲜 NUnit XML 包含下方「Robot Test v0 必需 PlayMode 用例」清单中的用例（T1 阶段 1 条；T3 完成后 7 条），名称与数量与 runner 的 `REQUIRED` 列表完全一致且全部 Passed；目录中同时有 `editor.log`、`server.log`、`server-build.log`、`runner.log`、`environment.json`；Server 就绪信号来自本次子进程输出；测试只清理本次 Server 进程，测试拥有的 World、Session、网络线程与输入无残留。运行目录使用 `Unity/TestResults/RobotPlayMode/<UTC timestamp>-<nonce>/`，不与 #34 的 `RealServerLogin` 结果混用。

**Runner 入口决定**：新增独立 `SpintTest/robot/Sprint-1/run.py` 及 Robot PlayMode 测试组。不得只把新用例塞进 `SpintTest/real-server-login/Sprint-2/run.py`：该入口硬编码 `-testFilter RealServerLoginTests` 并校验固定用例清单，不能代表 Robot 的必需用例。可复用既有的 Server 启动、就绪、日志、资源确认与清理模式，但不改变 #34 的既有入口与验收。新入口的失败也必须返回非零，旧 XML/日志不能冒充本次结果。

#### Robot Test v0 必需 PlayMode 用例（runner `REQUIRED` 权威清单）

Robot PlayMode 测试类名固定为 `RobotFlowTests`（无命名空间，位于现有 PlayMode 测试目录）；以下完整 NUnit 用例名固定。runner 用与 #34 `REQUIRED_REAL_TESTS` 相同的全名格式校验名称与数量，并校验每条为 Passed；清单外的用例不能替代或替换清单内用例。

| 归属 | 用例名 | 验证 |
|---|---|---|
| T1 | `RobotFlowTests.LoginEnterMapMoveStopJumpAssertsClientObservableState` | 主流程：真实登录 → 进图 → 移动 → 松开停止 → Jump → 客户端可观察状态断言 → 清理；含清理后无残留检查 |
| T3 | `RobotFlowTests.StepTimeoutFailsStopsAndCleansUpOnce` | 步骤超时：失败诊断、取消、不进入下一步、finally 清理一次 |
| T3 | `RobotFlowTests.AssertionFailureStopsBeforeNextStep` | 条件断言失败：失败诊断、不进入下一步、清理一次 |
| T3 | `RobotFlowTests.CancelBeforeNextStepPreventsNextStep` | 显式单线程排序：条件刚满足、进入下一步前取消 → 不开始下一步 |
| T3 | `RobotFlowTests.CancelledRunIgnoresLateTickAndEdge` | 取消后迟到逻辑 tick 不推进 AI、不产出或交付新边沿，输入保持中性 |
| T3 | `RobotFlowTests.TearDownCancelsLingeringBackgroundTask` | 测试体返回后仍存活的后台任务由 TearDown 取消并停止，清理一次 |
| T3 | `RobotFlowTests.RepeatedCancelAndSecondTearDownCleansUpOnce` | 重复取消、已清理后再次 TearDown 不重复清理 |

- **固定数量**：T1 恰好 1 条；T2 不新增 PlayMode 用例（它新增一次性边沿等单元测试，并让 T1 主流程经新接缝复跑），Robot Test v0 必需 PlayMode 用例仍为 1 条；T3 恰好新增 6 条，使 v0 最终为 7 条。T1 票的 Acceptance 必须固化 T1 的 1 条及对应 `REQUIRED`；T3 票的 Acceptance 必须固化 T3 的 6 条，并在 T3 验收时把 runner `REQUIRED` 更新为这 7 条全部 Passed。runner 在 T1 阶段按 1 条校验，T3 完成后按 7 条校验。

**T1 runner 复用与行数边界。** T1 新建独立 `SpintTest/robot/Sprint-1/run.py`。如果它从现有 `SpintTest/real-server-login/Sprint-2/run.py`（当前 801 行）复制或抽取共享 helper 到共享模块，新增、删除和移动的行（diff 增删合计）都计入 T1 的 ≤800 行上限；T1 acceptance map 必须写明复用方式（复制到 Robot 入口 / 抽取共享 helper 模块）与预计行数影响。任何抽取都不得改变 #34 入口、`-testFilter RealServerLoginTests`、其固定必需用例清单、结果路径约定或验收。若预计将超过 T1 的 800 行上限，停下按预算检查点向用户重新确认上限；不得静默超限、削减必需用例或减少验收。

### 环境与首切片前置事实（T1 acceptance map 必须记录）

- macOS 上的项目指定 Unity Editor 版本与许可证；显式传入与 `ProjectVersion` 匹配的 Editor 可执行文件。
- 资源兼容性若不可验证，沿用 `--confirm-resource-compatibility` 人工确认；不得把确认当作兼容性已验证。
- Server 就绪只认本次子进程实时输出的 `Server Init Success`；启动超时或提前退出即失败。
- T1 开工前在 acceptance map 记录：有效 MapId（当前既有默认候选 5）、出生点、可移动方向、位移阈值与容差、Jump 断言、等待上限；按实际环境预检后的结果填写。若地图/出生点不能支持移动或跳跃，停下报告并换可验证地图。
- T1 使用上述 Demo 命令；环境门禁沿用现有真实登录测试的超时/资源确认/端口预检约定，不新增 CI。

### 取消与生命周期契约（事件时序矩阵摘要）

**执行模型。** Robot 流程的步骤与等待都在 Unity 主线程的单个 `[UnityTest]` 协程内串行执行；没有后台驱动循环，也不支持跨线程或异步抢占取消。每次运行只有一个测试拥有的取消入口（取消标志／`ETCancellationToken`）。

**取消入口与生效点。**

- **步骤内取消**：步骤等待循环在同一主线程的下一次迭代判定上限和断言条件；超时或断言失败时由同一线程置取消标志，并立即结束该等待。它不需要也不能被外部抢占。
- **TearDown 取消**：`[UnityTearDown]` 只在测试体返回（成功、失败或提前返回）之后执行，**不能抢占测试体内正在进行的等待**。它只取消并等待测试体返回后仍存活的后台任务或未完成异步操作（若有），再做同一路径的幂等收尾。成功结束后的 TearDown 也走该清理路径。
- **显式排序取消（测试用）**：测试体可在同一主线程的明确位置同步调用取消入口，用来验证“条件刚满足、尚未进入下一步”时的先后关系；这是单线程顺序，不是并发竞态。

**唯一的顺序模型。** 取消入口在主线程置标志的那一刻是取消的线性化点；之后所有主线程判定都观察到已取消：不再进入下一步；等待循环以取消结束（仅步骤内取消）；`AIComponent` 不再推进；`RobotInputSource` 清空未交付边沿并输出中性输入（移动/视角/相机朝向归零、按住状态复位）；不再继续断言。取消幂等；finally 只清理一次本次 World、Session、网络线程；Server 进程只由 runner 清理。

| 身份／状态与时序 | 事件或动作 | 必须满足的结果 | 验证 |
|---|---|---|---|
| Running，步骤等待中 | 步骤上限到达（等待循环同一主线程判定） | 步骤失败；置取消标志；等待以取消结束；不进入下一步；finally 清理一次 | T3 负向测试 |
| Running，步骤等待中 | 条件断言失败 | 同上 | T3 |
| Running，步骤条件刚满足、尚未进入下一步 | 测试体在同一主线程显式调用取消入口（显式排序） | 取消线性化点早于下一步入口检查 → 不开始下一步；清理一次 | T3 显式排序测试 |
| Cancelled | 再调用一次取消入口（单线程串行） | 幂等；无第二次清理 | T3 |
| Cancelled | 迟到的逻辑 tick／intent（主线程，取消后） | `AIComponent` 不推进；不产出或交付新边沿；输入保持中性 | T3 |
| 测试体已返回，仍有后台任务／未完成异步操作存活 | TearDown 取消 | 后台任务观察到取消并停止；无新 tick／边沿；不进入下一步（测试体已结束）；清理一次 | T3 |
| 已清理 | 再次 TearDown | 不重复清理 | T1/T3 |
| 同一动作边沿 | 第二次 `GetActionStatus` | 不重复返回；边沿至多交付一次 | T2 |
| 本次运行结束 | 清理完成后 | World／Session／网络线程无残留；只清理本次 Server 进程 | T1/T3 |

**一次性边沿契约（T2）。**

- **边沿身份**：一次运行有一个 generation；每条边沿由 `(generation, 产出它的逻辑 tick 序号, action, status)` 唯一标识。同一逻辑 tick 对同一 action 至多产出一条边沿。连续输入（移动／视角／相机朝向）和按住状态按最新值覆盖，不产生边沿、不排队。新 generation 是新的边沿身份，不继承旧边沿。
- **发布与消费**：`AIComponent` 在固定逻辑 tick 的主线程中把 intent 发布给 `RobotInputSource`；发布本身不消费边沿。`GetActionStatus(List<...>)` 在主线程把队列中未交付的边沿按产出顺序追加到 result 并清空队列；这次调用是每条被交付边沿的消费线性化点，之后该边沿永不再次返回。`GetActionDown(action)` 只返回当前按住状态，不消费边沿。边沿时间戳在交付时取 `TimeInfo.Instance.ClientFrameTime()`（与 `PlayerInputComponent` 相同，对应采样帧而非产出 tick）。
- **消费后、迟到与取消**：重复调用 `GetActionStatus` 对同一批边沿返回空；取消后新发布的边沿被丢弃、永不交付；取消时已发布但未交付的边沿被清空；跨 generation 的旧边沿不得进入新运行。调用方若持有上一 generation 的引用或晚到的 intent，`RobotInputSource` 以 generation 校验拒绝，不产生边沿、不覆盖当前运行状态。
- **验证**：T2 单元测试至少覆盖首次交付与时间戳、二次 `GetActionStatus` 为空、`GetActionDown` 不消费边沿、`GetActionStatus` 期间不丢边沿（按序全部交付）、取消丢弃未交付与迟到边沿、新旧 generation 隔离。T2 acceptance map 必须把上述身份、线性化点、消费后与迟到处理逐项写成触发输入、期望结果与验证方式。

**未覆盖**：跨线程／异步抢占取消竞态（本契约所有入口都在主线程串行，无可触发的并发取消）；场景切换后的输入重绑；跨运行共享状态（除 generation 隔离外）；不通过生产输入管线的协议重放。

**DoR 门禁**：T1、T2、T3 的 acceptance map 都必须按 `docs/templates/event-timing-matrix.md` 展开上述适用于本票的项，逐项写触发输入、期望结果与验证方式；T2 必须把一次性边沿的身份、线性化点、消费后与迟到／generation 处理纳入其 acceptance map。实现后按模板回填 `verified` / `implemented, unverified` / `not implemented` / `blocked` 及实现位置与证据。缺少矩阵不得进入实现。

### 依赖

- Blocked by: none。
- Blocks: 后续无视图 Robot 验证、Gameplay Bot 的 BT/StateTree 接入（尚未建票）。

### 完成门禁

- **DoR**：每张 ticket 的 acceptance map（单一任务记录，不另建跟踪文档）在开工前包含：已接受切片、验收命令、写域、非目标、依赖已解除；按模板展开的事件时序矩阵（T1/T2/T3 全部适用；T2 覆盖一次性边沿），并记录环境预检事实与行数批准评论；**模型请求预算**——计划范围与不确定性、主要成本驱动、建议上限（与行数上限是两个独立口径，分别批准），以及检查点（start gate、高成本工作前后、首次完整评审、预算上限）；`spend-guard` 的基线／结算记录，或在无法计量时记录 `不可计量 / 未实测`（不得用计划估算冒充实际用量）。模型请求预算与行数上限均须有开工前的 issue 评论批准记录；缺少任一项不得进入实现。
- **DoD**：测试绿 + 可演示 + 改动小 + 无静默 TODO。
- **Sprint gate**：目标达成 + 无未决 P0 + 证据齐全。
- **Completion gate**：按仓库 completion gate 记录每一验收项的 verified / unverified / not implemented / blocked 状态。

## Acceptance（Epic 级）

- [ ] 第一条 Robot 流程可在真实 Unity 客户端与真实 Server 上完成 Login → EnterMap → 移动 → 松开停止 → Jump → 断言 → 清理。
- [ ] Robot 输入经 `RobotInputSource` → `InputIntentProcessPipeline` → `CharacterMovementComponent` 驱动本地 Unit；断言基于客户端可观察的生产状态，不直接改 Transform / RuntimeData。
- [ ] `AIComponent` 在固定逻辑 tick 调用 `AIBrainRuntime` 并传入不可变的最小只读观察快照；`AIBrainRuntime` 产出 intent 且不承担测试断言；等待与断言在测试侧 Robot 流程。
- [ ] 输入动作边沿、时间戳和持续输入可被生产输入管线正确消费；取消或清理后不残留输入、World、Session 或网络线程。
- [ ] 失败与超时有步骤、条件和上下文的诊断，不卡死、不继续后续步骤；旧结果不能冒充本次成功。
- [ ] 现有 EditMode、协议模拟、真实登录与 Server E2E 回归不受影响。

## Out of Scope

- UI 自动化、直接改 Transform / RuntimeData、Server 内部状态探针、以协议重放代替生产输入路径。
- Behavior Tree / StateTree 运行时、外部 Brain 接入协议、通用 Gameplay Bot。
- 无视图 Robot、ViewLogic 批量拆分、多客户端、战斗、场景切换、Player 构建自动化、CI。
- 通用 Robot 流程格式、步骤配置格式或可视化编辑器。
- Windows / Ubuntu 的 Unity 验证（现有平台范围不变）。

## Risks

| 风险 | 影响 | 缓解 |
|---|---|---|
| 地图出生点附近缺少可移动空间或碰撞阻挡 | 移动/跳跃断言不稳定 | 使用已验证的有效地图；在实施票确认场景中的可移动方向与阈值 |
| 20Hz 逻辑 tick 与渲染帧率不同 | 断言或观感不稳定 | 用逻辑 tick 定输入时长，用条件等待与容差，不按渲染帧断言 |
| 客户端预测值与 Server 确认混淆 | 把预测当成服务器事实 | 首切片只把客户端可观察生产状态当作证据，不称为 Server 内部确认；Server 真值仍由 Server E2E 覆盖 |
| 新增 AI 接缝过度设计或污染生产 | 维护成本、测试专用行为入生产 | `AIComponent` / `AIBrainRuntime` 保持薄；`ScriptedBrainRuntime` 和断言只在测试侧 |
| 未来无视图 Robot 与现有 ViewLogic 耦合 | 共享业务代码无法复用 | 另立验证性切片，先查清 `Event_EnableLevelScene` 等核心装配提取边界 |
| 复制真实登录 runner 与清理 helper | 两套启动/清理规则漂移 | 复用或提取既有 helper 与 runner 约定，不改变 #27 的既有入口 |

## Open Questions

- T1 开工前必须在 acceptance map 和验收计划中记录精确的 MapId、出生点、可移动方向、位移/Jump 阈值与容差、等待上限及环境预检结果（见「环境与首切片前置事实」）。
- 切片预算已确认：T1 800 / T2 400 / T3 300 行（[#187 评论](https://github.com/voidweapon/Bliss/issues/187#issuecomment-8124798323)）。
- 无视图 Robot 的 ViewLogic 提取验证、外部 Brain 接入、BT/StateTree 选型均已 deferred 到后续设计。

## Links

- Requirements: [REQ-ROBOT-TEST](requirements/REQ-ROBOT-TEST.md)
- Designs: [DES-ROBOT-TEST](designs/DES-ROBOT-TEST.md)
- Tickets: 待 `/to-tickets`
- Glossary: [GLOSSARY.md](../../../GLOSSARY.md) 的「Robot 测试」小节
- Origin: [Bliss.RobotTest.md](../../../Doc/EngineeringJournal/Bliss.RobotTest.md)
