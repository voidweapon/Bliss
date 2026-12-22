# Design: 共享文档图核心

## Meta

- Status: agreed
- Related issue: [#150](https://github.com/voidweapon/Bliss/issues/150)、[#64](https://github.com/voidweapon/Bliss/issues/64)（暂缓）
- Related ADR: [ADR 0005](../adr/0005-shared-document-graph-core.md)
- Implementation spec: [#160](https://github.com/voidweapon/Bliss/issues/160)（Gate A PASS，2026-12-22）
- Follow-up: [#161](https://github.com/voidweapon/Bliss/issues/161)（图登记辅助工具，待 triage）
- Decision owner: 用户
- Updated: 2026-12-22

本文件记录已收口的共享文档图核心设计（2026-12-22），**不构成实施授权**。#150 与 #64 不合并，核心稳定后由各自的视图消费。

## 目的与边界

共享文档图核心是一个只读派生层：解析显式声明的节点和类型化关系，生成索引、backlinks 与校验结果。它供 #150 的需求追溯视图和 #64 的决策图视图共用，不拥有文档内容，也不是新的台账。

- 文档、issue、配置、代码等原有来源仍是权威；核心不覆盖或自动修复它们。
- 不从正文、普通 Markdown 链接或文件名推断节点和关系。没有显式声明的对象不在首版图中。
- 不修改文档、Git、GitHub 或 `.review-git`；校验只产出诊断。
- 不解析或编译来源工件，不替代编译器、测试、脚本或人工评审。
- 结构性引用检查不等于“链接等于实现正确”；核心不证明实现、决策或验收正确。
- 后续视图只消费共享节点、关系和校验能力；V0 编排器不是本核心的首个试点，也不在本设计中。

## 数据模型

### 节点与 `kind`

每个节点有全局唯一、永不改名的 ASCII 大写 ID。`kind` 表示语义，不表示文件格式；首版为封闭枚举：

| `kind` | 含义 | ID 前缀 |
|---|---|---|
| `requirement` | 需求或流程规则 | `REQ-` |
| `decision` | 决策；ADR 是它的记录载体，不另设 `adr` kind | `DEC-` |
| `design` | 设计或技术方案 | `DES-` |
| `implementation` | 实现 | `IMPL-` |
| `prompt_or_generator` | 提示词或生成器 | `PGEN-` |
| `evidence` | 测试或验证证据 | `EVID-` |

ID 前缀必须匹配 `kind`，后接描述性 slug。标题改动不改 ID；改 `kind` 应新建节点并用 `supersedes` 连接旧节点，不复用已删除的 ID。新增 `kind` 必须显式改 schema。

### 类型化关系

关系总是从源节点指向目标节点，不存在无向关系或泛化的 `related_to`：

| 关系 | 语义 |
|---|---|
| `implements` | 方案或实现兑现需求 |
| `derives_from` | 内容由上游需求或决策推出 |
| `depends_on` | 长期结构前提 |
| `blocked_by` | 当前尚未解除的阻塞，解除后应移除 |
| `supersedes` | 新节点取代旧节点 |
| `validated_by` | 由测试或证据验证 |

允许的源 → 目标 `kind`：

| 关系 | 允许的源 → 目标 |
|---|---|
| `implements` | `design` → `requirement`；`implementation`／`prompt_or_generator` → `requirement` 或 `design` |
| `derives_from` | 任意非 `evidence` → `requirement`／`decision`／`design` |
| `depends_on` | 任意 → 任意 |
| `blocked_by` | 任意 → 任意 |
| `supersedes` | 同 `kind` → 同 `kind` |
| `validated_by` | 任意非 `evidence` → `evidence` |

未列出的源／目标组合报类型不匹配。核心默认把自指及任何关系形成的环视为错误；后续具体视图可以显式覆盖这个策略。边不会自动补成传递闭包；影响面遍历时按需计算。

`depends_on` 与 `blocked_by` 必须区分：前者是结构前提，后者是解除后应消失的临时状态。

### `superseded` 与生命周期

核心不设通用 `status`。一个节点“已被取代”当且仅当存在另一个节点以 `supersedes` 指向它；该状态由关系派生。

未被取代的节点若通过 `implements`、`derives_from`、`depends_on`、`blocked_by` 或 `validated_by` 指向已被取代的节点，报“过期引用”。已被取代的节点可以继续引用旧节点，形成历史链。`accepted`、`proposed`、frontier 等状态留给各视图，不属于核心通用校验。

## 影响面查询

影响面查询只从显式图计算，不推断未声明引用。默认从变更种子出发取传递闭包：

| 关系 | 默认传播方式 |
|---|---|
| `implements`、`derives_from`、`depends_on`、`blocked_by` | 沿箭头反向：若 `A --关系--> B`，B 变化时 A 受影响 |
| `validated_by` | 双向重验关联：源变化时验证它的测试或证据需要重验；证据变化时依赖它的源需要重新确认 |
| `supersedes` | 不传播影响，取代链单独展示 |

例如 `REQ ← implements — IMPL — validated_by → EVID`：修改 `REQ` 先命中 `IMPL`，再经由 `validated_by` 命中 `EVID`。输出将种子单列，每个受影响节点至少带一条从种子到它的最短关系路径，说明“为什么受影响”。

查询种子可以是显式节点 ID，也可以是仓库相对文件路径。路径按整文件粒度精确匹配节点自身的文档／声明文件或 sidecar 的 `sources`；一个路径命中多个节点时全部作为种子。显式节点 ID 不存在则报错；路径未命中任何节点时返回空结果并产生 warning，不报错；已登记来源路径缺失仍按校验规则报错。

## 声明格式与发现范围

### Markdown 文档节点

参与文档在文件起始的 YAML front matter 中，用 `graph` 键声明自身节点；每个声明文件只能有一个节点：

```yaml
---
graph:
  id: REQ-TEST-HYGIENE
  kind: requirement
  title: 测试卫生规则
  relations:
    validated_by: [EVID-TEST-HYGIENE-TESTS]
---
```

`graph` 内允许的字段只有 `id`、`kind`、`title`、`relations`；`sources` 不属于文档 `graph` 块，文档自身文件就是它的隐含来源。`graph` 之外的 front matter（例如 ADR 的 `status`、`date`、`related`）不受核心约束。

### 非文档节点声明

代码、测试、YAML 等非文档工件不修改、不加注释，也不由核心解析；每个节点在 `docs/graph/nodes/<ID>.yaml` 单独声明：

```yaml
id: IMPL-CHECK-TEST-HYGIENE
kind: implementation
title: 测试卫生检查器
sources:
  - Tools/ProjectChecks/check_test_hygiene.py
relations:
  implements: [REQ-TEST-HYGIENE]
```

上述 YAML 均为格式示意，不表示工作树中已经创建了这些节点。

### 通用字段规则

- 必填字段：`id`、`kind`、`title`；sidecar 另有必填的非空 `sources`。
- `title` 是非空字符串，不从文档标题自动推导。
- `relations` 可省略；存在时是从关系名到非空目标 ID 列表的映射。省略表示没有该类关系。
- `sources` 是仓库相对路径字符串的非空列表；路径必须用 `/`、不得越出仓库，并指向现有普通文件。一个节点可以列多个来源，不登记行号、C# 符号或 YAML key。
- sidecar 只能是 `<ID>.yaml`，文件名必须等于该节点的 `id`，仅使用 `.yaml` 扩展名。
- `graph` 块或 sidecar 内的未知字段报 schema 错误；文档 `graph` 外的其他 front matter 不受影响。

首版不要求全库文档迁移。登记规则：

1. 扫描仓库内 Markdown 文件（排除 `docs/templates/`）；只有起始 front matter 含 `graph` 的文档才登记为节点，没有 `graph` 的文档忽略，不解析正文。
2. 扫描 `docs/graph/nodes/*.yaml` 中的节点声明。
3. 不维护另一份发现清单；未登记的文档不进入图，也不会因未登记而产生错误。

### 登记责任

- 共享文档图核心只发现、解析、校验和查询显式声明，不替真实工件生成声明，也不设中央“图登记员”。
- 文档节点的 `graph` front matter 由文档作者维护。需要纳入追溯的代码、测试、YAML 等，由引入或修改该工件的变更负责人在同一个 issue／PR 中新建或更新 `docs/graph/nodes/<ID>.yaml`；已有节点按需更新 `sources` 和关系，不改 ID。
- Epic／需求负责人决定哪些工件必须纳入追溯、哪些关系是验收所需；评审者检查来源与关系是否准确。
- `impact --path` 未命中节点时只产生 `unregistered_path` 警告，不自动补声明。分工由流程和评审保证；校验器只检查已声明内容。

## 校验与结果

### 默认错误项

以下情况均使校验失败：

- 声明损坏或 schema 不合法（缺少必填字段、未知字段、字段类型错误、空列表等）。
- ID 重复，或 ID 前缀与 `kind` 不符。
- 关系目标不存在。
- 关系的源／目标 `kind` 组合不在允许表中。
- 自指或关系成环（核心默认错误；具体视图可显式覆盖）。
- sidecar 的来源路径缺失、不是仓库内现有普通文件，或越出仓库。
- 未被取代的节点通过 `supersedes` 之外的关系指向已被取代的节点（过期引用）。
- 交付节点（`design`、`implementation`、`prompt_or_generator`）不存在仅经 `implements`／`derives_from` 到达任一 `requirement` 的有向路径（孤儿实现）。

`evidence` 没有任何入站 `validated_by` 时只产生警告，不使校验失败。首版不包含 #64 的孤儿决策规则；那属于暂缓的决策视图，解除暂缓时再定义。单个记录损坏只产生对应的错误项，不崩溃、不掩盖或停止其他节点的校验。

退出码：`0` = 无错误（允许有警告）；`1` = 存在校验错误；`2` = 仓库无法读取或调用方式错误。警告不隐藏，也不得把只有警告的结果表述为业务正确或验收通过。

## 触发与接入

核心不内建 daemon、定时器或调度；每次调用都从当前仓库派生，频率由调用层按变更触发：

- CI 在每次 `pull_request` 和 push 到 `main` 时对完整仓库运行校验。不做 `docs/**` 路径过滤，因为节点来源也可能是代码、测试或 YAML。
- 本地在修改声明或来源后按需运行校验；可选启用的 pre-commit 不是唯一发现点。
- 影响面查询只对一次实际变更的节点或文件集合按需运行。
- 首版不新增周期扫描。若以后发现 CI 覆盖缺口，可复用现有每周 issue meta 审计的报告作为只读兜底。

CI 接入先以报告方式运行；等 fixture、试点节点和全库基线校验通过（退出码 `0`，允许警告）后，再将该检查设为阻断项。

## 明确不做项

- 不建立中心边表、新台账或图数据库；不提供写回、自动修复或自动派单。
- 不从正文、Markdown 链接或自然语言推断关系；不解析代码／YAML 的内部结构，不验证符号、行号或语义。
- 不统一各视图的 `status`，不实现决策图或 V0 看板，不解除 #64 的暂缓。
- 跨仓库引用、图形界面、自动影响面裁决不在首版范围。
- 本设计不授权实现，也不改变 #150、#64 的当前状态。

## 首个真实试点

选用仓库内的测试卫生规则闭环：

[Bliss.TestAndBenchmarkConventions.md](../agents/workflows/Bliss.TestAndBenchmarkConventions.md) → [check_test_hygiene.py](../../Tools/ProjectChecks/check_test_hygiene.py) → [test_check_test_hygiene.py](../../Tools/ProjectChecks/tests/test_check_test_hygiene.py) → [dotnet-ci.yml](../../.github/workflows/dotnet-ci.yml)

这条链路包含仓库内的规则、检查实现、测试和 CI。`evaluation → review-bridge` 的真实现与测试在 Git 仓库外，只留作动机示例，不作为首份 schema 的试点验收。

若后续获得实现授权，至少应把以下断言转成可执行命令并取得证据：

- 只含声明和合法关系的 fixture 校验退出 `0`；backlinks 可由入边生成。
- 重复 ID、目标缺失、类型不匹配、自指和成环均退出 `1`，并给出涉及节点。
- 声明损坏或来源路径缺失时退出 `1`，其他节点的结果仍会报告。
- 未被取代的节点引用已取代节点时退出 `1`；来源节点本身已被取代时不报该错误。
- 孤儿交付节点报错；无入站 `validated_by` 的 `evidence` 只报警告且退出 `0`。
- 排除的模板和未登记文档不进入图；sidecar 文件名与 `ID` 不一致时报错。
- 校验不修改来源文件、Git 或 GitHub，也不调用编译器、测试或写操作。

## 后续工具

后续任务 [#161](https://github.com/voidweapon/Bliss/issues/161) 记录了一个便利工具方向（优先考虑 skill）：人只决定哪些工件必须纳入追溯、哪些关系是验收所需，工具承担候选枚举、稳定 ID、节点声明、`sources`、校验诊断、反链与影响面预览等机械工作。该工具不得代人选语义或凭文本推测关系，且在核心可用后另行授权实施。

## 未决问题

以下不属于本轮核心设计的阻塞项：

- 视图如何声明并显式覆盖默认的成环策略，以及视图自有字段的保存方式。
- #64 何时解除暂缓；未来视图与 #161 的实施另行安排。
- 核心实现的具体命令、JSON、验收与预算以 #160 的已批准 spec 为准。
