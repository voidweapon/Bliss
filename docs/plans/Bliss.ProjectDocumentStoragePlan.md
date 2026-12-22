# Design: 未来项目需求文档与技术文档存放

## Meta

- Status: agreed
- Related issue: [#150](https://github.com/voidweapon/Bliss/issues/150)、[#64](https://github.com/voidweapon/Bliss/issues/64)
- Related ADR: [ADR 0005](../adr/0005-shared-document-graph-core.md)
- Related design: [共享文档图核心设计](Bliss.SharedDocumentGraphPlan.md)
- Decision owner: 用户
- Updated: 2026-12-22

本规范适用于此后新建、需要长期保存需求与技术文档的项目。本规范不授权批量迁移既有文档。

## 存放原则

### 项目根目录

继续用 `docs/epics/<编号>-<slug>/` 作为有 Epic 的项目文档根。需要长期 PRD 或技术文档的工作先有 Epic issue；普通单票改动继续只用 issue 正文，不创建项目目录，也不另起 `docs/projects/`。

`docs/plans/` 只放跨任务计划或政策设计；`docs/adr/` 继续放跨项目、难逆的架构决策；[Doc/](../../Doc) 是旧设计文档，不作为新项目落点。

### 新项目目录

```text
docs/epics/<编号>-<slug>/
  PRD.md
  requirements/
    REQ-<topic>.md
  designs/
    DES-<topic>.md
```

- `PRD.md` 保留问题、目标、非目标、总体交付与导航；它不再兼作所有需求的唯一节点。如果 PRD 本身是一条独立需求，可以登记为 `requirement` 节点；否则不登记。
- 每个可独立变更、独立验收的需求各有一份 `requirements/REQ-<topic>.md`，每份文件是一个 `requirement` 节点；文件名使用对应节点 ID。
- 每份 `designs/DES-<topic>.md` 是一个 `design` 节点，文件名使用对应节点 ID；一份设计可覆盖多条需求，一条需求也可有多份设计。节点通过 `relations.implements` 指向它实现的需求。
- 跨项目架构决策仍只放 `docs/adr/`，项目内部的技术取舍放 `designs/`。ADR 不替代项目技术设计。
- 代码、测试和 YAML 等非文档工件的节点仍按[共享文档图核心设计](Bliss.SharedDocumentGraphPlan.md)放在 `docs/graph/nodes/<ID>.yaml`，不复制进项目目录。

## 语义与权威来源

- 项目需求的正文以仓库里的 `PRD.md`／`requirements/REQ-*.md` 为权威来源。Epic issue 正文只保留摘要、范围、状态和文档链接，不再整份复制 PRD。
- 普通单票需求的 issue 正文仍可直接作为需求权威；它不因本规范自动变成共享图节点。
- 验收记录、任务状态和协作讨论仍以 GitHub issue／PR 为准；仓库中的需求和技术文档负责稳定的需求语义与设计。
- 每个登记的 REQ／DES 文件按共享图的声明格式放在文件起始的 `graph` front matter 中；一个文件一个节点。目录位置只负责导航，不代替稳定 ID。

## 变更生命周期

- 澄清、错字或补充细节：原地修改同一节点，保留原 ID。
- 改变需求或设计的语义，或替代旧节点：新建 ID，并通过 `supersedes` 指向旧节点；不复用旧 ID。
- 历史版本由 Git 保存，不靠复制多份文件或重编号保存历史。

## 现有文档边界

现有 `docs/epics/27-automated-testing/PRD.md` 等文档保持原路径，不做批量迁移；旧目录里直接放 `design-<主题>.md` 的形式也不追改。后续只有在用户单独确认时才移动或改写。

## 待同步的模板与工作流（本轮未改）

| 文件 | 需要同步的内容 |
|---|---|
| [docs/templates/PRD.md](../templates/PRD.md) | 改为新项目目录中的总览／导航；移除“同时作为 Epic issue 正文”的整份复制要求；链接 requirements 与 designs。 |
| [docs/templates/design.md](../templates/design.md) | 默认落点改为 `docs/epics/<编号>-<slug>/designs/DES-<topic>.md`；说明如何声明 `implements` 关系。 |
| `docs/templates/requirement.md`（待新增） | 新增单条需求模板，包含共享图 front matter 与可独立验收的需求正文。 |
| [docs/agents/large-task-workflow.md](../agents/large-task-workflow.md) | 把 PRD／设计文档的路径和存放规则改到本规范。 |
| [docs/templates/ticket.md](../templates/ticket.md) | `Design` 示例路径改为 `docs/epics/.../designs/DES-<topic>.md`。 |
| [docs/agents/issue-tracker.md](../agents/issue-tracker.md) | 阐明项目需求正文的仓库权威来源；Epic issue 用摘要和链接，普通 issue 正文仍是小需求权威。 |
