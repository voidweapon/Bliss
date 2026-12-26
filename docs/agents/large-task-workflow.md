# 大任务工作流（模板 + 切片 + 门禁）

### 适用范围

本工作流（含 PRD/ticket 模板、ticket Meta、Sprint 与 `check-ticket.sh` 门禁）只适用于通过「何时算大任务」判定的大任务及其 ticket。普通 bug、chore、文档改进、审查 follow-up 等普通 issue 不走本工作流：不要求 ticket Meta，不跑 `check-ticket.sh`，不排 Sprint；按 [issue-tracker.md](issue-tracker.md) 的通用 issue 流程执行。Gate A/B 不是大任务专属，普通 issue 需要时也可以使用。

### 入口分流：雾重先 wayfinder

- 若 grill 之后仍看不清目的地或路线，或连规划本身都装不进一个上下文窗口，先走 `/wayfinder`：在 issue tracker 上用 map 与决策票把雾推开。雾散后，把 `Decisions so far` 的裁决折成 `docs/templates/PRD.md` 的 PRD（需要时另落 `docs/templates/design.md` 设计文档或 ADR），再回到本工作流拆票、排 Sprint。
- 若方向已清楚，只是满足下面「何时算大任务」的任一条件，直接走本工作流，不经过 wayfinder。
- wayfinder 的 map 与决策票（`wayfinder:*` 标签）是规划工件，不是实现票：不要求 ticket Meta，不走 `check-ticket.sh` 开工前门禁，不排 Sprint，也不进入 meta-audit 门禁。到 PRD 为止；之后新建的实现票一律使用 `docs/templates/ticket.md`。

### 何时算大任务

grill 之后，满足任一条件即视为大任务：跨 >1 个 Sprint、预计 >5 张 ticket、跨仓库/跨端，或单张 ticket 装不进一个上下文窗口。

### 设计讨论

- 按 `grill-with-docs` 的 frontier 方式组织：只问当前前提已定、可答的问题，一轮问完；用户触发该技能时直接使用。
- 上呈前先过四道过滤：
  1. **frontier**：前提未定的问题留到下一轮；
  2. **阻塞性**：问题必须写明阻塞的下游决策、实现动作或验收项，写不出的不问；
  3. **不可逆/影响面**：只上呈影响公共 API、协议/数据格式、范围边界、预算或跨模块契约的问题；可逆默认值由代理按证据决定并记录假设；
  4. **事实自查**：子代理能查到的不问用户；提问时附已查到的证据与代价。
- 数量只做安全阀：单轮软上限 8 个需裁决问题；超过 8 个真正阻塞的问题按依赖拆轮，不丢问题；确认都在关键路径上时允许超限并说明。
- 问题格式固定：`阻塞：<下游决策/验收>` + 选项与代价 + 推荐与证据（不写空泛的「推荐」）。
- 裁决写入设计文档或 ADR（`docs/templates/design.md`、`docs/templates/adr.md`），交接里引用。

### 写 PRD

- 必须使用 `docs/templates/PRD.md`，保存为 `docs/epics/<编号>-<slug>/PRD.md`。PRD 是项目需求总览与导航；Epic issue 正文只保留摘要、范围、状态与文档链接，不再整份复制 PRD。每条可独立变更、独立验收的需求使用 `docs/templates/requirement.md`，保存到 `docs/epics/<编号>-<slug>/requirements/REQ-<TOPIC>.md`，作为需求正文的权威；若 PRD 本身是独立需求，按 PRD 模板原地登记，不再另复制同 ID 的 REQ 文件。
- `Delivery Plan` 章节不得为空：至少包含切片策略、Sprint 表、依赖、门禁。
- 切片的第一张必须是 tracer bullet（端到端的窄路径），后续按垂直切片加厚。
- 需要多方案比较或用户裁决的设计，按 `docs/templates/design.md` 产出项目内技术方案，保存到 `docs/epics/<编号>-<slug>/designs/DES-<TOPIC>.md`，并在 PRD 中链接；跨项目架构决策使用 ADR 模板放 `docs/adr/`。

### 拆 ticket

- 必须使用 `docs/templates/ticket.md`。
- 每张 ticket 的 `Meta` 段必须包含且非空：`Sprint`、`Part of`、`Acceptance`、`Write scope`。
- `Design` 指向该 ticket 依赖的设计文档（相对仓库根路径）；没有设计文档时写 `none`。
- `Blocked by` 表达先后，不要用 sub-issue 表示顺序；sub-issue 只表达"父子组成"。
- 一张 ticket 只允许改 `Write scope` 内的路径；越界必须先改 ticket。
- 大任务的第一张 ticket 标记 `Slice: tracer-bullet`。

### 迭代节奏

- 默认 1–2 周一个 Sprint，WIP = 1。
- 每个 Sprint 一个可演示目标；Demo 命令写在 PRD 的 Sprint 表里。
- Sprint 结束前不开始下一个 Sprint 的实现；未完成项手动移到下一个 Sprint。
- Sprint 专用验收脚本按功能和 Sprint 存放在仓库根目录的 `SpintTest/<功能>/Sprint-<编号>/`，用于调用 Server 和 Unity 测试；Server 与 Unity 测试本身保留各自的现有位置。

### 实施

- 首轮实施先对照 `Design` 的推荐方案与未决问题，记录「已确认方案 vs 当前实现」的偏差。
- 涉及并发／生命周期、取消／退休、消息准入或同标识重建的 ticket，实现前按 [事件时序矩阵](issue-tracker.md#pre-work-acceptance-map)（[模板](../templates/event-timing-matrix.md)）写入 acceptance map；[Spec 审查](workflows/Bliss.WorktreeCodeReviewWorkflow.md#并发与生命周期切片的-spec-审查) 按矩阵核对。矩阵未写或适用交叉点没有验证，不进入实现，也不能视为完成。
- 未决问题必须先有状态：`decided` / `deferred` / `待环境`；不得边实现边改判据。

### 门禁

- 开工前：`bash scripts/check-ticket.sh <issue>` 必须通过，并按 `docs/agents/issue-tracker.md` 产出 acceptance map。
- 完成前：按 completion gate 的四状态（verified / unverified / not implemented / blocked）逐项核对；部分交付必须列明缺口。
- 审计：`.github/workflows/meta-audit.yml` 每周生成报告，只报告、不阻断 PR。
- 单票门禁卡的是"开始实现"这个动作，不是"issue 存在"。

### 豁免与过渡

- wayfinder 的 map 与决策票（`wayfinder:*` 标签）：规划工件，不是实现票，不要求 ticket Meta（见「入口分流」）。
- 不要求 ticket Meta 的 issue：已关闭、标签 `epic`、`legacy`、`icebox`、`needs-triage`、`ready-for-human`、`follow-up`、`evaluation`（普通 issue，不是大任务 ticket）。
- `docs/workflow/meta-audit.yml` 的 `cutoff` 之前的 issue 只报告不阻断。
- 旧 issue 补完 Meta 后移除 `legacy` 标签；`legacy` 标签应带到期日。
- 每周回填数量见配置 `backfill_batch`，优先处理仍有执行意图的 open issue。
