# #50/#51 会话复盘：小切片快收敛，owner mailbox 多轮收敛（2026-12-25）

> 范围：2026-12-24 18:33 至 2026-12-25 01:18（本地时间）的 Sprint 3 启动会话，覆盖 #50 Dedicated Root gate/owner 边界与 #51 owner mailbox 生命周期请求。  
> 依据：DSH 主会话 `session-883376bf-1c16-4825-9c13-00c49416e2c3` 的 `session.v4.jsonl.zstd`（其内工具调用、消息与时间）、#50/#51 issue 评论、`Bliss.worktrees/issue-51/LocalArtifacts/code-review/review-log.json`、`.review-git/issues/#51/implementation/state.json`、`git log` 及最终验证日志。  
> 以下是候选改进，不构成实施授权。

## 事实与证据

- **#50**：18:33 用户给出 Sprint 3 解锁顺序，18:33–19:45 完成。最终 diff 214 行（197 insertions + 17 deletions；批准 300 行）。自主双轴 R1 full 有 1 条 substantive + 3 条 suggestion，R2 incremental dual-axis 0 findings；注释审核修 1 条摘要措辞后通过。最终 Root 定向 Debug/Release 各 82/82，check-local exit 0，Unity 编译 0 error；提交 `be6f464`，合并 `ee450dd`，关闭并删除 worktree。
- **#51**：19:55 开始，01:16 关闭，跨度约 5.4 小时（#50 的约 4 倍）。最终 diff 2157 行（+2090/−67；原批准 900，途中四次上限为 900 → 1300 → 1500 → 3000）。最终 `RootOwnerMailboxTests` 单文件 1226 行、新增 26 个测试；合并后 Root 定向 108/108（Debug、Release），check-local exit 0，Unity 编译 0 error。
- **#51 的审查轮次**：自主双轴 6 轮全部为 full（R1–R6，净耗时合计约 27 分钟）；23 个 stable findings（19 substantive 全 fixed，4 suggestion 中 2 fixed、2 deferred），共 27 个 occurrence。R6 双轴均 0 findings 后，Gate B 第 1 轮仍以 73 分 CONDITIONAL 给出 **2 条 blocking**（并发重复 RequestRemove；创建中 Root 被 Remove），修后 R2 PASS（86），又因处理一条 Gate B non-blocking 的 token 台账增长而重开，R3 PASS（87）。
- **#51 的预算与检查点**：三次触达 design-convergence stop gate（`review_log.json` 的 `stop_gate_acknowledgements`：R2 same-category `api-documentation`，R4、R5 third-full），都需要用户再次授权才继续。主会话在 #51 区间有 14 次 `ask_user_question`、470 个 `tool/call`（同期 #50 为 2 次/324 个）。
- **#51 的移除身份逻辑换过多次实现**：`_retiredRootIds` 的 transient 判断 → 每 id removal generation → 每 id registration token 比较 → 成功移除 token 的永久记录 `_requestRemovedTokens` → 最终的 `_activeRemovalClaims` in-flight claim。每一版都被下一轮审查用另一个时序推翻；最后由用户指出 token 台账在 id 回绕前仍会累积约 21 亿条，改为请求准入时领取、结算时释放。
- **Gate B 的顺序事故**：自主 R6、注释审核、check-local 和快照验证都完成后，主会话在 00:19:26 提交并推送 `bd20763`；Gate B `implementation/request.json` 到 00:22:58 才创建。此前用户问「你送审过 Gate B 吗」才发现 `implementation/` 目录根本不存在。Gate B R1 对 `bd20763` 给出 CONDITIONAL 后，才有修复提交 `711e66a` 和合并 `06b8dae`。
- **既有 ProjectChecks 没有参与 #51 的本地门禁**：`Tools/CodeReview/check-local.sh:47-51` 只运行 `Tools/ProjectChecks/tests` 的 tooling 单元测试，不运行 `check_public_docs.py` / `check_test_hygiene.py`；主会话 transcript 中没有 `check_public_docs` 调用。CI 虽有这些步骤，但 `.github/workflows/dotnet-ci.yml` 只在 `pull_request` 或 push `main` 触发，`gh run list --branch develop_issue_32` 为空。合并后（`06b8dae`）实测：`check_public_docs.py --base 7f70938` exit 1，报 13 条 missing XML doc，全部在 `RootOwnerMailboxTests.cs:11-43` 的 private nested observation class 的 `public` 字段；`check_test_hygiene.py --base 7f70938` exit 1，正是 Gate B 已指出的 `SpinWait.SpinUntil` 行 1142。`#50` 的 diff（`cee7093..be6f464`）两项都通过——这些不是新写规则，而是 #51 新测试布局踩到的现有规则/误报。

## 候选改进（按优先级）

### 1. 高：把既有 ProjectChecks 接进 diff 门禁，并修正 public-docs 对 private nested 类型的误报

**证据：** 见上：check-local 没跑这些检查，CI 不覆盖 `develop_issue_32`；`check_test_hygiene` 确实会在本票命中真实问题，而 `check_public_docs` 对 private nested observation class 的 `public` 字段产生 13 条误报（有效可见性为 private，注释审核已明确豁免）。整个过程已经有一套能发现 Gate B 非阻断项的工具，却因为入口没有接线而未运行。

**建议：** （a）让 `check_public_docs.py` 解析外层类型可见性，跳过 private/internal 外层内的成员（或把注释审核认可的有效可见性规则写进 checker）；（b）给 `check-local.sh` 增加按任务 base/snapshot 的 diff 模式，依次运行 `check_public_docs.py --diff`、`check_test_hygiene.py --diff`、`check_commit.py --diff`，列进 acceptance map 的验证命令；（c）把 ProjectChecks 加到 integration branch 的推送门禁或 pre-push/提交批准脚本。不要只把它放进只在 PR/push main 才跑的 CI。

**验收：** 对 #51 合并前快照运行新入口会 exit 非 0 并命中 `SpinWait` 规则；修掉 private nested 误报后 `check_public_docs` 返回 0；对 #50 diff 两项仍为 0；对空 diff 不报错。验收映射必须把该命令列为「提交批准前」的必跑项。

**落点：** `Tools/ProjectChecks/check_public_docs.py`、`Tools/CodeReview/check-local.sh`、`.github/workflows/dotnet-ci.yml`、`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 的最终验证节。  
**状态（2026-12-25）：** 未实施。

### 2. 高：把 Gate B PASS 设为提交/推送/合并前的机械前置条件

**证据：** 见上：R6 自主双轴 0 findings、`review_log.py verify` 通过、check-local 全绿、最终 snapshot verify 通过——这些门禁全部绿，仍没有任何检查阻止 `bd20763` 在 Gate B 请求之前提交并推送；只有用户提问才暴露缺失。`review_log.py verify` 不读取 `.review-git/issues/#<n>/implementation/state.json`，`review_log` 的 6 轮与 Gate B 的 `status/verdict` 仍是两个世界。

**建议：** 增加一个供提交批准和合并前调用的机械检查（例如 `Tools/CodeReview/check_gate_ready.py --issue N --phase commit|merge`）：要求 Gate A `closed/PASS` 且 planHash 匹配、Gate B `closed/PASS` 且 targetHash 与当前快照一致、`review_log.verify` 通过、必需 finding 已终结、最终 snapshot verify 通过；检验失败时明确打印缺失状态。把它写入 CommitProtocol 的「请求提交批准前」和合并步骤；有 git hook 时可让 pre-push 调它（本地至少让提交批准脚本自动生成检查结果）。#51 的 Gate B 是在提交上加的补审，应被这个检查在 00:19:26 前拦住。

**验收：** 重放 00:19 状态（Gate A PASS、实现未送 Gate B）时命令必须 exit 非 0 并指出 `implementation/state.json` 缺失；Gate B `CONDITIONAL`、snapshot hash 不匹配、review-log 有 open valid finding 也分别失败；Gate B 第 3 轮 PASS 后通过。写进提交批准模板的必跑输出。

**与检查点触发的渐进式阅读的关系：** [`Bliss.CheckpointReadingDesign.md`](../../workflows/Bliss.CheckpointReadingDesign.md) 明确说明它只是阅读顺序，不是审批门、验收条件或新状态源，且运行时接入尚未实施。它把「Gate B PASS」列为稳定检查点，之后才给出 Completion gate / CommitProtocol / review-followup 的阅读入口；但它的阅读地图从「实现完成 → 自审启动前」直接跳到「Gate B PASS」，缺少「自主双轴 + 注释审核完成 → 写 `implementation/request.json` 送 Gate B」这一步的入口。因此两者是互补的两层：阅读检查点补的是「到点会收到下一步指令」的可发现性，机械检查补的是「没送 Gate B 就不能提交/push/merge」的不可绕过性。即使渐进式阅读已接入，也仍需机械前置；同时建议在阅读地图中补上这个送审前检查点，避免下一次仍然靠记忆想起 Gate B。

**落点：** `Tools/CodeReview/`（新 checker + `review_log.py verify` 或 wrapper）、`docs/agents/workflows/Bliss.CommitProtocol.md`、`docs/templates/review-followup.md` 的授权/门禁说明。  
**状态（2026-12-25）：** 未实施。

### 3. 高：并发身份协议先写「登记身份 × 时序」矩阵，再开始实现与审查

**证据：** `review-log.json` 的 6 轮自主复审（R1 14、R2 7、R3 2 个 duplicate、R4 2、R5 2、R6 0）仍没在 Gate B R1 之前发现两条 blocking；R3–R5、Gate B R1 的缺陷全部围绕「一个 RequestRemove 指向哪个 registration、在请求排队/claim/worker 停下/RootDisposed/退休/同 id 重建的哪个时刻到达」。同一个机制连续换了五种身份断言（见事实段），每次都靠下一次审查重新发现。R6 已 0 findings，Gate B R1 仍新增 blocking，说明只在文字上约定「同 id 并发」不足以逼出交错组合。

**建议：** 给并发/生命周期类 ticket 的 acceptance map 强制一页「事件时序矩阵」：行是请求发起时 Root 状态（不存在/Creating/Ready/Retiring/Removed/同 id 已重建）与动作（RequestRemove 两次、legacy Remove、caller cancel、manager IsStopping、RootDisposed 到达），列是必须满足的 outcome（拒绝/成功/不动替代 Root）。同时写下 identity 不变量：请求绑定发起时的 registration token；只允许原 Root 被移除一次，替代 Root 永不被旧请求触碰，结果至多一次。验收表里给每个非空交叉点一个测试或明确「不适用」。可选：用一个可人为重排消息的 mailbox harness 参数化这些顺序。

**验收：** 在 #51 动手前审阅矩阵，就能列出「创建中移除」「同 pump 两个 MainThread RequestRemove」「旧 RootDisposed 晚于重建」等行并写测试；review agent 在 R1 可以按矩阵指出空缺，而不是把它们留到 R4/R5/Gate B R1。

**落点：** `docs/agents/large-task-workflow.md` 的 acceptance map 模板 / `docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 的 Spec 审查检查表。  
**状态（2026-12-25）：** 已实施（#171）。`issue-tracker.md` 要求并发／生命周期切片在 acceptance map 中先写身份不变量和「事件时序矩阵」（[模板](../../../templates/event-timing-matrix.md)），覆盖状态 × 事件、竞态／迟到／重复到达、时间与取消、未覆盖与假设，每个适用项有验证或“不适用”理由；`Bliss.WorktreeCodeReviewWorkflow.md` 增加对应 Spec 审查；`large-task-workflow.md` 加入口。实际约束效果由下一次使用矩阵的并发切片验证。

### 4. 中高：测试文件 800 行约定要自动预警，行数预算要按测试规模预估

**证据：** #51 的 `RootOwnerMailboxTests.cs` 到合并时 1226 行，Gate B R2、R3 都指出现约 800 行应拆 partial 的约定；我们在 1500 行预算下靠删空行、合并断言硬挤，之后又批准 3000 行才完成。该约定在 `Bliss.TestAndBenchmarkConventions.md` 有文字，但 `check_test_hygiene.py` 不检查文件长度，check-local 也不跑它。预定的行数区间 450–750 与实际 2157 也差约 3 倍。

**建议：** 在 `check_test_hygiene.py` 增加「新增/修改测试文件超过阈值则警告，要求按场景拆 partial/文件」的检查（阈值沿用 800）；acceptance map 里把测试行数单独估算，并举出拆分文件计划，而不是把实现+测试塞进一个总数；审查模板对超过阈值的文件给一个明确 action，不再只留 non-blocking。

**验收：** 对当前 #51 快照（1226 行）检查会产生一条可定位的警告；拆出至少两个场景文件后警告消失；新增 50 行小测试不会触发告警。

**落点：** `Tools/ProjectChecks/check_test_hygiene.py`、`docs/agents/workflows/Bliss.TestAndBenchmarkConventions.md`、acceptance map/checkpoint 模板。  
**状态（2026-12-25）：** 未实施。

### 5. 中高：完成门禁必须回写原 issue 的 Acceptance criteria 复选框

**证据：** #50 在 completion gate 后、提交批准前把 issue 正文 5 条 `- [ ]` 改为 `- [x]`，所以关闭时原验收清单能直接反映 verified 状态；#51 在关闭评论里逐项写了 completion gate 和证据，但正文 5 条仍是 `- [ ]`，关闭后也没有回填。旧 Completion gate 只要求 acceptance map 和评论里的证据，没有一句话要求更新原 issue 的 checkbox，执行者只能靠偶然记得。

**建议：** 把「回写原始 Acceptance criteria 复选框」写成 completion gate 的必做步骤：`verified` 才打 `[x]`，其余保持 `[ ]`；只改 checkbox，不改 criterion 文本；关闭已授权完成票前运行机械检查，未全通过不得用 `gh issue close` 把未勾的清单留在已关闭 issue 上。授权关闭时明确这一步属于 completion gate 的 bookkeeping，不新增验收范围。

**验收：** `bash scripts/check-acceptance-checkboxes.sh 50` exit 0（5/5）；对当时未回填的 #51 exit 1（0/5）；回填后 exit 0。`issue-tracker.md` 的 Completion gate、`AGENTS.md` 的完成门禁指针、`review-followup.md` 的关闭授权说明和 `ticket.md` 的 DoD 模板都指向同一条规则。

**落点：** `docs/agents/issue-tracker.md` 的 Completion gate、`AGENTS.md` 的完成门禁指针、`docs/templates/review-followup.md`、`docs/templates/ticket.md`、`scripts/check-acceptance-checkboxes.sh`。
**状态（2026-12-25）：** 已实施。新增 `scripts/check-acceptance-checkboxes.sh`（解析原验收清单并返回明确退出码），并在 #51 补勾 5 条已由 completion gate verified 的原始验收标准；`check-acceptance-checkboxes.sh 51` 5/5。
