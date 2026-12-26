# PRD: <大任务标题>

> 使用方式：复制到 `docs/epics/<编号>-<slug>/PRD.md`，作为项目需求总览和导航；Epic issue 正文只保留摘要、范围、状态与本文链接，不再整份复制 PRD。
> 需求拆分：每条可独立变更、独立验收的需求使用 `docs/templates/requirement.md`，保存到 `requirements/REQ-<TOPIC>.md`；技术方案保存到 `designs/DES-<TOPIC>.md`，使用 `docs/templates/design.md`。若 PRD 本身就是一条独立需求，可在本文件起始加入与 requirement 模板相同的 `graph` 块（`kind: requirement`）把它登记为节点，不再复制同 ID 的 REQ 文件；否则不登记 PRD，各独立需求以 `requirements/REQ-<TOPIC>.md` 为权威。
> 适用门槛：grill 之后判定为大任务（跨 >1 个 Sprint、预计 >5 张 ticket、跨仓库/跨端，或单张 ticket 装不进一个上下文窗口）。

## Meta

- Epic: #<编号>
- Owner: <负责人>
- Status: draft | approved | in-progress | done
- Milestone: <阶段名>
- Related ADR: <链接>
- Created: <YYYY-MM-DD>

## Problem Statement

<谁、在什么场景、遇到什么问题、为什么现在要做。3–5 句，不写方案。>

## Goals

- <可衡量的目标 1>
- <可衡量的目标 2>

## Non-goals

- <明确不做的事，用来防止范围蔓延>

## User Stories

1. 作为<角色>，我希望<能力>，以便<价值>。
2. 作为<角色>，我希望<能力>，以便<价值>。

## Solution

<整体方案：边界、契约、关键取舍。写"是什么/为什么"，不写逐行实现。>

## Delivery Plan

> 本节不得为空。没有这一节，就不算大任务 PRD。

### 切片策略

- 第一张 ticket 是 tracer bullet：<端到端的窄路径，允许硬编码>
- 之后按垂直切片加厚：<顺序与理由>
- 单张 ticket 容量目标：一个 agent 上下文窗口；默认 diff 目标 ≤ 300 行，具体以 ticket 确认的上限为准
- 明确不采用的切法：<例如"先写完整个 DB 层"这类横向切片>

### Sprint 计划

| Sprint | 目标（一句话） | 包含 ticket | Demo 命令 |
|---|---|---|---|
| <2026-W51> | <骨架跑通> | #<n> | `<command>` → <expected> |
| <2026-W52> | <核心路径> | #<n>, #<n> | `<command>` |

### 依赖

- Blocked by: #<n>（原因）
- Blocks: #<n>（原因）

### 完成门禁

- **DoR**：验收命令、写域、非目标、依赖已解除
- **DoD**：测试绿 + 可演示 + PR 小 + 无静默 TODO
- **Sprint gate**：目标达成 + 无未决 P0 + 证据齐全
- **Completion gate**：见 `docs/agents/issue-tracker.md`

## Acceptance（Epic 级）

- [ ] <端到端可观察结果 1>
- [ ] <端到端可观察结果 2>

## Out of Scope

- <后续阶段再做的工作>

## Risks

| 风险 | 影响 | 缓解 |
|---|---|---|
| <风险> | <影响> | <缓解措施> |

## Open Questions

- [ ] <待确认问题>

## Links

- Requirements: `requirements/REQ-<TOPIC>.md`
- Designs: `designs/DES-<TOPIC>.md`
- Tickets: #<n>, #<n>
- ADR: <链接>
- 相关 PR: #<n>
