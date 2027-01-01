# Design: Agent 编排器混合路径日常通道（S1）

## Meta

- Status: agreed（2026-12-30 用户确认）
- Implementation: S1 delivered locally（pytest 28 passed；#202 试点与 #97/#204 真实验证通过；AC8/AC10 证据见 #201；S1 代码在 DSH 工作区，不在本仓库）
- Tracking issue: [#201](https://github.com/voidweapon/Bliss/issues/201)
- Scope: 单 issue 的 Copilot-SDK session 开工、Gate A/B 评审回流、用户批准后的提交交接
- Decision owner: 用户
- Related: [ADR 0004](../adr/0004-multi-agent-pilot.md)、[issue tracker](../agents/issue-tracker.md)、[CommitProtocol](../agents/workflows/Bliss.CommitProtocol.md)、[Agent 编排器草案](/Users/voidweapon/DeepSeekHarness/Bliss/agent-orchestrator-plan.md)
- Updated: 2026-12-30

本文记录用户在 `/grill-me` 中确认的 S1 日常使用共识。**共识不等于实现或无条件开工**；S1 实施仍需单独的 issue、验收和预算记录。

## 1. 目标与边界

S1 只做**一张 issue 的闭环**，验证 DSH 能作为 Copilot 的日常调度/审批入口：

1. 你在 DSH 明确发起并确认某张 issue 的开工范围、预算、worktree/branch/base。
2. DSH 用官方 Python Copilot SDK 创建 **一个** Copilot CLI session，并把开工 brief 发进去。
3. DSH 的 review-bridge 产生评审结果后，属于「需要 worker 修改」的 `reviewed` 结果自动回流到同一 session。
4. Copilot 修改完毕自己写下一轮 `.review-git` 送审请求。
5. 你明确批准后，DSH 可以把批准后的 commit 流程交给同一个 Copilot session；不自动进入下一票。

**非目标（S1 不做）**：

- 自动从 `ready-for-agent` 队列挑票、自动开工、自动进入下一张票或多 worker 排队。
- DSH 自动执行 commit / push / merge / 关闭 issue，且不把工具批准等同于 Gate、commit 或关闭批准。
- 自动写回 GitHub issue 评论或标签；原始真相仍在 GitHub、`.review-git`、session events、git。
- 无审批的 `allow-all` 权限；无用户决定时继续往下跑。
- 混入 V0 只读看板、#150/#64 共享图、远程 Remote Access/AHP 或已有手动 worker 会话。

## 2. 已确认的日常流程

### 2.1 开工与任务记录

- 每次开工必须由用户明确说「开工 #N」；DSH 展示 issue、验收、Write scope、worktree/branch/base、预算后，用户确认才创建/发送。
- **一 issue 一 worktree、一 session**。同一 issue 的 Gate A/B 评审反馈和返工都回到这个 session；下一张 issue 新建 session。
- worktree 由 DSH `git worktree add` 先建好，base 记录为**用户确认的 target/integration branch 当时的 commit SHA**（`task start base`）。不自动 rebase；Gate A 的 `headAtApproval` 不等于 worker base；需要换 base 时停下重问。
- DSH 为任务生成**唯一 task brief**，开工提示只引用 brief 路径与任务号，不再手抄另一份。brief 至少包含：
  - issue 编号与链接；
  - 目标与验收；
  - Write scope 与「不做事项」；
  - worktree / branch / base；
  - 预算上限与计费口径；
  - 当前 Gate 状态；
  - 应读的 issue / plan / review 路径；
  - 输出和送审入口；
  - 禁止操作边界。
  - 敏感凭据与完整环境值不进 brief。
- DSH 用官方 Copilot SDK 创建 session 时，把 `working_directory` 指向该 worktree；不使用 SDK/CLI 的自动 worktree 模式（SDK 2.0.16 无此选项），不让 CLI 自动提交。

### 2.2 Gate A/B 评审回流

- 只自动发给 Copilot **`status=reviewed`（有 blocking，需要修改）** 的 Gate A/B 评审结果；同一个 `(issue, gate, reviewId/round)` 只发送一次。
- `reviewing` 不发送；`closed/PASS` 在 DSH 通知用户并等待决定；`stale`、`error`、`limit-reached`、`review-too-long`、`stop-recommended` 全部交用户处理。
- worker 修改后自己写 `.review-git/.../request.json`；DSH 不替 worker 写 request，也不代算 `planHash`。
- 用户确认 Gate A PASS 之后的开工范围/预算后，DSH 自动给同一 session 发「开始实现」；Gate B PASS 后只通知并停下，等用户决定。
- 若 worker 没有产生下一轮 `request.json`，或反过来提问，记 `worker_waiting` / `needs_user` 并等用户；不自动追问、不自动重试、不猜下一步。

### 2.3 Gate B PASS 后的提交交接与聚合授权

- Gate B `closed/PASS` 后**不自动提交**；DSH 通知用户，并展示 Copilot 按 CommitProtocol 给出的提交批准请求（Summary / 改动 / 验证 / 未覆盖 / 下一次）。
- 用户明确批准后，DSH 在 ledger 记录一笔授权集合并把批准提示发给同一 Copilot session。对 Copilot 在「本次授权」中列出的动作，DSH 提供**聚合选项**：
  - 批准全部已列动作；
  - 自选子集（逐项明确列出）；
  - 拒绝。
- 选中某一 bundle 后，DSH 不再把其中每项拆开重复问；未选中的动作不授权；不把较窄的「仅 commit」自动标成推荐。每项只生效一次，且绑定本次 Summary、改动范围、验证结果与 branch/base；范围、提交信息或 base 变化就失效重问。
- DSH 的权限回调只有在实际请求与已记录授权完全匹配时，才对已批准动作放行一次；不匹配就重问。**push、评论、关闭**只有被明确选入授权集合才包含；S1 默认不包含自动 merge，也不自动进入下一票。

## 3. 权限与用户审批

- SDK session 使用 **`PermissionMode.MANUAL` + `on_request`**（`permissions.mode` 可在创建/恢复 session 时设置）。不把 `ALLOW_ALL` 用作日常通道。
- 审批分档：
  - 确定安全的只读操作（如读 worktree、评审文件、白名单只读检查）可按任务策略自动放行；
  - 写文件、shell、网络、未知工具操作等 → DSH `ask_user_question`；
  - 越出 worktree、改 DSH 拥有的 `.review-git/state.json` 等证据文件、以及未列入正式批准的 commit/push/merge/close → 不自动放行。
- **工具审批不是 Gate / commit 批准**；两者分开记账，DSH 的批准只解锁对应请求的下一步。
- 审批默认无限等待（`waiting_user`）；runtime 自身超时只能按拒绝处理，绝不超时自动批准。没有系统推送/桌面通知；首版在 DSH 查看 pending 清单并回答。

## 4. 并发、幂等与预算

- **单 writer**：发送前检查 `~/.copilot/session-state/<id>/inuse.*.lock`；有锁就标 `waiting_rider`，不发送；锁消失后再自动恢复发送。自动 turn 进行中不得从 Rider 操作同一 session；Rider 只允许在空闲时查看。
- **外发幂等**：待发送记录带稳定 `client_turn_id` 落盘。若发送后崩溃/无法确认：先查 session events 中是否已有该 `client_turn_id`；有则记已发送，仍不确定则 `delivery_unknown` 等用户决定，**不自动重发**。
- **预算双保险**：Copilot 自己到预算上限会停并请求审批；DSH 仍依据 SDK 的 `model.call_start` / usage 事件独立计数并写 ledger。任一方触顶标 `budget_blocked`，数字不一致或不可确认标 `budget_unknown`，停止下一条发送并交用户决定；**绝不自动追加或放宽预算**。credits soft cap 不等于 issue 的 model-request 预算。
- 原始权威仍是 GitHub issue、`.review-git` state/review、session events、git；**本地 orchestrator ledger 只是索引和去重账本**，放在 DSH 本地状态目录，不写入产品 repo 或 GitHub。至少保存：`issue ↔ session_id ↔ worktree/branch/base`、已送达的 `reviewId`、待发送/待审批状态、预算计数与证据引用。

## 5. 运行形态

- 一个独立的本地 Python orchestrator 进程（调用官方 Copilot SDK）常驻管理 ledger、`.review-git` 变化、锁等待、session 和待审批队列；DSH 会话是用户的启动/停止/查看/审批入口。
- 首版手动启动/停止，不做登录自启；进程退出后从 ledger 恢复，但不自动重放不确定的发送。
- 不依赖「某个 DSH 回复还没结束」的临时 watcher；否则不算日常可用。

## 6. 试点与验证

- 先用**一次性临时 issue + 临时 worktree** 跑通全流程和失败分支，再由用户指定一张真实票作为第一条正式通道。
- 不碰现有手动 worker 会话、正在使用的 Rider Chat 或已有手动会话。
- 验收至少覆盖：
  - DSH 建 session → 发送 task brief/开工提示 → 得到 Copilot 回复；
  - `reviewed` 结果自动送达同一 session，worker 写下一轮 request，DSH 读回新结果；
  - `closed/PASS` 只通知用户，Gate A 后用户确认才发实现指令，Gate B 后用户批准才交提交；
  - 聚合审批可选全部/子集/拒绝，一次生效，范围变化重问；
  - Rider 持锁 → `waiting_rider`；退出 Rider 后自动恢复；不并发写；
  - 重启/发送不确定不重复发送；无人回答保持等待；预算触顶/未知会停；
  - 运行前后原本地证据与 repo 状态不被这个通道越权修改。

## 7. 实施阶段与预算

- S1 实现为一个 slice：本地 orchestrator 进程、ledger、`.review-git` review 结果 watcher、锁等待、SDK session 发送/读取、权限/聚合审批桥、临时 issue 自测与使用说明。
- 预估 **40–80 次 model requests，硬上限 100**；未获额外批准不 commit/push/merge。
- Tracking issue [#201](https://github.com/voidweapon/Bliss/issues/201) 已于 2026-12-30 创建，内含验收映射、预算与事件时序矩阵。
- S1 已在 DSH 工作区本地实现，测试与真实验证结果见 #201/#97/#204；本文件不代替代码验收证据。S1 代码不在本仓库；本设计文档随 #201 分支提交，未合并。

## 8. 实现时需要查清的细节（不是未决设计）

- 本地 orchestrator 的具体目录/命令名、ledger 文件格式和原子写入方式；
- DSH 侧展示 pending 队列并通过 `ask_user_question` 回答的具体接线；
- SDK 事件里预算计数的准确字段与子代理计入规则；
- 读取 `.review-git` state 并识别 reviewId/round 的 watcher 细节；
- 单测/fixture 结构、真实临时 issue 的创建与清理方式。

这些属于实现细节；2026-12-30 的实现已在 DSH 工作区 `copilot-orchestrator/` 确定它们，具体见该目录 README 与 #201 的交付记录。若实现中发现会改变已确认的用户行为、权限或范围，仍须先回来问用户。

## 9. 实现状态（2026-12-30）

- **实现位置**：DSH 工作区 `/Users/voidweapon/DeepSeekHarness/Bliss/copilot-orchestrator/`，与现有 `review-bridge/` 并列；代码和本地 ledger 不写入 Bliss 仓库，现有 `review-bridge`、手动 worker 会话和手动 Rider Chat 未修改。DSH 日常入口为 [copilot-orchestrator skill](/Users/voidweapon/.agents/skills/copilot-orchestrator/SKILL.md)。
- **能力**：独立 Python daemon + ledger、SDK session（`working_directory` = issue worktree、`MANUAL` + `on_request`）、brief、Gate A/B `reviewed` 自动回流、Rider `inuse` 锁等待、`client_turn_id` 外发幂等、工具审批/`ask_user` 问题桥、Gate A PASS 人工继续、Gate B PASS 后聚合提交授权、预算独立计数与停止条件、交付不确定处理。
- **验证**：DSH 本地 pytest suite **28 passed**（FakeSDK、临时 git 仓库、fixture、受控事件顺序）；真实运行包括一次性 SDK 试点 #202、真实票 #97 与受控临时验证票 #204。试点 #202 验证了 transport/权限/锁/Gate A PASS（其审批由测试操作者通过 CLI 模拟）；#97 验证了 Gate A/B 真实 PASS 与 Gate B 后的提交交接；#204 验证了两轮真实 `reviewed`+blocking 自动回流、Gate A/B PASS、Gate B 后 `commit+push+comment` 的自动匹配与授权 `completed`（push 首次网络失败的重试由操作者按同一动作包放行）。真实运行中发现并修复了 quoted newline 解析与新文件 untracked→staged 授权摘要两个 S1 缺口。详细证据见 #201、#97、#204。
- **边界**：只读文件自动放行；写文件、shell（包括只读 shell 检查）、网络、MCP、未知操作仍需用户 pending。`merge` 不在 S1 自动授权集合内。Rider `inuse` 锁是单 writer 避让信号，不是官方强制互斥锁。
- **当前状态**：S1 交付与真实验证完成，AC1–AC11 已勾选（2026-12-30）；本设计文档随 #201 分支提交，未合并；S1 代码仍在 DSH 工作区、未纳入 Bliss 仓库；未自动开始下一张真实票。
