---
status: accepted
date: 2026-12-19
related: none
---

# 受控多 agent 并行试点

## Context

Bliss 的 open issue 数量持续上升，而当前主要推进方式是单个 Copilot 会话。2026-12-19 快照：36 个 open，其中 20 个 `ready-for-agent`、3 个 `needs-triage`；所有 open issue 都无 assignee。现行流程要求 WIP = 1、Sprint 内顺序实施、ticket 带 Write scope 与 Blocked by，并在 commit 前取得用户批准。#85–#89 是一条串行依赖链；旧 `ready-for-agent` 票多缺 Meta；按用户已确认的准入门槛筛选后，当前没有可直接选取的候选票。

本次试点的目的是验证多 agent 并行是否值得，而不是把并行开满。

## Decision

- **成功判据**：记录 claim 到 accepted 的墙钟时间（等待用户审批与外部 Gate A/B 的时间单列）、每票 model requests 与预算、双轴审查轮次及发现到返工、合并冲突与集成后回归失败、用户审批/审查耗时。Go 条件：入选票全部按现有门禁通过，每票不超过票面预算，墙钟时间比同类单 agent 基线短至少 25%，审查轮次和返工不增加。若基线取不到，只记录、不设 25% 阈值。`accepted_at` = 用户确认该票 completion gate 的检查清单全部 verified 并明确接受该票的那一刻；不是合入 integration branch，也不是 close issue。另记扣除等待审批/审查后的 active 时长。
- **准入**：`ready-for-agent`；Meta 完整（含 Write scope 与可执行 Acceptance）；Blocked by 全部 closed；写域与 #32 及其余 worker 不重叠；验收可在本地执行；没有待用户拍板的设计问题。#85–#89 是串行依赖链，不进本轮。旧票不补 Meta、不参加本轮。
- **候选票**：锁定 #85 + #86（写域不重叠；#86 的代码与验收不依赖 #85 的属性定义）。等用户确认开工时再做解阻编辑：把 #86 的 `Blocked by: #85` 改为 `none`，删去「前置：#85」「按 1→5 顺序」及两票末尾「只登记、不开始实现」的行，给两票加 `ready-for-agent`，Sprint 暂改 `pilot-2026-12`。
- **并发与认领**：试点期间 WIP 从 1 临时提高到 2（最多 2 个 worker、2 张 in-flight 票）；worker 是两个独立 Copilot 会话，各占一个 worktree、只做一张票，由用户手动派活和审批；当前 DSH 会话只做记录、复核与合入，不写实现代码。worker 用 `W1`/`W2` 命名，认领 = assignee + issue 里 `claim: W1 @ <UTC 时间>` 评论。试点结束后由 `/retro` 决定是否保留。先不改长期规则。
- **时间盒与停止**：从用户提供 base、两张票都被 claim 的那天起算 5 个工作日，或两张票都被验收，先到先止；到点无论结果如何都停。任一 worker 改动 #32 的 Write scope、合并冲突无法在 30 分钟内解决、某票预算触顶，立即停。
- **隔离**：以实施时由用户提供的 base commit 建立 `develop_multiagent_pilot`；每票从它建 worktree 与临时分支；完成合入 integration branch，不碰 `develop_issue_32` 的 worktree、分支和未提交改动，不对 `main` 分 PR。
- **外部 Gate A/B**：每票先写方案并送 Gate A（`.review-git/issues/#<issue>/plan/`）；只有 `state.json` 的 `status` 为 `closed` 且 `verdict` 为 `PASS` 后才开始实施。实现完成并处理自主双轴审查发现后送 Gate B（`.review-git/issues/#<issue>/implementation/`），以 Gate A 的 `headAtApproval` 为 base、其 `planHash` 为 planHash；Gate B 通过前不申请 commit，也不算 accepted。
- **门禁与批准**：每票保留开工前 acceptance map、预算批准、`check-ticket.sh`、实现后的自主双轴审查；用户在 commit 前按 CommitProtocol 批准（两份请求可以合并成一份提交批准请求）；全部合入 integration branch 后跑一次 `/code-review`。不降低现有标准。

## Consequences

- 试点只增加并发，不改变完成定义、预算口径和提交批准要求。
- 观察窗口只有 5 个工作日、至多两张票；结果只能作为方向性证据，不能证明长期吞吐或统计显著性。
- 候选锁定为 #85 + #86；在用户确认开工并完成解阻编辑、提供 base 之前，试点不得开工。
- 外部 Gate A/B 是每票的强制门禁（2026-12-19 追加）；等待审查的墙钟时间单列，不提高 WIP 也不延长 2026-12-25 的时间盒。

## Alternatives considered

- 继续 WIP = 1：无法取得任何并行数据。
- 直接放大到 3 个以上 worker：审查和合并负荷未知，不先做。
- 一票一长期分支或 PR：与当前 develop 工作分支和写域约定不兼容。
