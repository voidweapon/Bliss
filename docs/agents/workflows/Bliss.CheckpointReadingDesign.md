# 阶段结果触发的渐进式阅读（设计建议）

> **状态**：Gate B 结果的统一流程游标已由 #195 接入（仓库 `Tools/Workflow/workflow_gate.py result --gate B`，review-bridge 调用并保留评审事实）；本文件其余阶段结果（预检 READY、Gate A PASS 等）的自动提示仍是设计建议，尚未接入运行时。本文不改变现有流程、审批、验收或状态来源；除已实现的 Gate B 结果路径外，下文的“建议”“可以”描述未来接入方式，不代表现在已经生效。

## 目的

worker 到达稳定阶段结果后，只接收**下一阶段需要的流程文档入口**，而不是在开工时一次通读所有 workflow，或每修一个发现就重读全套规范。

这是阅读顺序的设计，不是新的用户审批门、验收条件或进度台账。具体规则仍以被链接的原文档为准；本文不复述它们。

## 可触发的稳定阶段结果（原“检查点”）

| 阶段结果 | 可以据此发送下一阶段入口的证据 | 未达到时 |
|---|---|---|
| 预检 READY | 当前 worktree / HEAD 的最新 issue 预检评论，结论为 `READY`；记录按 [`environment-preflight.md`](../../templates/environment-preflight.md)。 | 缺失、`BLOCKED` 或已过期都与当前工作区不符：不进入下一阶段。 |
| Gate A PASS | `.review-git/issues/#<issue>/plan/state.json` 的 `status` 为 `closed` 且 `verdict` 为 `PASS`。 | 不能因 Copilot 自述“方案通过”而切换阶段；`evaluation` issue 不进入实现路径。 |
| Gate B PASS | `.review-git/issues/#<issue>/implementation/state.json` 的 `status` 为 `closed` 且 `verdict` 为 `PASS`。 | 不得据送审请求或自主审查结果宣布 Gate B 通过。 |

三个稳定阶段结果的证据已经是现有产物，不另加“当前阶段”字段、标记或真相源。

## 建议阅读地图

| 时点 | 到达后只先读 | 这一阶段应得到的产物 |
|---|---|---|
| 开工后的第一件事 | [`EnvironmentPreflight.md`](Bliss.EnvironmentPreflight.md) 和预检模板 | 当前机器 / worktree 的真实预检结果 |
| **预检 READY** | [`issue-tracker.md`](../issue-tracker.md) 的 Pre-work acceptance map 与 Task budget and checkpoints；需要时再读相关设计文档 | acceptance map、写域、预算与检查点；随后写方案并送 Gate A |
| **Gate A PASS** | 已批准的 `plan.md` 和当前交付切片；按需读对应验证流程 | 实施与定向验证 |
| **实现完成 → 自审启动前**（worker 内部检查点） | [`WorktreeCodeReviewWorkflow.md`](Bliss.WorktreeCodeReviewWorkflow.md) 的「自审启动前检查点」「增量复审规则」；提示入口见 [`review-entry-checkpoint.md`](../../templates/review-entry-checkpoint.md) | 回报本轮审查入口（mode、snapshot、previous snapshot、上一轮状态等），再启动自主双轴审查 |
| **Gate B PASS** | [`issue-tracker.md`](../issue-tracker.md) 的 Completion gate；[`CommitProtocol.md`](Bliss.CommitProtocol.md) 与 review-followup 模板 | 逐项 completion gate 结果与提交审批请求；不等于已获提交授权 |

实现 / 验证阶段再按改动范围读取对应验证流程（[Server 验证流程](Bliss.ServerValidationWorkflow.md)、[Unity 工作流](Bliss.UnityClientWorkflow.md)）。每阶段只给该阶段需要的入口，不把整份 workflow 正文塞进提示。

### 自审启动前检查点

“实现完成 → 自审启动前”是 worker 根据当前实现状态自行到达的阅读检查点，**不是第四个有外部状态证据的稳定检查点，也不是用户审批门**。不新增状态字段；worker 认为本批实现完成、即将进入自主双轴审查时使用它。

- 到达后先读 [`Bliss.WorktreeCodeReviewWorkflow.md`](Bliss.WorktreeCodeReviewWorkflow.md) 的「自审启动前检查点」「增量复审规则」，可使用 [`review-entry-checkpoint.md`](../../templates/review-entry-checkpoint.md) 的提示模板。
- 检查后先回报本轮审查入口：`mode`、`snapshot`、`previous snapshot`、`full` 的风险触发条件、上一轮状态与 open 发现、本轮改动范围。
- 该检查点的任务是让 worker 先选对复审范围并批量安排发现，不是让 worker 停下来向用户要批准；具体规则以被链接的审查工作流为准。

## 建议的消息形态

到阶段结果后，发送者可以只发一份短提示：

```text
已到达 <检查点>（证据：<实际评论或 state 路径>）。

下一阶段先读：
- <当前阶段所需文档入口 1>
- <当前阶段所需文档入口 2>

读完后的产物是：<下一项交付物>。
继续遵守已批准的范围、预算、worktree / LocalArtifacts 边界以及原有提交审批规则。
```

发送者应：

- 只在阶段结果证据存在时发送下一阶段入口；
- 每阶段限制为 2–3 个入口，优先给文档路径和章节，不复制规范正文；
- 不把“读这份文档”写成用户审批请求，也不因阅读检查点停下来等待回复；
- 仍然在每个阶段保留安全边界：未获批准不 commit / push / close，先核对分支与 worktree，遵守预算审批和 LocalArtifacts 规则。这些约束不能等到后续阶段才告知。

## 已接入与仍待接入的提示位置

1. `Bliss.AgentSessionStartup.md` 的阅读顺序表：说明开工后按检查点接收下一阶段入口。
2. `docs/templates/environment-preflight.md` 尾部：`READY` 后提示预检阶段的下一份阅读入口。
3. `review-bridge` 的 Gate B 结果提示：已由 #195 接入仓库 `workflow_gate.py result --gate B`；Gate A 结果提示仍未迁移。
4. 实现完成、准备启动自主双轴审查时，按上文「自审启动前检查点」，发送 [`review-entry-checkpoint.md`](../../templates/review-entry-checkpoint.md) 的提示入口。

除 Gate B 结果路径外，其余仍是将来实施时的接入点；本文的设计记录不替代上述运行流程或消息发送代码。
