# 工作流门禁：issue-delivery 第一切片

**状态**：第一切片已实现。只对显式绑定的 worktree 执行 `Gate B → commit / push` 的机械准入；其他阶段只提供阅读导航。不修改 `review-bridge`；不造通用 workflow DSL／引擎。

设计裁决见 [`docs/adr/0006-evidence-derived-workflow-admission.md`](../../adr/0006-evidence-derived-workflow-admission.md)，术语见根 [`GLOSSARY.md`](../../../GLOSSARY.md)。

## 固定的 issue-delivery 阶段

| 阶段 | 阅读入口 |
|---|---|
| 开工确认 | `docs/agents/workflows/Bliss.AgentSessionStartup.md`、`Bliss.EnvironmentPreflight.md`、`docs/agents/issue-tracker.md#pre-work-acceptance-map`、`docs/templates/environment-preflight.md` |
| 方案与 Gate A | `docs/agents/issue-tracker.md`、`docs/templates/worker-kickoff.md` |
| 实施与本地验证 | `CODING_STANDARDS.md`、`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`、`Bliss.UnityClientWorkflow.md`、`Bliss.TestAndBenchmarkConventions.md` |
| 自审与 Gate B | `docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`、`docs/templates/review-entry-checkpoint.md`、`docs/templates/gate-b-brief.md` |
| 提交批准与 commit/push | `docs/agents/issue-tracker.md#completion-gate`、`docs/agents/workflows/Bliss.CommitProtocol.md`、`docs/templates/review-followup.md` |
| 收口 | `docs/agents/issue-tracker.md#completion-gate`、`scripts/check-acceptance-checkboxes.sh` |

本切片只把“Gate B → commit/push”标为受管转换。当前阶段只在受管切片内派生；其余阶段不声称已机械完成，阶段 2（实施与本地验证）和阶段 4（提交批准与 commit/push）中依赖人工确认的部分仍需人工确认（`issue-delivery.json` 标为 `manual_confirmation`，kickoff 的阶段列表标出）。

工作流定义的 `conditions` 与 `managed_transition.commit_conditions`／`push_conditions` 以机器可读 ID 列出本切片的准入条件；`workflow_gate.py` 实现谓词，并在加载定义时校验条件集合与实现一致。

## 命令

在目标 worktree 根运行（脚本位于 `Tools/Workflow/workflow_gate.py`，定义位于 `Tools/Workflow/issue-delivery.json`）：

```bash
python3 Tools/Workflow/workflow_gate.py bind --issue 170
python3 Tools/Workflow/workflow_gate.py kickoff --issue 170
python3 Tools/Workflow/workflow_gate.py check --phase commit
```

### `bind`

- 在当前 worktree 的 Git 目录写入 `bliss-workflow-instance.json`（不提交、不跨 worktree 共享）；它是可派生的显式本地状态，不是 `LocalArtifacts/` 的临时日志／快照产物。记录工作流 ID／版本／定义摘要、generation、issue、base、base 来源／引用、worktree、branch。
- 默认 `base` 取当前 `HEAD`，`baseSource=head`。显式 `--base` 必须同时给 `--base-ref`（用户确认该 base 的 issue 评论引用），记录 `baseSource=user-approved`。
- 已有绑定必须用 `--replace` 显式替换；`--replace` 在没有既有绑定时拒绝。每次创建／替换产生新的 generation；`bind` 不修改 `core.hooksPath`。
- 绑定损坏（存在但不可读／字段无效）不是未绑定：门禁必须失败关闭，`--replace` 可恢复。

### `kickoff`

只读输出动态流程游标块，不写文件、issue 或 Git 状态。固定分节：`workflow`、`binding`、`worktree/branch/head/clean`、`managed_slice`、`slice_status`、`stages`、`evidence`、`issue_body`、`comments`、`missing`、`next`。

- `slice_status`：`not-managed`（无绑定）／`blocked`（绑定或证据不满足）／`gate-b-passed`。
- 正常渲染退出 0（包括绑定无效、Gate 证据缺失、`gh` 不可用等“不满足”状态）；只有不在 Git 仓库、定义或用法致命错误才非 0。
- `next` 在无绑定时给 `bind` 命令；在 `blocked` 时指向缺失项对应的阶段入口；在 `gate-b-passed` 时给 `check --phase commit`。用户提交批准永远需要另行取得，不是本命令的机械判定项。
- 评论标题匹配：只接受 H2（`## `）标题，取同时满足条件的最新一条：`## 环境预检`、`## 用户批准`（正文含 `模型请求上限`、`行数上限`）、标题含 `验收映射` 或 `acceptance map`。只报告“存在／未找到”和 URL；不校验正文、不作为硬门证据。三条开工记录缺失时 `missing` 会逐项列出，但按批准方案只作提示，不改变 Gate 证据的 `slice_status`（`gate-b-passed` 仍由绑定与 Gate 证据决定）。

### `check --phase commit|push`

未绑定 worktree：输出未绑定说明并退出 0（不受门禁管理）。已绑定：证据不满足时退出非 0 逐项列出未满足项；满足时退出 0。检查不做任何写操作（临时索引和临时对象目录均在临时目录，不改变真实 index、refs、worktree 或对象库）。

准入证据（两边都必须满足）：

- Gate A `.review-git/issues/#<N>/plan/state.json`：`status=closed`、`verdict=PASS`；批准 `planHash` 等于当前 `plan/plan.md` 的 SHA-256；`headAtApproval` 等于绑定 base，或在绑定中记录 `baseSource=user-approved` 与 `baseRef`。
- Gate B `.review-git/issues/#<N>/implementation/state.json`：`closed+PASS`、`blockingCount=0`、`planHash` 等于当前计划、`base` 等于绑定 base。
- Gate B snapshot：`manifest.base_commit` 等于 Gate B state.base／绑定 base；`patch` 的 SHA-256 与 manifest 一致；manifest 的 `tracked_paths`／`untracked_paths` 给出审阅路径。
- 在当前 worktree 运行 `Tools/CodeReview/review_log.py verify`；`review-log.json` 不得含 `kind=substantive && ruling=valid && state=open` 的发现。`fixed`／`accepted`／`deferred` 按现有审查语义不阻断，deferred 数量会在成功输出中提示。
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
- 其他阶段硬门、Gate B 结果游标渲染、review-bridge 改造、通用 workflow DSL／引擎、宿主常驻注入与远端 merge 强制不在本切片。
- 环境预检的可选只读辅助入口见 `Tools/Environment/collect_preflight.py` 与 [环境预检流程](Bliss.EnvironmentPreflight.md)；它只生成草稿，不判定门禁。ENV-2026-12-24-03 的 review-bridge 自动填充与 `base-invalid` 可见通知见 #192。
