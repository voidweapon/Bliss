# 大任务工作流（模板 + 切片 + 门禁）

### 何时算大任务

grill 之后，满足任一条件即视为大任务：跨 >1 个 Sprint、预计 >5 张 ticket、跨仓库/跨端，或单张 ticket 装不进一个上下文窗口。

### 写 PRD

- 必须使用 `docs/templates/PRD.md`，保存为 `docs/epics/<编号>-<slug>/PRD.md`，并作为 Epic issue 正文。
- `Delivery Plan` 章节不得为空：至少包含切片策略、Sprint 表、依赖、门禁。
- 切片的第一张必须是 tracer bullet（端到端的窄路径），后续按垂直切片加厚。
- 需要多方案比较或用户裁决的设计，按 `docs/templates/design.md` 产出设计文档，保存到 `docs/epics/<编号>-<slug>/design-<主题>.md`，并在 PRD 中链接。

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
- 未决问题必须先有状态：`decided` / `deferred` / `待环境`；不得边实现边改判据。

### 门禁

- 开工前：`bash scripts/check-ticket.sh <issue>` 必须通过，并按 `docs/agents/issue-tracker.md` 产出 acceptance map。
- 完成前：按 completion gate 的四状态（verified / unverified / not implemented / blocked）逐项核对；部分交付必须列明缺口。
- 审计：`.github/workflows/meta-audit.yml` 每周生成报告，只报告、不阻断 PR。
- 单票门禁卡的是"开始实现"这个动作，不是"issue 存在"。

### 豁免与过渡

- 不要求 ticket Meta 的 issue：已关闭、标签 `epic`、`legacy`、`icebox`、`needs-triage`、`ready-for-human`。
- `docs/workflow/meta-audit.yml` 的 `cutoff` 之前的 issue 只报告不阻断。
- 旧 issue 补完 Meta 后移除 `legacy` 标签；`legacy` 标签应带到期日。
- 每周回填数量见配置 `backfill_batch`，优先处理仍有执行意图的 open issue。
