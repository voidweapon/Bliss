---
graph:
  id: DES-<TOPIC>
  kind: design
  title: <主题>
  relations:
    implements: [REQ-<TOPIC>]
---

# Design: <主题>

> 使用方式：项目内技术方案复制到 `docs/epics/<编号>-<slug>/designs/DES-<TOPIC>.md`；跨项目架构决策使用 ADR 模板放 `docs/adr/`。ticket 的 `Design` 字段指向对应项目设计文档。
> 适用：实现前存在多种方案，或需要用户裁决的决策。本文是实施判据，不是实施授权。

## Meta

- Status: draft | agreed | superseded
- Related issue: #<编号>
- Related ADR: <链接 | none>
- Decision owner: <人 | 待定>
- Updated: <YYYY-MM-DD>

## 推荐方案

<一段话说清推荐做法；仍有候选时给出比较与推荐理由。>

## 可执行验收断言

- `<命令或测试>` → <期望结果>
- <负向/边界用例>

## 明确不做项

- <本轮明确不做的事，防止范围蔓延>

## 未决问题

| 问题 | 裁决人 | 状态 |
|---|---|---|
| <问题> | <人 / 待定> | open / decided / deferred |
