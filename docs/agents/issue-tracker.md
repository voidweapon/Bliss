# Issue tracker: GitHub

GitHub Issues 承载 issue、任务讨论、状态与验收记录。有长期文档的项目，其需求正文以仓库中的 `PRD.md` 和 `requirements/REQ-*.md` 为权威，Epic issue 正文只保留摘要、范围、状态与文档链接；普通单票 issue 正文仍可直接作为需求权威。Use the `gh` CLI for issue operations; infer the repository from `git remote -v`.

## 普通 issue 与大任务 ticket

本文的通用 issue 流程适用于所有 issue：acceptance map、验证计划、预算/检查点、completion gate 和提交批准等要求都在本文。需要时可按需使用外部 Gate A/B；Gate A/B 不是大任务专属。

给独立 worker 发新任务的开工提示必须整份套用 [worker-kickoff 模板](../templates/worker-kickoff.md)，只替换占位符，不得改写、删减或重排固定段落；worker 名称必填，worktree 目录可选且不阻塞流程。模板已覆盖分支/起点、本轮 issue 顺序、每次单独 Gate 的流程和检查点要求，不再另写一份任务摘要。

只有通过 [large-task-workflow.md](large-task-workflow.md)「何时算大任务」判定、从大任务拆出的条目才是 ticket。只有 ticket 需要 `docs/templates/ticket.md` 的 Meta（Sprint、Part of、Blocked by、Design、Slice、Write scope）、`check-ticket.sh` 门禁和 Sprint 节奏。普通 bug、chore、文档改进、审查 follow-up、评估类 issue 等普通 issue 不要求 ticket Meta、不跑 `check-ticket.sh`、不排 Sprint；`check-ticket.sh --all` 按 `docs/workflow/meta-audit.yml` 的 `follow-up` / `evaluation` 标签豁免。

## 评估类 issue

**用途**：回答一个问题或形成决策意见，不以代码改动为交付。评估类 issue 是普通 issue，打 `evaluation` 标签（可同时是 `follow-up`）；不要求 ticket Meta，不跑 `check-ticket.sh`，不排 Sprint。

**开票 / 开工前**：正文用 [评估 issue 模板](../templates/evaluation.md)，写清待决策的问题、为什么现在要问、范围与不在范围、证据要求、预算 / 时间盒、谁来接受结论。若问题同时包含已确定的实现工作，把实现另拆 issue，不把评估票当实现任务。像所有会消耗预算的工作一样，先按通用 issue 流程向用户确认。

**执行**：只读调查、分析或经批准的小实验；不改仓库代码。事实给可核对来源（源码路径 / 行、文档、命令和结果），区分已验证与推断。没有实现 diff，不送 Gate B；需要时可按通用流程送 Gate A，但不是默认要求。

**结论**：以 issue 评论发布（不要覆盖 issue 正文），按模板的「结论」段逐项列 `采纳 / 不采纳 / 延期 / 待补证` 之一，附理由、证据和后续链接。每一项都要有去向：

- 采纳并现在做 → 新开或链接一个实现 issue（写清范围、验收、预算），评估票只引用它；
- 采纳但稍后 → 链到现有 issue，不重复建票；
- 不采纳 → 记录理由，不改代码；
- 待补证 → 保持 open，写清缺什么、由谁补。

**关闭**：用户确认结论后，用最终评论汇总各项去向并 close。评估票没有代码改动，不做 implementation completion gate、Gate B 或提交批准。不要把「评估通过」说成「实现完成」；关闭仍然需要用户明确批准。

## Conventions

- Create an issue with `gh issue create --title "..." --body "..."`. Use a heredoc for multi-line bodies.
- Read an issue with `gh issue view <number> --json number,title,body,labels,comments`.
- List issues with `gh issue list --state open --json number,title,body,labels,comments`.
- Comment with `gh issue comment <number> --body "..."`.
- Add or remove labels with `gh issue edit <number> --add-label "..."` or `--remove-label "..."`.
- Close an issue with `gh issue close <number>`; add an explanation with `gh issue comment` first.
- Represent parent-child work using GitHub sub-issues where available. Otherwise, add `Part of #<parent>` to the child issue body.
- Represent blocking with GitHub issue dependencies where available. Otherwise, add `Blocked by: #<number>` to the blocked issue body. A ticket is unblocked when all blockers are closed.
- Issue title/body template, commit message format and the approval format are defined in [Bliss.CommitProtocol.md](workflows/Bliss.CommitProtocol.md); this file keeps the operational rules.

## Wayfinding operations

`/wayfinder` 的 map 与决策票是规划工件，不是实现 ticket（见 [large-task-workflow.md](large-task-workflow.md) 的入口分流）。

- **Map**：带 `wayfinder:map` 标签的 issue，正文使用 `## Destination`、`## Notes`、`## Decisions so far`、`## Not yet specified`、`## Out of scope` 五节。
- **决策票**：map 的子 issue（GitHub sub-issues；不可用时正文写 `Part of #<map>`），标签恰为 `wayfinder:research`、`wayfinder:prototype`、`wayfinder:grilling`、`wayfinder:task` 之一，不带 triage 标签。
- **认领**：assignee 即认领，用 `gh issue edit <n> --add-assignee @me`；只有 open 且无 assignee 的子票可领。
- **阻塞**：用 GitHub issue dependencies 表达，全部 blocker closed 才算 unblocked；原生依赖不可用时在正文写 `Blocked by: #<n>`。
- **Frontier 查询**：该 map 的 open、unblocked、unassigned 子 issue。用 GitHub API 的 sub-issues 与 issue dependencies 端点交叉过滤（`gh api`）；`gh issue list --state open --label wayfinder:<type>` 只按类型粗筛，不能代替 frontier 判定。
- **解决一张票**：在该票 comment 写答案并 close，再在 map 的 `## Decisions so far` 下加一行 `[<票标题>](<链接>): <一句话>`；把已可写清的雾从 `## Not yet specified` 变成新子票并接线。

## Associating implementation commits

When implementing a numbered issue, include its reference (for example, `#123`) in the commit message so GitHub links the pushed commit to the issue. Keep the issue open unless closure is explicitly requested: do not use closing keywords such as `Fixes`, `Closes`, or `Resolves` in commit messages or pull request descriptions.

## Pre-work acceptance map

Before changing code for an issue, re-read its current acceptance criteria, required dependencies, and agreed scope changes. Split compound criteria into independently verifiable outcomes, then prepare an acceptance map and show it to the user before the first code change. Include the task budget and checkpoints below in that same map; do not create a separate tracking document. Start implementation only after the user confirms the delivery slice and its budget ceiling. This gate does not replace any required design or scope approval.

**环境预检（不是新增验收范围）**：在 acceptance map / worker 交接前，按 [环境预检流程](workflows/Bliss.EnvironmentPreflight.md) 和 [预检模板](../templates/environment-preflight.md) 核对这台机器与这个 worktree 的实际命令形状；结果写在 issue 评论里，并链接到 acceptance map。不要把机器特有路径写进版本库。环境不可用时应停止并报告“未验证”。详见流程文档。

For every outcome, record:

- **Planned coverage:** included in this delivery slice, not included, or blocked. State the slice boundary and the remaining work for every outcome not included or blocked.
- **Verification plan:** name the executable command or test, the behavior/assertion it must verify, and the required environment and platform. Separate build, unit/in-process test, real-process/network, Unity Editor, Player, and runtime evidence where applicable.
- **Expected evidence:** identify the result that will demonstrate success and any known environment limitation. Leave actual results for the delivery checklist.

Keep the issue's acceptance criteria as the source of truth. If a criterion is ambiguous, a dependency changes the slice, or a proposed slice would change the agreed scope, resolve that with the user before coding; record agreed scope changes in the issue before relying on them. An unavailable verification environment must be identified up front, with the affected criterion and evidence gap explicit. It may proceed only as an explicitly partial slice; later report that criterion as unverified or blocked, not complete.

**并发／生命周期切片先写「事件时序矩阵」**：本轮若涉及并发、生命周期或所有权、消息／请求准入、取消或退休、回调或异步结果的延迟到达，或同一标识对象的移除与重建，必须在写实现前把一页事件时序矩阵放进 acceptance map；这也就是复盘中的「登记身份 × 时序」矩阵。用 [事件时序矩阵模板](../templates/event-timing-matrix.md) 展开，不另建跟踪文档，不新增验收范围。

先写清身份不变量：每条请求、回调或异步结果绑定的是哪一次登记或实例（registration token、generation 或等价身份）；哪个动作至多生效一次；移除或替换后哪些对象不得再被触碰。然后至少写清四部分：

- **状态 × 事件**：当前身份状态或对象阶段对每个事件／动作的必须结果（接受、拒绝及错误码、状态转换、排队或无操作）。同一标识的创建中、就绪、退休中、已移除、同标识已重建等阶段按其契约覆盖；同一对象上的前序动作未结算也算一个时序状态。
- **竞态、迟到与重复到达**：可能交错的事件或结果对、线性化点或仲裁规则、谁至多生效一次、旧结果是否会触碰替代对象。
- **时间与取消**：停止／取消／超时从何时生效、排空上限及超时后的终态或退出码、迟到回调／重试／租约的处理。
- **未覆盖与假设**：没有验证的组合及原因、规格中的约定、仍需确认的规则。

只列该契约下可能发生的组合，不穷举无关状态。每个适用的格子或事件对都必须写预期结果和验证定位（或“不适用”理由）；验证应能控制到达顺序或调用时机，只在固定延时后观察一次不足以证明交错时序。结果随实现填回原 acceptance map，供 [Spec 审查](workflows/Bliss.WorktreeCodeReviewWorkflow.md#并发与生命周期切片的-spec-审查) 核对，不另建状态源。

A reviewer checklist derived from this gate (for issue/DoR or implementation-plan review) is in [Bliss.IssueDoRReview.md](workflows/Bliss.IssueDoRReview.md); it adds no acceptance criteria.

## 文档与流程变更的影响面

改动需求、设计／实现文档、模板、提示词／生成器或流程规则时，方案／变更清单或开工前 acceptance map 必须记录实际检查：

- 默认对本次变更涉及的节点或文件运行 `python3 Tools/DocumentGraph/document_graph.py impact --node <ID> --json` 或 `python3 Tools/DocumentGraph/document_graph.py impact --path <repo-relative-path> --json`；`impact` 内部仍校验整图。列出搜索的节点／路径、受影响节点与 `why` 路径；路径未登记时保留 `unregistered_path` warning，并说明它不在显式图中。
- 只有改动 `graph` 声明或 sidecar、修改 DocumentGraph 核心，或需要整图门禁时，才运行全量 `python3 Tools/DocumentGraph/document_graph.py validate --root . --json`，引用退出码和摘要；有错误时按诊断修正。不要把它作为每次文档改动的默认步骤。全量 JSON 先写入 `LocalArtifacts/`，agent 只读取 `summary`、`errors`、`warnings`，不把全部节点倾倒进上下文。
- 写清实际搜索了什么与结论，不能只写“检查过了”。DocumentGraph 只校验显式声明的引用，不替代正文语义评审；没有 `graph` 声明的普通文档仍按原流程人工评审。

## Task budget and checkpoints

Before issue implementation, add a bounded delivery slice, a budget range with its uncertainty and main cost drivers, and a recommended maximum budget to the acceptance map. Ask the user to approve the slice and budget ceiling. The estimate is a planning range, not measured usage; keep the acceptance map as the single task record.

Agree on these checkpoints before starting:

**Budget unit:** model requests — each model call counts as one. Session usage records are the authoritative counter. `spend-guard` credits are an auxiliary reading: when the two cannot be converted, report both at the checkpoint and label the auxiliary value; never compare mixed units or present a planning estimate as measured usage.

**Unmeasurable environments:** If the current agent environment cannot expose a model-request counter or session usage records, record the measurement as `unmeasurable / 不可计量 / 未实测`. Do not substitute a planning estimate, do not state the ceiling as verified, and do not treat the missing measurement as an unresolved blocker or repeatedly ask the user to decide the same measurement question. Continue within the approved slice and record the limitation in the delivery checklist. This rule does not waive slice approval, verification, review, or any other acceptance requirement; if the platform later exposes usage, resume using the authoritative counter.

At session start record `start_requests` (or the current available counter). Checkpoints report the delta since that baseline, not the cumulative total.

1. **Start gate:** Confirm the accepted slice, budget ceiling, acceptance map, verification environments, and expected evidence. Do not start implementation while any of these is unresolved.
2. **High-cost work:** Before and after a full dual-axis review or other high-cost operation, check the active budget status and report material changes. When the `spend-guard` skill is available, use it at this checkpoint to verify the current session and report the task credits alongside the authoritative model-request status when available; never reuse another session's totals.
3. **First complete review:** Report measured usage when available, findings, remaining acceptance outcomes, verification gaps, and the proposed next slice. Wait for the user's direction before starting further substantial work.
4. **Budget limit:** When the approved ceiling is reached, warn, finish the verification step already running, then stop new substantive work and wait for the user to decide whether to raise the ceiling, narrow the remaining slice, or stop. Do not interrupt a command or test mid-run, and do not skip required verification or review to fit the budget.

When the executing environment provides the `spend-guard` skill (for example a Copilot/Rider session with local Copilot session usage data), spend tracking is part of issue workflow by default: run its mark command once after the start gate is confirmed and before the first implementation action, query status at the budget checkpoints above, and settle once at task end. Do not wait for the user to say “开始计费”. The skill lives in the external skills repository; refer to it by name and do not modify its files. Keep model requests as the authoritative budget unit; `spend-guard` credits are an auxiliary reading and must be labeled separately—never pass a model-request ceiling to its `--budget` unless the issue also approves a credits ceiling. Call status/settle at most five times per session and prefer checkpoint queries over repeated `--status` polling; do not run blocking `--live` without `--for`. If the skill, session usage data, or model-request counter is unavailable, state that actual usage cannot be measured and apply the unmeasurable-environment rule above; do not present the planning estimate as actual spend. Record the baseline/settlement result or the unavailable/unmeasurable reason in the delivery checklist. An existing convergence checkpoint remains in force independently of budget status.

### 预算检查点执行与审批记录边界

预算检查点只在当前 issue 的已批准预算计划中的时点执行，不是每条用户消息都查询。仓库的检查点规则优先于通用 `spend-guard` skill 中“每轮查询/处理每条用户请求前查询”的默认提示；`spend-guard` 是计量工具，不能自行改变预算或授权。

- **何时停**：达到或预计将超过已批准上限、需要调整行数或模型请求上限时，停止新的实质性工作，按 [checkpoint 模板](../templates/checkpoint.md) 向用户提出明确决定请求。不得通过继续发起会触发权限审核的写入/命令来征询预算批准。
- **分别写清楚**：模型请求上限和行数上限是两个独立口径，请求中必须分别列出当前值、已批准值、建议的新值和影响范围，不得混写或互相替代。`spend-guard` 的 credits 也只能作为辅助读数。
- **权限弹窗不是审批记录**：工具权限审批、Assisted Approve 的弹窗及其理由、批准/拒绝时的 feedback 文本，只作用于那个具体工具动作。它们不是预算或行数上限的批准记录，Assisted Approve 审核器写出的预算解释也不能作为权威状态。即使用户在权限反馈里输入“新上限 N”，worker 也应停下，回到普通对话请求确认；不得据此写“用户已批准”。
- **什么才算审批记录**：用户在普通对话中明确确认后，worker 必须先在对应 `#<issue>` 评论中记录批准：日期/时间、批准的模型请求上限（旧→新）、行数上限（旧→新，如适用）、适用范围和仍保持不变的限制。评论发布成功前，旧上限继续生效，不能靠评论草稿或权限弹窗继续超过旧上限。记录评论失败时就报告失败并继续暂停，不得声称已记录。
- 权限弹窗可以批准具体工具动作，但不能替代上述预算裁定；不要为了绕过预算检查而请求扩大全局权限。

### 检查点报告必须带具体的审批请求

用户检查点是**一次明确的决定请求**，不是只有状态描述的暂停。结束报告前，用 [checkpoint 模板](../templates/checkpoint.md) 写清「需要你决定：<一句话问题>」、建议、选项及后果、批准后的下一步、预算/范围影响；不要只写「已暂停」「等待指示」就让用户猜下一步。若本次无需用户决定，就明确写「无需决定」并继续执行已批准步骤。

同一 worker 同时有多个待决定项时，按 issue 分开，每项一句可执行的请求；orchestrator 汇总成一份去重的待审批清单，用户不需要从多份原文里拼出问题。批准只解锁请求中的那一步，不等于批准后续所有步骤。

## Completion gate

Apply this gate before an issue-related handoff, commit approval request, completion claim, or closure:

1. Re-read the current issue acceptance criteria, required dependencies, and any explicitly agreed scope changes. If a criterion is ambiguous, obtain clarification before treating it as satisfied.
2. Update the pre-work acceptance map as the delivery checklist, accounting for every criterion and its planned coverage. For each item, cite the implementation location and actual verification evidence, including the command or test, result, and platform where applicable; retain explicit remaining work for items not included or blocked.
3. Use one status per item: **verified** (implemented and required verification passed), **implemented, unverified**, **not implemented**, or **blocked** (state the blocker). A code inspection may be evidence for a structural requirement; it does not prove runtime behavior. Required negative, concurrency, timeout, failure, and platform cases need their own applicable evidence.
4. Check the final patch against the required review findings and verification results. Resolve findings that contradict acceptance criteria, or record them as remaining gaps. Evidence must apply to the delivered code; after a relevant change, repeat the affected verification and review.
5. When presenting or claiming completion, sync the original issue body's `## Acceptance criteria` list to the gate result: change only the checkboxes — `- [x]` for **verified**, `- [ ]` for every other status — and do not rewrite or remove criterion text. Leave unverified criteria unchecked and list their gaps. Before a complete closure, run `bash scripts/check-acceptance-checkboxes.sh <issue>`; it must exit 0 and report every criterion checked. The checkbox state mirrors the gate evidence; it never replaces it and does not prove verification by itself.
6. Claim the issue complete only when every current criterion is verified and no acceptance-blocking finding remains. Otherwise report **partial delivery** and list the remaining work, blockers, and required verification.

`suggestion` findings and purely defensive hardening without a triggerable failure path are not acceptance-blocking. Only behavior, correctness, spec, or delivery-blocking defects that contradict acceptance criteria block completion. A risk the user explicitly accepts and records is not open.

Use this checklist shape in the handoff or PR body; it extends the pre-work map with actual delivery status and evidence:

| Acceptance outcome | Planned coverage and slice boundary | Verification plan (command/test, assertion, environment/platform) | Status | Implementation, actual evidence, or remaining gap |
|---|---|---|---|---|
| One independently assessable requirement | Included / not included / blocked; remaining work | Exact verification and required environment | One status above | Source location and result/platform, or specific missing work |

Build success, an unrelated green suite, a running process, or historical test results cannot substitute for the behavior a criterion requires. In particular, distinguish Server in-process tests from real-process/network verification, and Unity script compilation from tests, Player builds, and runtime verification. An unavailable environment leaves the affected item unverified or blocked.

**Partial commits are allowed with explicit approval.** State their scope and outstanding criteria before requesting approval; approval to commit is not acceptance of the whole issue, permission to waive criteria, or permission to close it. Deferring a requirement to a follow-up issue does not satisfy it: obtain explicit agreement to change the scope and record that decision in the issue before using the revised criteria.

After creating a partial-delivery commit, record it on the corresponding issue with `gh issue comment <issue> --body ...`. Include the full commit SHA, commit subject, delivered scope and verification, and the remaining acceptance criteria or blockers. Confirm the comment was created before reporting the partial delivery; if the issue comment fails, report that failure explicitly and do not claim the issue has been updated. Repeat this for every partial-delivery commit. Keep the issue open unless closure is explicitly requested.

Completion and closure are separate decisions. Even when the gate passes, close the issue only when explicitly requested, using the existing issue-comment convention above. Before an explicitly authorized complete closure, sync the checkboxes as required by step 5 and include the helper result in the final comment; do not close while a verified criterion still shows `- [ ]`. An explicit request to cancel or close incomplete work must be recorded as such, not described as verified completion; keep its unverified criteria unchecked.

评审后的后续提示（包括提交批准后的下一步）按 [review-followup 模板](../templates/review-followup.md) 写：逐项列出「本次授权」的动作，没列出的不授权；用户只说“批准提交”时只授权 commit。

### Gate B non-blocking 的后续项

Gate B PASS 后，若当前 issue 不是 `follow-up`，把同一次评审的全部 non-blocking 汇总成**一条**后续 triage issue，不要逐条拆票；没有 non-blocking 就不建。正文按条目编号逐条写清问题、reviewId、kind、原文件和行号，已有 issue 的条目注明链接即可。它只是留给后续 triage / Gate A 判断的待办，不属于当前 issue 的验收范围或 blocking；不要因此再送 Gate B。

这条 follow-up 是后续链的终点（一次性归档，链长 ≤ 1）：

- **只有非 follow-up 的 issue 才建 follow-up。** 当前 issue 带 `follow-up` 标签时，其 Gate B PASS 不再新建任何后续 issue；新的改进建议只留在 `review.md`，不建票、不阻塞关闭。
- **follow-up 的 Gate B 只有 blocking 与不阻塞两种。** 该 issue 列出的条目未修完、未记录不采纳理由、引入回归或破坏验收 → blocking；其他新改进建议不算 non-blocking，不要求建票。实现中发现的真实缺陷按 blocking 处理，或由用户决定另开普通 bug issue，不通过 non-blocking 自动归档。
- **逐项 triage 一次性定性。** follow-up 的 triage / Gate A 对每个条目给出 采纳 / 不采纳 / 延期 之一并记入 issue 评论：采纳项写进验收；不采纳项记录理由后永久关闭，后续评审不得重复提出；延期项不建票、不承诺。

**Gate A 的 non-blocking 从不产生后续 issue。** 无论 issue 是否带 `follow-up` 标签，Gate A non-blocking 都是方案阶段的可选建议，必须在方案落地时逐项处置并记入 issue 评论或 plan 的处置段：

- 采纳 → 并入当前方案/实现；若改变已批准方案，按正常流程更新 plan 并重送 Gate A，不新开票；
- 不采纳 → 记录理由后永久关闭，后续评审不得反复提出；
- 延期 → 不建票、不承诺。

### Gate B 送审简报

完成自主双轴审查并写好 `implementation/request.json` 后，worker 给用户的送审通知统一按 [Gate B 送审简报模板](../templates/gate-b-brief.md)；必须列请求路径、base、planHash、审查轮次/结论、最终快照核验、实际验收测试、ticket 检查和当前模型请求预算。该简报只是送审通知，不代表 Gate B 已 PASS；缺失或未验证的项不得省略。

### Worktree 的 Gate 评审通道

`.review-git/` 是主 worktree 根下由 review-bridge/DSH 监听的本地评审台账，不随 `git worktree add` 复制。linked worktree 必须在自己的根目录通过符号链接接入同一份台账：

```bash
ln -s "<主 worktree 根>/.review-git" "<linked worktree 根>/.review-git"
```

- 使用 worktree 内的路径，例如 `.review-git/issues/#87/plan/plan.md`；写文件通过符号链接落到主仓库的同一台账，review-bridge 才能看到。不要把主仓库绝对路径直接交给 Copilot，也不要在 worktree 里新建一个普通 `.review-git` 目录或复制一份。
- 链接已存在时先核对目标：`readlink .review-git` 应指向主 worktree 的 `.review-git`。若它缺失或指向错误，worker 自行创建或修正符号链接，不要因此阻塞流程；主 worktree 根可用 `git worktree list --porcelain`（第一项为主 worktree）确认。若 `.review-git` 被普通目录、文件占用或目标已被占用，不删除、不覆盖、不合并，保留现场并报告。
- 该链接是本机未跟踪设置，不得提交。确认本地 Git exclude 已忽略 `.review-git` / `.review-git/`（本仓库位于共享的 `.git/info/exclude`）；如果 `git status` 把它显示为未跟踪，先在本地 info/exclude 中补齐，再继续。
- 启动方可以提前准备该链接，并在开工提示中给出 worktree 内的通道路径；但链接缺失或指错不再是阻塞条件，worker 按上面的规则自行接入。
- 这条规则只涉及 Gate 评审通道。环境预检等实际结果仍须记录到 GitHub issue 评论，不能只放在 `.review-git` 或 worktree 外的本地文件里。

## Pull requests as a triage surface

**PRs as a request surface: no.** Pull requests are not triaged as feature requests by default.

## Publishing specs

When a skill says to publish a spec to the issue tracker, create a GitHub issue.
