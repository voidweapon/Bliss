# 工作流门禁：issue-delivery

**状态**：第一切片已实现，对显式绑定的 worktree 执行 `Gate B → commit / push` 的机械准入；第二切片（#195）实现 Gate B 结果的统一流程游标；第三切片（#199）将阶段模型版本化并定义共享 worktree 的 review-log 归属。`kickoff`/`check` 的受管状态语义保持不变；其他阶段仍只提供阅读导航。不造通用 workflow DSL／引擎。

设计裁决见 [`docs/adr/0006-evidence-derived-workflow-admission.md`](../../adr/0006-evidence-derived-workflow-admission.md)，术语见根 [`GLOSSARY.md`](../../../GLOSSARY.md)。

## 阶段定义与版本

定义源为 `Tools/Workflow/definitions/issue-delivery/vN.json`，按数字最大者加载最新版（当前 v2）；有绑定时只加载绑定的 `workflowVersion`（旧绑定为 v1），缺失版本、文件名与内部版本不符或摘要不符均失败关闭，不回退。v2 阶段表：

| 阶段 | 阅读入口 |
|---|---|
| 开工确认 | `docs/agents/workflows/Bliss.AgentSessionStartup.md`、`Bliss.EnvironmentPreflight.md`、`docs/agents/issue-tracker.md#pre-work-acceptance-map`、`docs/templates/environment-preflight.md` |
| 方案与 Gate A | `docs/agents/issue-tracker.md`、`docs/templates/worker-kickoff.md` |
| 实施、验证与自主双轴审查 | `CODING_STANDARDS.md`、`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`、`Bliss.UnityClientWorkflow.md`、`Bliss.TestAndBenchmarkConventions.md`、`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`、`docs/templates/review-entry-checkpoint.md` |
| Gate B 评审 | `docs/templates/gate-b-brief.md` |
| 提交批准与 commit/push | `docs/agents/issue-tracker.md#completion-gate`、`docs/agents/workflows/Bliss.CommitProtocol.md`、`docs/templates/review-followup.md` |
| 收口 | `docs/agents/issue-tracker.md#completion-gate`、`scripts/check-acceptance-checkboxes.sh` |

自主双轴审查属于 `implement-verify` 内部；`gate-b-review` 是实施完成后的独立评审。v2 的 `managed_transition.from` 为 `gate-b-review`，`to` 仍为 `commit-push`；`back_edges` 定义 planHash、停止门禁和 Gate B rejected 的回边，数组顺序是各视图的适用优先级（当前 v2 将 plan-hash 放在首位），缺少本实现需要的条件视图时加载失败。v1 保留旧 `self-review-gate-b` 阶段与旧输出；旧绑定不自动迁移。当前受管转换仍只有“Gate B → commit/push”。`kickoff` 的受管切片状态只在该切片内派生；`result` 是 Gate B 结果触发的只读阶段视图，不是新的硬门，也不替代 `check`。`implement-verify` 和 `commit-push` 中依赖人工确认的部分仍需人工确认（`manual_confirmation`，kickoff 的阶段列表标出）。

工作流定义的 `conditions` 与 `managed_transition.commit_conditions`／`push_conditions` 以机器可读 ID 列出本切片的准入条件；`workflow_gate.py` 实现谓词，并在加载定义时校验条件集合与实现一致。

## 命令

在目标 worktree 根运行（脚本位于 `Tools/Workflow/workflow_gate.py`，定义位于 `Tools/Workflow/definitions/issue-delivery/`）：

```bash
python3 Tools/Workflow/workflow_gate.py bind --issue 170
python3 Tools/Workflow/workflow_gate.py kickoff --issue 170
python3 Tools/Workflow/workflow_gate.py result --issue 170 --gate B
python3 Tools/Workflow/workflow_gate.py check --phase commit
```

### `bind`

- 在当前 worktree 的 Git 目录写入 `bliss-workflow-instance.json`（不提交、不跨 worktree 共享）；它是可派生的显式本地状态，不是 `LocalArtifacts/` 的临时日志／快照产物。记录工作流 ID／版本／定义摘要、generation、issue、base、base 来源／引用、worktree、branch、`boundAt`。
- 默认 `base` 取当前 `HEAD`，`baseSource=head`。显式 `--base` 必须同时给 `--base-ref`（用户确认该 base 的 issue 评论引用），记录 `baseSource=user-approved`。
- 已有绑定必须用 `--replace` 显式替换；`--replace` 在没有既有绑定时拒绝。每次创建／替换产生新的 generation；`bind` 不修改 `core.hooksPath`。
- 绑定损坏（存在但不可读／字段无效）不是未绑定：门禁必须失败关闭，`--replace` 可恢复。
- `bind` 使用最新定义，新绑定写入当前 v2。v2 ticket epoch 为 `(issue, boundAt)`；同票 `bind --replace`（包括分支／worktree／base 修复）保留 `boundAt`、活动日志、停止门禁和确认历史。新票（无绑定或替换到不同 issue）要求活动 review log 不存在，否则拒绝；`bind` 从不自动归档、删除、重置或初始化日志。

### `kickoff`

只读输出动态流程游标块，不写文件、issue 或 Git 状态。固定分节：`workflow`、`binding`、`worktree/branch/head/clean`、`managed_slice`、`slice_status`、`stages`、`evidence`、`issue_body`、`comments`、`missing`、`next`；v2 另总有 `current_stage`、`stop_gate`（v1 无此字段）。

- v2：未绑定／无效绑定均为 `unknown`/`unknown`；有效绑定下按 `back_edges` 顺序取首个适用回边（v2 中 Gate A 计划 `planHash` 不匹配在首位，`current_stage=plan-gate`）；计划当前且有未确认停止门禁为 `implement-verify`/`active`，有继续确认且无活动触发为 `implement-verify`/`clear`；其他情况下阶段为 `unknown`。停止门禁 active 时 `next` 要求先完成设计检查并取得用户明确决定，不推进 commit/push。`stop_gate` 仅由当前 ticket epoch 拥有且可读的日志决定：有未确认触发为 `active`，否则 `clear`；绑定无效、日志缺失／不可读／不归属时为 `unknown`。Gate B 结果阶段由 `result --gate B` 显示。
- `slice_status`：`not-managed`（无绑定）／`blocked`（绑定或证据不满足）／`gate-b-passed`。
- 正常渲染退出 0（包括绑定无效、Gate 证据缺失、`gh` 不可用等“不满足”状态）；只有不在 Git 仓库、定义或用法致命错误才非 0。
- `next` 在无绑定时给 `bind` 命令；在 `blocked` 时指向缺失项对应的阶段入口；在 `gate-b-passed` 时给 `check --phase commit`。用户提交批准永远需要另行取得，不是本命令的机械判定项。
- 评论标题匹配：只接受 H2（`## `）标题，取同时满足条件的最新一条：`## 环境预检`、`## 用户批准`（正文含 `模型请求上限`、`行数上限`）、标题含 `验收映射` 或 `acceptance map`。只报告“存在／未找到”和 URL；不校验正文、不作为硬门证据。三条开工记录缺失时 `missing` 会逐项列出，但按批准方案只作提示，不改变 Gate 证据的 `slice_status`（`gate-b-passed` 仍由绑定与 Gate 证据决定）。

### `result --gate B`

只读渲染 **Gate B 结果后的流程游标**，供 review-bridge 调用或人工核对；它不调用 `gh`、不写 issue／评论／仓库，不新增“当前阶段”持久化字段。正常渲染（含 blocked/not-managed 结果）退出 0；不支持的 Gate/结果状态、用法错误或内部错误退出非零。固定字段为 `workflow`、`gate_b_result`、`binding`、`current_stage`、`next_stage`、`slice_status`、`reading_entries`、`missing`、`next`、`notice`。

本轮只支持两类结果：Gate B `closed` + PASS，以及 Gate B `reviewed` 且有 blocking（`verdict` 非 `INCOMPLETE`）。`reviewed` + `INCOMPLETE`（即使有 blocking）和终止态 + `lastRejection` 仍是 review-bridge 的协议提示，不调用本命令。

- **v2（按定义派生）**：绑定有效且计划当前时，干净 PASS 取 `current_stage=managed_transition.from`、`next_stage=managed_transition.to`，阅读入口取下一阶段；`reviewed/blocking` 的 `current_stage` 取 `gate-b-rejected` 回边目标、`next_stage=none`，阅读入口取当前阶段；PASS 但证据不完整取 `managed_transition.from`、`next_stage=none`。`planHash` 不匹配（有效绑定且有已批准 Gate A 计划）在当前 v2 顺序下优先于 PASS/rejected：当前和下一阶段取 `plan-hash-not-current` 回边目标，阅读入口取该阶段，并要求重新走 Gate A。未绑定／无效绑定为 `unknown`、`next_stage=none`。rejected 缺回边失败关闭；回边顺序、目标或 `managed_transition.to` 改变时游标随定义变化。有效绑定但 Gate A 缺失／非 PASS 时不推进，PASS 仍显示 `managed_transition.from`、`next_stage=none`。
- **v1**：保持旧行为：干净 PASS 为 `current_stage=self-review-gate-b`、`next_stage=commit-push`；不完整 PASS 或 `reviewed/blocking` 为 `self-review-gate-b`、`next_stage=none`。`next` 对干净 PASS 给出人工提交批准后的 `check --phase commit` 与推送前 `check --phase push`，并明确 Gate B PASS 不等于提交批准。
- `missing` 列出证据/绑定缺失、无效或不可验证项；`notice` 说明结果时视图、执行前重新核验和人工批准边界。结果可能随 Gate、计划、绑定或评审证据变化而过期；提交/推送前以 `check` 或重新运行 `kickoff` 的当前证据为准。
- review-bridge 保留 verdict／score／reviewId 等评审事实并调用本命令；渲染命令缺失、失败或超时时的降级与 reload 说明见 review-bridge 自身的 USAGE。该方法不改变 Gate A 或其它 Gate 的提示。

### `check --phase commit|push`

未绑定 worktree：输出未绑定说明并退出 0（不受门禁管理）。已绑定：证据不满足时退出非 0 逐项列出未满足项；满足时退出 0。检查不做任何写操作（临时索引和临时对象目录均在临时目录，不改变真实 index、refs、worktree 或对象库）。

准入证据（两边都必须满足）：

- Gate A `.review-git/issues/#<N>/plan/state.json`：`status=closed`、`verdict=PASS`；批准 `planHash` 等于当前 `plan/plan.md` 的 SHA-256；`headAtApproval` 等于绑定 base，或在绑定中记录 `baseSource=user-approved` 与 `baseRef`。
- Gate B `.review-git/issues/#<N>/implementation/state.json`：`closed+PASS`、`blockingCount=0`、`planHash` 等于当前计划、`base` 等于绑定 base。
- Gate B snapshot：`manifest.base_commit` 等于 Gate B state.base／绑定 base；`patch` 的 SHA-256 与 manifest 一致；manifest 的 `tracked_paths`／`untracked_paths` 给出审阅路径。
- v2 先按 `(issue, boundAt)` 校验活动 review log 归属（`created_at >= boundAt`）；缺失／不可读／不归属时失败关闭，不自动创建、归档或重置日志。归属有效后运行 `Tools/CodeReview/review_log.py verify`；`review-log.json` 不得含 `kind=substantive && ruling=valid && state=open` 的发现。`fixed`／`accepted`／`deferred` 按现有审查语义不阻断，deferred 数量会在成功输出中提示。v1 绑定不套用归属规则。
- 绑定、当前 worktree、分支、issue 与当前工作流定义摘要一致；绑定损坏、定义变化、分支改名或 worktree 移动后的旧绑定均拒绝，必须显式 `bind --replace`。

已评审内容身份与两层校验：

- 身份从 Gate B 快照的 base、审阅路径、内容和文件模式派生：在临时 Git 对象目录中以 base 树应用 Gate B patch，得到完整审阅树的 Git tree 哈希。不使用 `targetHash`、暂存状态或交付后失效的 `review_snapshot.verify`。
- **pre-commit**：校验上述证据，并校验当前暂存区将形成的完整树相对绑定 base 的变更路径集合 ⊆ Gate B 审阅路径集合。允许把一次已审阅改动拆成多个中间提交（`commit` 只检查范围与证据，不要求每个中间提交都等于最终审阅树）；未审阅或额外路径拒绝。
- **pre-push**：校验每个待推送 ref（只接受绑定分支）指向的提交包含绑定 base，且该提交的最终树哈希等于审阅树。单 commit、多 commit、失败后恢复只要最终内容等价即可；额外／缺失／改变路径、内容或模式拒绝。该语义由用户 2026-12-28 选择 A 并在 ADR 0006 中澄清。
- pre-commit 与 pre-push 都在返回 0 前最后一次复读绑定、分支和 worktree；检查期间出现绑定、替换 generation、分支改名或 worktree 移动会使本次检查拒绝。最终复读到 Git 实际写入之间的极短窗口不视为安全边界；手动删除绑定等于退管。

## 本地 hook

- `.githooks/pre-commit` 先运行既有 ProjectChecks（`SKIP_MECHANICAL=1` 时跳过它们），再调用 `check --phase commit`；因此该变量不跳过新门禁。`.githooks/pre-push` 在有待推送 ref 时调用 `check --phase push`，无 ref 的无操作 push 直接放行。
- 需要本地显式启用：`git config core.hooksPath .githooks`。`bind` 不自动修改该配置；环境预检记录启用状态。
- 启用后既有 ProjectChecks 也会运行；未绑定 worktree 的 gate 退出 0，既有检查仍按原行为运行。`--no-verify`／`git push --no-verify` 仍是显式绕过，不在本机制的防护模型内；远端 merge 与未绑定 worktree 也不在范围内。

## 已知缺口与边界

- `review_log` 与 Gate B 快照的同源／新鲜度交叉校验不在本切片（Q16-A；ENV-2026-12-26-05 后续）。`review_log.verify` 只校验日志与归档工件自身一致。
- 未绑定 worktree 不受管理；会忘记绑定的 agent 仍可能绕过（ADR 0002／0006 接受的残余风险）。未绑定检查要求结束时仍为未绑定；检查期间短暂出现又消失的绑定不可检测。
- 定义内容变更必须提升 `version`；`bind --replace` 在旧绑定可读且定义摘要变化时拒绝未提升 version 的迁移。损坏绑定仍可用 `--replace` 恢复。
- v2 的归属与生命周期见 [WorktreeCodeReviewWorkflow](Bliss.WorktreeCodeReviewWorkflow.md)：同票保留、换票前人工归档、新票后重新 init；停止门禁 active 时没有受支持的归档／重建绕过路径，手动删除文件是已知绕过。
- v1→v2 同票升级若因旧版 `bind --replace` 已刷新 `boundAt`，旧日志会成为 unowned 并失败关闭；需用户确认后按生命周期归档重建，不自动迁移或重置。
- 其他阶段的机械硬门、Gate A 等其余 Gate 的结果文案迁移、通用 workflow DSL／引擎、宿主常驻注入与远端 merge 强制不在本轮；review-bridge 只按 #195 调用 Gate B 结果的仓库渲染器，不承担门禁规则。
- 环境预检的可选只读辅助入口见 `Tools/Environment/collect_preflight.py` 与 [环境预检流程](Bliss.EnvironmentPreflight.md)；它只生成草稿，不判定门禁。ENV-2026-12-24-03 的 review-bridge 自动填充与 `base-invalid` 可见通知见 #192。
