---
graph:
  id: DES-ROBOT-TEST
  kind: design
  title: "Robot Test 与 AIBrainRuntime 接缝"
  relations:
    implements: [REQ-ROBOT-TEST]
---

# Design: Robot Test 与 AIBrainRuntime 接缝

> 2026-12-27 经 grill-with-docs 与用户确认的共识落盘。本文是设计草案与后续拆票判据，不是实施授权。

## Meta

- Status: draft
- Related issue: #187
- Related ADR: none
- Decision owner: voidweapon
- Updated: 2026-12-27

## 背景与目标

在真实 Unity 客户端和真实 Server 之间，新增一层由预编排的 Robot 流程驱动的流程验收：

- 经过生产 `Init`、`LoginHelper.Login`、`MapHelper.EnterMap`；
- 通过 `IInputSource` → `InputIntentProcessPipeline` → `CharacterRuntimeData` → `CharacterMovementComponent` 驱动本地角色；
- 用生产可观察状态断言移动和跳跃；
- 不通过 UI 自动化，不直接写 Transform / RuntimeData，不绕过 Server 权威。

同时建立 `AIComponent` / `AIBrainRuntime` 薄接缝：Robot Test 先用测试侧的 `ScriptedBrainRuntime`；未来的 Behavior Tree / StateTree、Gameplay Bot 或外部 Brain 复用同一接缝。Robot Test 不是 Gameplay Bot，也不替代现有 EditMode、协议模拟、Server E2E 或真实登录测试。

术语见 [GLOSSARY.md](../../../../GLOSSARY.md) 的「Robot 测试」小节；起源记录为 [Bliss.RobotTest.md](../../../../Doc/EngineeringJournal/Bliss.RobotTest.md)。

## 推荐方案

### 边界与数据流

```text
Robot 流程（PlayMode C# 测试代码；等待、断言、超时、清理）
        ↕ 设置 / 观察
AIComponent（挂在本地 Unit 上，GameplayWorld 固定逻辑 tick）
   ├─ AIBrainRuntime：本切片为 ScriptedBrainRuntime（仅测试侧）
   ├─ 最小只读 Observation 快照：当前 Unit 的位置/朝向/移动状态
   └─ intent → RobotInputSource : IInputSource
                         ↓（EarlyUpdate 采样）
                InputIntentProcessPipeline → CharacterRuntimeData
                         ↓
                CharacterMovementComponent → 网络 → 真实 Server
                         ↓
                客户端可观察的生产状态
```

- `AIComponent`、`AIBrainRuntime` 与 `RobotInputSource` 是共享生产代码；`ScriptedBrainRuntime`、Robot 流程、等待、超时和断言只在测试侧。
- `AIBrainRuntime` 不直接实现 `IInputSource`，也不做断言。`AIComponent` 在逻辑 tick 调用 `AIBrainRuntime.Tick(observation) → intent`；`RobotInputSource` 缓存该 intent，供 `InputIntentProcessPipeline` 在 EarlyUpdate 采样。
- 首版只给 Brain 当前 Unit 的最小只读观察快照（不可变值，不暴露活动组件引用）；不开放任意 World 搜索、目标选择、感知或寻路。
- `RobotInputSource` 应交付与 `PlayerInputComponent` 同形的动作边沿（Down/Pressed/Cancel）、时间戳和持续输入；不能只实现 `GetActionDown`。`GetActionStatus` 返回的边沿只能被消费一次。

### 首切片（Robot Test v0）

1. 启动真实 Server 与生产 Init，按现有真实登录路径完成 `LoginHelper.Login`，等待登录成功状态。
2. 用 `MapHelper.EnterMap` 进入现有有效的 MapId（沿用 Server E2E 当前配置的默认有效地图），等待地图切换完成信号，取得当前 LevelScene 与本地 Unit。
3. 取得本地 Unit 的 `CharacterController` / `InputIntentProcessPipeline`，创建并绑定 `AIComponent` + `ScriptedBrainRuntime`，将 `RobotInputSource` 设为输入源。
4. 执行一条 Robot 流程：记录初始可观察状态 → 保持一个方向的移动输入 → 松开并等待停止 → 触发一次 Jump 边沿 → 等待并断言可观察结果。
5. 无论成功、失败或超时，按单线程取消契约置取消标志、清除输入并复用现有清理路径释放自有 World / Session / 网络线程；TearDown 只在测试体返回后取消仍存活的后台任务，不抢占进行中的等待（详见 PRD「取消与生命周期契约」）。

本切片要求在 `EventHandler_EndCreateLevelScene` 完成生产输入源绑定后，通过公开的 `SetInputSource` 替换为 `RobotInputSource`；不修改生产输入语义，不通过反射改业务状态。首切片不做 UI 自动化，直接调用生产 `LoginHelper` / `MapHelper`。

### 时间与断言

- 逻辑以 `GameplayWorld` 的固定逻辑 tick 为准（当前 `STEP_MILLISECONDS = 50`）。输入持续时长可观察 `CharacterMovementComponent.LogicTimeStamp` 判断，不用渲染帧时长。
- 所有等待都是「生产状态条件 + 有界超时」；墙钟只作超时上限，不用固定 Sleep 编排。
- 移动断言方向性位移和松开后的停止收敛；Jump 用一次真实 Down/Pressed 边沿，断言其可观察效果（如 `WantsToJump` / 跳跃状态 / 纵向位移）。
- 首切片只断言客户端可观察的生产状态（本地 Unit 的 Transform、CharacterMovement 状态与 CharacterRuntimeData），不称为 Server 内部确认，客户端预测值不单独当作 Server 已确认。Server 真值由既有 Server E2E 覆盖；不新增 Server 内部探针或调试协议。
- 具体位移阈值、等待上限和测试 MapId 在实施票中结合当前场景和配置确定。

### 测试形态与证据

- 首条 Robot 流程直接写成 PlayMode C# 测试代码 + 少量 helper；不引入专用 Robot 流程格式、JSON 配置、可视化编辑器或 StateTree 资产。
- 沿用现有真实 Server 启动、就绪、结果归档和仅清理本次进程的约定；每次运行使用新鲜的 NUnit XML、Unity Editor 日志与 Server 日志，旧结果不能冒充本次成功。
- 失败信息至少包含当前步骤、等待条件、超时和可观察的上下文字段。

## 可执行验收断言

测试名与命令以 PRD 固定的 `RobotFlowTests` 用例清单和 `SpintTest/robot/Sprint-1/run.py` 入口为准；本设计要求至少覆盖以下断言：

- 输入适配：持续移动输入/视角/相机朝向可被采样；动作 Down/Pressed/Cancel 边沿以 `(generation, 逻辑 tick, action, status)` 标识、至多交付一次且时间戳有效；`GetActionDown` 不消费边沿；取消或清理后不再产生输入，未交付与迟到边沿被丢弃或清空。
- Runtime 接缝：`AIComponent` 在固定逻辑 tick 调用 `AIBrainRuntime.Tick`，传入不可变的最小只读 Observation 快照，产出 intent；断言流程不直接写 Transform / RuntimeData。
- Robot Test v0：进入真实 Server 的地图后，Robot 流程可通过生产输入管线让本地 Unit 发生方向正确的位移；松开后停止收敛；一次 Jump 边沿产生可观察的跳跃状态变化；全流程无固定 Sleep。
- 失败路径：无输入源、超时、取消或缺少本地 Unit 时显式失败并保留诊断，不卡死、不继续后续步骤。
- 清理：成功/失败/超时后不残留本次活动创建的 World、Session、网络线程或输入源；只清理本次启动的 Server 进程。
- 回归：现有 EditMode、协议模拟、真实登录和 Server E2E 不因本层新增而失效。

## 明确不做项

- 不做 UI 自动化，不点登录按钮或地图选择按钮。
- 不直接改 Transform、RuntimeData 或 Server 状态，也不以协议重放代替生产输入路径。
- 不做 Server 内部状态探针；不以客户端预测值单独证明 Server 状态。
- 本切片不实现 Behavior Tree / StateTree 运行时、通用 Gameplay Bot、外部 Brain 接入协议。
- 本切片不实现无视图 Robot，也不做 ViewLogic 的大规模拆分；该验证性切片另立。
- 不做多客户端、战斗、场景切换、Player 构建自动化、Windows/Ubuntu Unity 验证或 CI。
- 不引入专用 Robot 流程格式、步骤配置格式或编辑器。

## 未决问题

| 问题 | 裁决人 | 状态 |
|---|---|---|
| 无视图 Robot 的共享业务代码可从 ViewLogic 拆出的验证性切片 | voidweapon | deferred；后续另立设计/评估 |
| 外部 Brain 的接入协议与运行形态 | voidweapon | deferred |
| Behavior Tree / StateTree 运行时选型与实现 | voidweapon | deferred；Gameplay Bot 时再评估 |
| 首切片的精确位移阈值、Jump 断言和测试 MapId | 实施票 | open；实施时按场景确定 |

**blocking 未决问题：无。** 本草案未拆 ticket；下一步是 `/to-spec` / `/to-tickets`。
