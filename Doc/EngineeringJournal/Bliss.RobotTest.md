# Robot 测试与 Gameplay 复用灵感

> 归档日期：2026-12-18
>
> 状态：仅灵感记录，不是已批准的设计或实施计划。等 #27 完成后再重新评估。

## 概述

考虑在现有 Unity/Server 分层自动化测试环境之上，再增加一层“真实 Robot 测试”：由 Robot 执行预先编排的流程，例如登录、进入地图、移动、跳跃、交互或后续战斗流程，并断言真实客户端、真实 Server 与业务状态最终一致的结果。

同时保留一个长期设想：Robot 的核心输入/策略能力后续也可能在正式 Gameplay 中复用，例如作为 Bot、NPC 或脚本化角色控制器，而不只是测试专用工具。

## 当前已有接缝

- 客户端角色已有 `IInputSource` 接口，`PlayerInputComponent` 是正式实现，测试中有 `TestInputSource` 先例。
- `InputIntentProcessPipeline` 在 `EarlyUpdate` 读取 `IInputSource`，再进入角色控制与网络流程，是 Robot 驱动真实输入路径的现成接缝。
- 现有测试分层已覆盖 Unity EditMode、PlayMode 协议模拟、PlayMode 真实联调、Server 进程内集成和 Server E2E；Robot 测试应作为更高层的流程验收，而不是替代这些层级。
- 当前 #27 的 Unity 计划把 UI 自动化、进图、场景切换等列为后续演进方向；Robot 测试不应跳过已有分层，也不应直接扩大当前 Sprint 范围。

## 暂记的薄切片想法

如果以后验证这个方向，先尝试最小闭环：

1. 真实 Server + 生产 Init 客户端；
2. Robot 实现 `IInputSource`，挂到 `InputIntentProcessPipeline`；
3. 执行登录 → 进入地图 → 给定移动/跳跃输入；
4. 断言客户端与 Server 可观察状态、响应或事件；
5. 记录流程日志并清理本次启动的进程与 Robot 状态。

该切片只是灵感，尚未确认范围、预算或验收。

## 待研究的问题

- Robot 使用什么 classic AI 方案？候选包括有限状态机（FSM）、行为树（Behavior Tree）、效用 AI（Utility AI）、GOAP、HTN、层级控制、脚本化流程、规则驱动、寻路与转向等；需要比较可维护性、可调试性、确定性、测试覆盖和 Gameplay 复用成本。
- 测试与 Production 能否共用同一套 classic AI 方案？需要判断策略/决策、输入生成、观察、断言和测试控制是否应分离，以及共用实现会不会把测试专用行为、作弊入口或测试依赖带进生产。
- 测试 Robot 与正式 Gameplay Bot 的边界如何划分：生产核心是否只负责策略与 `IInputSource`，测试层是否只负责流程编排、屏障等待、观察和断言？
- 如何保证确定性：按逻辑 tick/帧时间推进还是依赖实际时间；如何处理多角色、网络延迟、Server 权威修正、超时、取消和失败清理？
- 测试 Robot 应走哪条真实链路：Unity 客户端 PlayMode、Player 构建、Server 侧机器人或协议级测试客户端？是否需要 UI 自动化？不同链路的验证范围和成本如何取舍？
- 共享经典 AI 方案时，如何避免测试专用策略/观测接口污染生产程序集；是否需要单独的面向 Gameplay 的 AI/输入接口边界？
- Robot 状态与生产 `Entity`/`Component`、`GameplayWorld`、`LevelScene` 生命周期如何对齐；测试失败时如何保存足够的输入、状态和网络诊断？
- 这套能力与 #27 的后续 Sprint、平台验证、性能验证和现有测试编排器如何衔接；是否需要单独的 Epic 或先作为研究/原型再决定。

## 相关位置

- `Unity/Assets/Scripts/Model/Shard/CharacterControllers/IInputSource.cs`
- `Unity/Assets/Scripts/Model/Shard/CharacterControllers/InputIntentProcessPipeline.cs`
- `Unity/Assets/Scripts/ViewModel/Demo/Player/PlayerInputComponent.cs`
- `Unity/Assets/Scripts/Tests/PhysicalSceneClientTests.cs`（`TestInputSource` 先例）
- `docs/plans/Bliss.UnityTestEnvironmentPlan.md`
- `docs/plans/Bliss.ServerTestEnvironmentPlan.md`
- `docs/epics/27-automated-testing/PRD.md`

## 后续动作

等 #27 完成后再翻出本记录，先做 classic AI 方案与测试/生产共用边界的 research，再决定是否进入设计、wayfinder 或建票；在此之前不把 Robot 测试加入当前 Sprint，也不把这份灵感当作实施承诺。
