# 会话产物：复盘 / 工作内容总结 / 交接

本目录集中存放 agent 会话的产物。`Doc/` 只保留项目设计文档；agent 工作流见 `docs/agents/workflows/`，测试环境计划见 `docs/plans/`。新增会话产物先判断是否属于下面三类之一，不再散落到 `Doc/` 根目录。

## 目录

| 目录 | 放什么 | 何时写 |
|---|---|---|
| `retrospectives/` | 环境改进复盘：按会话证据提出候选改进（含证据、建议、验收、落点） | 一个会话或一组会话结束、需要改环境时 |
| `summaries/` | 工作内容总结：跨会话的交付、决策、遗留与成本 | 多个会话推进同一 issue、需要摊开全貌时 |
| `handoffs/` | 实施交接：让新会话无歧义接手的当前状态 | 任务未完成、需要换会话继续时 |

## 命名

- 复盘：`Bliss.AgentSessionRetrospective.<YYYY-MM-DD>[.<主题>].md`
- 总结：`Bliss.AgentSessionSummary.<YYYY-MM-DD>[.<主题>].md`
- 交接：`<Issue 或主题>Handoff.md`（沿用现有 `Bliss.<主题>Handoff.md`）

## 交接模板（固定四段）

1. 已确认方案（引用设计文档路径与版本/commit）
2. 与当前实现的偏差
3. 未完成项（含验收缺口与阻塞）
4. 验证证据（实际跑过的层级与结果）

## 进度

- 环境改进建议进度总表：[retrospectives/STATUS.md](retrospectives/STATUS.md)（由 `Tools/Retro/retro_status.py --write` 生成，状态仍以各复盘为准）。

## 索引

| 文档 | 类型 | 日期 |
|---|---|---|
| [Bliss.AgentSessionRetrospective.2026-11-20.md](retrospectives/Bliss.AgentSessionRetrospective.2026-11-20.md) | 复盘 | 2026-11-20 |
| [Bliss.AgentSessionRetrospective.2026-11-27.md](retrospectives/Bliss.AgentSessionRetrospective.2026-11-27.md) | 复盘 | 2026-11-27 |
| [Bliss.AgentSessionRetrospective.2026-12-13.issue31.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-13.issue31.md) | 复盘 | 2026-12-13（issue#31 三轮） |
| [Bliss.AgentSessionRetrospective.2026-12-19.issue32.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-19.issue32.md) | 复盘 | 2026-12-19（#32 部分提交与关闭） |
| [Bliss.AgentSessionRetrospective.2026-12-24.issue87.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-24.issue87.md) | 复盘 | 2026-12-24（#87 子代理目录边界） |
| [Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-25.issue50-51.md) | 复盘 | 2026-12-25（#50/#51 owner mailbox） |
| [Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-26.sprint3.md) | 复盘 | 2026-12-26（Sprint 3 长任务） |
| [Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md](retrospectives/Bliss.AgentSessionRetrospective.2026-12-27.sprint4.md) | 复盘 | 2026-12-27（Sprint 4 收口） |
| [Bliss.AgentSessionSummary.2026-12-13.issue31.md](summaries/Bliss.AgentSessionSummary.2026-12-13.issue31.md) | 总结 | 2026-12-13（issue#31 三轮） |
| [Bliss.RootOwnerSchedulingHandoff.md](handoffs/Bliss.RootOwnerSchedulingHandoff.md) | 交接 | #50 Root owner 调度 |
| [Bliss.Sprint1RealLoginHandoff.md](handoffs/Bliss.Sprint1RealLoginHandoff.md) | 交接 | Sprint 1 真实登录 / #55 |
| [Bliss.EnvironmentImprovements.2026-12-14.md](handoffs/Bliss.EnvironmentImprovements.2026-12-14.md) | 交接 | 环境改进工作流（2026-12-14） |
| [Bliss.MultiAgentOrchestratorHandoff.2026-12-21.md](handoffs/Bliss.MultiAgentOrchestratorHandoff.2026-12-21.md) | 交接 | 多 Agent 编排器规划（试点收尾后，2026-12-21） |
| [Bliss.OrchestratorSharedGraphHandoff.2026-12-21.md](handoffs/Bliss.OrchestratorSharedGraphHandoff.2026-12-21.md) | 交接 | #150/#64 共享图模型与编排器 V0 关系（2026-12-21） |

## 相关

- 开工流程：`docs/agents/workflows/Bliss.AgentSessionStartup.md`
- 审查流程：`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`
- 验证入口：`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`、`docs/agents/workflows/Bliss.UnityClientWorkflow.md`
- 设计计划：[Agent 编排器混合路径](../../plans/Bliss.AgentOrchestratorHybridPathPlan.md)、[项目文档存放规范](../../plans/Bliss.ProjectDocumentStoragePlan.md)、[共享文档图核心](../../plans/Bliss.SharedDocumentGraphPlan.md)、[Server 测试环境](../../plans/Bliss.ServerTestEnvironmentPlan.md)、[Unity 测试环境](../../plans/Bliss.UnityTestEnvironmentPlan.md)
- 项目文档：[自动化测试 PRD](../../epics/27-automated-testing/PRD.md)、[Robot Test PRD](../../epics/187-robot-test/PRD.md)
- 大任务工作流：`docs/agents/large-task-workflow.md`
