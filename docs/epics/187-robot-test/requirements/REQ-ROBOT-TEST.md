---
graph:
  id: REQ-ROBOT-TEST
  kind: requirement
  title: "Robot Test 与 AIBrainRuntime 接缝"
---

# Requirement: Robot Test 与 AIBrainRuntime 接缝

## 背景与问题

现有 Unity 客户端真实联调覆盖到真实登录，现有 Server E2E 使用协议客户端直接组合消息；两者之间缺少一条由预编排 Robot 流程通过生产客户端输入链路驱动角色、验证真实 Server 状态的流程验收层。

未来的 Gameplay Bot 也需要可替换的决策与控制接缝，不能把测试专用策略写进生产代码，也不宜为测试再造一套输入管线。

## 需求

- 提供 Robot Test：在真实 Unity 客户端与真实 Server 上经过生产 Init、登录、进图和输入路径，按 Robot 流程驱动本地角色，并在有界时间内断言可观察的生产状态。
- 提供 `AIComponent` / `AIBrainRuntime` 接缝：`AIComponent` 在 `GameplayWorld` 固定逻辑 tick 驱动 `AIBrainRuntime`；`AIBrainRuntime` 读取当前 Unit 的最小只读观察快照并产出输入意图；`RobotInputSource` 作为 `IInputSource` 适配器把意图交给 `InputIntentProcessPipeline`。
- 首条 Robot 流程直接写成 PlayMode C# 测试代码与少量 helper，不引入专用 Robot 流程格式、JSON 配置、可视化编辑器或 StateTree 资产。
- 输入持续时长按固定逻辑 tick；所有等待都以生产状态条件和有界超时为准，不使用固定 Sleep。

## 验收标准

- [ ] 首条 Robot 流程可在真实 Unity 客户端与真实 Server 上完成 Login → EnterMap → 移动 → 松开停止 → Jump → 断言 → 清理。
- [ ] Robot 输入经 `RobotInputSource` → `InputIntentProcessPipeline` → `CharacterMovementComponent` 驱动本地 Unit；断言基于客户端可观察的生产状态，不直接改 Transform / RuntimeData。
- [ ] `AIComponent` 在固定逻辑 tick 调用 `AIBrainRuntime` 并传入不可变的最小只读观察快照；`AIBrainRuntime` 产出 intent 且不承担测试断言；等待与断言在测试侧 Robot 流程。
- [ ] 输入动作边沿、时间戳和持续输入可被生产输入管线正确消费，每条动作边沿至多交付一次；取消或清理后不残留输入、World、Session 或网络线程。
- [ ] 失败与超时有步骤、条件和上下文的诊断，不卡死，不继续后续步骤；旧结果不能冒充本次成功。
- [ ] 现有 EditMode、协议模拟、真实登录与 Server E2E 回归不受影响。

## 范围边界

- 不做：UI 自动化、直接改 Transform / RuntimeData、Server 内部状态探针、以协议重放代替生产输入路径。
- 不做：Behavior Tree / StateTree 运行时、外部 Brain 接入协议、通用 Gameplay Bot。
- 不做：无视图 Robot、ViewLogic 批量拆分、多客户端、战斗、场景切换、Player 构建自动化、CI。
- 不做：专用 Robot 流程格式、步骤配置格式或可视化编辑器。

## 关联

- 上游／相关需求：none
- 证据：none
- 技术方案：`docs/epics/187-robot-test/designs/DES-ROBOT-TEST.md`
