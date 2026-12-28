---
graph:
  id: REQ-<TOPIC>
  kind: requirement
  title: <需求标题>
  # relations:
  #   derives_from: [REQ-<UPSTREAM>]
  #   validated_by: [EVID-<TOPIC>]
---

# Requirement: <需求标题>

> 使用方式：复制到 `docs/epics/<编号>-<slug>/requirements/REQ-<TOPIC>.md`。`requirements/` 下每个文件是一条可独立变更、独立验收的需求，文件名主干必须等于上方 `graph.id`；`PRD.md` 原地登记是例外，见 PRD 模板。项目总览和导航留在 `PRD.md`，设计方案放 `designs/DES-<TOPIC>.md`。
> `requirement` 节点可用 `derives_from`、`depends_on`、`blocked_by`、`supersedes`、`validated_by` 关系，按需写在 `graph.relations`；`implements` 由 `design`／`implementation`／`prompt_or_generator` 指向本节点。不要写 `related_to`，不要手写反链；全部允许组合见 `docs/plans/Bliss.SharedDocumentGraphPlan.md`。

## 背景与问题

<谁在什么场景遇到什么问题，为什么需要它。>

## 需求

<可观察、可验收的能力或规则；不写实现步骤。>

## 验收标准

- [ ] <可观察结果 1>
- [ ] <可观察结果 2>
- [ ] <负向或边界条件>

## 范围边界

- 不做：<明确不在本需求内的内容>

## 关联

- 上游／相关需求：<REQ-... | none>
- 证据：<EVID-... | none>
- 技术方案：<docs/epics/.../designs/DES-<TOPIC>.md | none>
