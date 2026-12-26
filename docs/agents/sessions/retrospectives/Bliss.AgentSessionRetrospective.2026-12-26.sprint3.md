# Sprint 3 会话复盘：8 票跨 41 小时，Gate 授权的空窗与重复接线的成本（2026-12-26）

> 范围：2026-12-24 18:20 至 2026-12-26 11:35（Asia/Shanghai），#50 → #51 → #52 → #53 → #167 → #168 → #169 → #33，以及随后关闭的 #31。  
> 依据：当前 DSH 主会话 `session-883376bf-1c16-4825-9c13-00c49416e2c3` 的 `session.v4.jsonl.zstd`（34 个 turn、约 64 MB 解压日志）、`~/.dsh/review-bridge/apply.log`、本次 issue 评论与最终 commit。统计由事件时间戳与 `tool/call` / `tool/result` / `ask_user_question` 配对得出；墙钟含用户离开和其它空闲，不等于模型推理时间。  
> 以下是候选改进，不构成实施授权。旧候选中仍未实施的，只在「旧候选复现」处指向，不重复建条目。

## 事实与证据

- **交付结果**：8 个实施票全部关闭并合入 `develop_issue_32`；最终 `develop_issue_32` 为 `bc0b021`。顺序与合并点：`ee450dd` #50、`06b8dae` #51、`158c81a` #52、`21577b6` #53、`9616fee` #167、`0e4bf2f` #168、`c4eef58` #169、`bc0b021` #33。随后按用户决定关闭 #31（10/10 验收），#27 保持 open 以等待 Sprint 4。
- **时间**：会话日志从 12-24 18:18:54 到 12-26 11:35:56，共 **41 小时 17 分**。相邻事件间隔 ≥10 分钟的总时长约 **25.9 小时**；扣除后剩下的交互窗口约 **15.3 小时**。最长两段是 13.5 小时（#51 交付后至 12-25 15:08）与 6.6 小时（#33 自审收敛决定，03:56→10:35）；均主要是等待用户，不是 reviewer 或构建卡住。
- **交互成本**：`tool/call` 共 **2,687**（`bash` 2270、`wait_agent` 107、`job_output` 82、`subagent` 68、`apply_patch` 52）；`ask_user_question` **46** 次且全部有答案，调用到回答的等待合计 **12.28 小时**；`approval/asked` **13** 次。46 个问题中，含 stop gate / 收敛决定措辞的有 12 个（如 #51 R2/R4/R5、#52 R2、#53，以及 #167、#168、#169、#33 的收敛决定）。`subagent` 调用 68 次，上下文压缩 6 次。
- **单 ticket 峰值**：#51 从 19:55 到次日 01:16，约 5.3 小时，自主双轴做到 R6，Gate B 三轮（R1 CONDITIONAL 有 2 条 blocking）；#33 约 8.3 小时，其中 Gate B 首轮被授权等待占掉；#169 的 R1 full 为 14 条 substantive + 1 条 duplicate，之后 R2 又有 3 条，R3/R4 才双零。
- **Gate B 授权空窗（#33，正式记录见 #33 评论）**：02:35:30Z 文件通道进入 `reviewing`；02:36:42Z `apply.log` 报「在等待授权，请到 DSH 界面确认」；主会话只看到 `state.json=reviewing`，持续等待；03:05:43Z 触发 1800 秒 `review-timeout`、`state=error`、没有 `review.md`。授权后 review 会话实际给出 PASS 89，但文件通道不认这笔结果。03:24Z 用同一 snapshot 重送，03:30:43Z 才得到正式 round 2 PASS 87（`rv-d9647b57-…`）。即：同一个通过结论花了两轮、约 55 分钟，只因「等待用户授权」被计入了 review 超时，且主会话看不到等待原因。
- **Gate 接线靠用户纠错**：12-25 22:40 用户问「#167 工作区里的 .review-git 链接到主工作区里了吗」——此前 Gate A 请求落在主仓库不是 worktree，状态一直没有出现；12-26 01:20 用户问「Gate B 请求是不是写错了」——#168 把请求写到了 `implementation/requests/round-1.json`，而通道要求 `implementation/request.json`，等了约 5 分钟 `no state yet`；更早 #51 则是自主 R6 和验证全绿后直接提交，用户问「你送审过 Gate B 吗」才补送。三次都是人工发现，而不是工具拒绝。
- **验收命令本身曾损坏**：#33 预检执行 `explore --filter '*RootScheduling*'`，旧 `RootSchedulingBenchmark` 的 3 个 RootCount 全部在 `Initialize()` 对未完成的 `ETTask<int>` 调 `GetResult()` 抛 `NotSupportedException`；`RootSchedulingModeBenchmark` 6 个 case 却成功。这个旧基准在 #50 把 `RootManager.Create` 改成异步后坏掉，但 `check-local.sh` 的 `BlissBenchMark.Test`（53 条）不执行 benchmark 的 `GlobalSetup`，因此整段 Sprint 都没红。修复后 `explore` 9 case exit0、gated sibling 6 case exit0。
- **GitHub 推送两次由用户代劳**：16:56 和 23:56 先后尝试 `git push` 均遇连接超时（`Failed to connect to github.com port 443`、`Recv failure: Operation timed out`）；排查期间还做了 DNS、IPv4、curl 探测。用户说「我手动push了，最近 agent 取 push 代码几乎无法成功」。两次最终都由用户手工 push。
- **验证痕迹**：交付成果不是只停在说明——#169 的最终全量 run 为 exit 0（E2E 5/5、EditMode 19/19、check-local 29/144/266/53、Formal 6 case）；#33 为 268/268、check-local 29/144/268/53、explore 9 case、Formal manifest 6 case。两票均通过 Gate B、completion gate 和验收复选框检查。

## 候选改进（按优先级）

### 1. 高：让 review-bridge 的「等待授权」可见并在等待期间暂停超时，保留迟到结论

**证据：** 上节 #33 Gate B：等待授权 29 分钟后写入 `review-timeout`（1800s），`state.json` 在等待期间只有 `status=reviewing`、没有 `reviewId` 或授权提示；主会话只能反复轮询；授权后 review 会话已给出 PASS 89，却因状态是 error 必须重送，得到 round 2 PASS 87 才归档。等待原因只写在 `~/.dsh/review-bridge/apply.log` 的一句日志里。  
**建议：** （a）等待用户确认时把状态置为 `awaiting-authorization`（带 reviewId、所需权限和发起时间），并主动发通知；（b）把「等授权」的墙钟从 1800s review 超时中扣除，授权后继续原 session；（c）即使已经超时，也保存迟到 verdict 为 `timed-out/review.md` 供人工判定，别丢弃已完成的评审。提供 `review-bridge status --issue N` 或等价的只读查询，替代主会话读日志/猜测。  
**验收：** 在 Gate B session 触发一次需确认的权限，等待跨过原 1800s 后 state 仍为 `awaiting-authorization` 且计时暂停；授权后同 session 写出 `review.md`/closed PASS，无需重送；主会话轮询 10 秒内能辨认等待原因。  
**落点：** DSH `review-bridge` file-channel/状态机；`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 的 Gate B 等待与升级说明。  
**状态（2026-12-26）：** 未实施。

### 2. 高：Gate 提交改成带自检的单一入口，链接/路径/状态不对立即失败

**证据：** 上节三次用户纠错：#167 的 `.review-git` 没指到主仓库导致 Gate A 请求不可见；#168 请求写到了 `implementation/requests/round-1.json` 而不是 `implementation/request.json`；#51 没送 Gate B 就提交。三处都不是设计问题，而是「正确路径/前置状态」靠会话记忆，失败后 watcher 只是不产生 `state.json`，要等用户发现。  
**建议：** 提供一个可执行入口（如 `Tools/CodeReview/review_request.py plan|implementation --issue N --worktree PATH`）：先断言 worktree 的 `.review-git` 解析到主仓库、planHash/state 匹配、规范路径存在且旧请求未残留；原子写入 canonical request；随后用有界轮询检查 `state.json` 出现并报告 `reviewId/status`，超时给出具体诊断（不是静默 TIMEOUT）。CommitProtocol 和 worktree 预检调用它；把「Gate B closed/PASS」作为提交前机械断言（承接旧候选 ENV-2026-12-25-02）。  
**验收：** 对缺失 `.review-git` 或不规范请求路径重放时，命令非零并打印修复命令（不再出现「等待 5 分钟 no state」）；正常路径一行成功并返回 reviewId；未送 Gate B 时提交前检查 exit 非 0。  
**落点：** `Tools/CodeReview/review_request.py`（或扩展现有 review 工具）、`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`、`docs/agents/workflows/Bliss.CommitProtocol.md`；DSH review-bridge 若可改则同时让 watcher 对错路径文件报错。  
**状态（2026-12-26）：** 未实施。

### 3. 中高：用“预算批准时的一次性预授权”减少 stop gate 的逐轮人工等待

**证据：** 46 次 `ask_user_question` 的等待合计 **12.28 小时**；其中 12 个问题含 stop gate/收敛决定。最长的 6.6 小时是 #33 的「确认收敛，送 Gate B」，2 小时是 #53 验收过滤范围。流程的每道门都合法，但用户不在时所有进度停住；#169 在 R2 same-category、R4 marginal-yield 各问一次，#33 又在 R3 marginal-yield 问一次，审到收敛后还要再等「确认收敛」和「提交授权」。  
**建议：** 在预算批准时给一个可记录的「预授权范围」：在已批准行数/请求预算内，`marginal-yield`（连续两轮 0 新增）自动按「继续确认直到收敛」处理；`design-convergence-same-category` 仍暂停询问。把选择写成 issue 评论，`start-round --stop-gate-user-decision` 可引用它；审到 0 findings 后直接发 Gate B，但 commit/push/merge 仍需单独授权。  
**验收：** 下一次同型 ticket 的 `review_log` 连续两轮 0 后无需新 `ask_user_question`，不触碰 design-convergence 门；自动记录引用到预授权评论；不得越过 commit/push/merge/关闭授权。  
**落点：** `Tools/CodeReview/review_log.py` 的 stop-gate 记录规范、`docs/agents/issue-tracker.md` / `docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 的预算与检查点模板。  
**状态（2026-12-26）：** 未实施。

### 4. 中高：给基准加最小 smoke 门禁，避免异步 API 改动让旧 benchmark 静默腐烂

**证据：** #33 预检的 `explore --filter '*RootScheduling*'` exit1；`RootSchedulingBenchmark` 三个 RootCount 都因 #50 改为异步的 `RootManager.Create` 后仍同步 `GetResult()` 而在 `GlobalSetup` 抛 `NotSupportedException`。`check-local.sh` 的 `BlissBenchMark.Test` 53 条全绿未覆盖这个入口；#33 的验收靠人读日志才发现。  
**建议：** 在 `check-local.sh` 或专门脚本里增加有界 benchmark smoke：对关键 benchmark 组（至少 `*RootScheduling*`）用极小 job（如 IterationCount=1、WarmupCount=0，或直接用 harness 调 `GlobalSetup`/`[Benchmark]`）跑通并断言 exit0/发现所有 `GlobalSetup` 异常；不要用真实正式测量耗时。将 `BlissBenchMark.Test` 增加 `waitForCreation` 的成功/超时/异常任务单测（#33 Gate B non-blocking 已有此建议，号 #178）。  
**验收：** 重放当前 HEAD（修复前）会因 `RootSchedulingBenchmark` timeout/`NotSupportedException` 非零；修复后 9/6 case smoke exit0；常规单元测试耗时增加不超过约 1 分钟。  
**落点：** `Tools/CodeReview/check-local.sh`、`Tools/ProjectChecks/`、`BlissBenchMark.Test`；`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`。  
**状态（2026-12-26）：** 未实施。

### 5. 中：验后修改后用“证据新鲜度/stamp”检查提醒，而不等 reviewer 反复指出

**证据：** #52 R3 的 Spec finding 说接受 source edits 后所有验证证据过期；#169 R1 Spec 指出一行 runner 小改让 2000 行实现后的最终跑次与 snapshot 不符，需重跑整套约 5 分钟；#33 R1 Spec 也指出正式 manifest/check-local/最终评论不全。改动→跑验证→再小改→全部证据失效的循环在多次 ticket 重复。  
**建议：** 在所有最终验证日志/`evidence.json` 中记录被验证 worktree 指纹（#169 已有 manifest worktreeDiffHash）；提供 `check_evidence_fresh.py --worktree ... --snapshot ...` 比较「证据记录的指纹/开始时间 > 最新源码 mtime」，并在 Gate B 送审前强制运行；自审 snapshot capture 时把最新验证指纹带上。若证据过期，明确列出需重跑的最短命令集合。  
**验收：** 在修改一个源文件但未重跑时，检查 exit 非0并指出过期证据；在重跑全量/定向通过后 exit0；不会把只改了被忽略的 LocalArtifacts 误判为源代码过期。  
**落点：** `Tools/CodeReview/` 新检查器；`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`、`docs/agents/workflows/Bliss.ServerValidationWorkflow.md` 的送审前检查。  
**状态（2026-12-26）：** 未实施。

### 6. 中：GitHub 网络超时要有一次性的已知降级路径，不耗在 DNS/curl 排障

**证据：** 12-25 16:56 与 23:56 两次 `git push` 遇到 GitHub 443 连接超时；主会话分别做了 IPv4/IPv6/curl/DNS 探测（多次 10–75 秒等待），随后用户说「我手动push了，最近 agent 取 push 代码几乎无法成功」。两次最终均由用户手动 push，#52、#167 交付因此受阻。  
**建议：** 在环境预检加一个 1 次 `git ls-remote`/`gh api` 的连通性记录；首次 push 失败或探测超时（≥20s）后最多重试 1 次，仍失败即停止 DNS/curl 深挖，输出可复制的 commit/branch/命令请用户手动 push，并把「等人工 push」作为一项显式状态，验证已完成但不宣称已推送。  
**验收：** 注入一次 443 超时后，runner 在一次重试内停止并给出明确的人工 push 指令（不延伸到多轮网络诊断）；手动 push 后脚本能核对 remote SHA 并继续。  
**落点：** `docs/agents/workflows/Bliss.EnvironmentPreflight.md`、`Bliss.CommitProtocol.md`、`Tools/` 的提交/推送 helper。  
**状态（2026-12-26）：** 未实施。

## 旧候选复现（不新建重复条目）

- **ENV-2026-12-25-02（Gate B PASS 机械前置）仍是最关键旧项**：本轮 #51 又出现「自主 R6 全绿、check-local 全绿、snapshot 全绿，但没有送 Gate B 就提交」，用户提问才补送。新的 #2 只是补上「请求发送失败」的可机械检查面，不代替「提交前必须 Gate B PASS」的检查。
- **ENV-2026-12-13-04（审批密度过高）在此放大**：46 次 `ask_user_question` → 12.28 小时等待；在保留设计门的前提下，#3 的预算预授权是局部改法。
- **ENV-2026-12-24-01（worktree 运行隔离/固定 cwd）**：本轮仍每个票手建 worktree、复制 3.7GB 的 Unity/Library、创建 `.review-git` 软链；这是 #2 的证据之一，但长期方案仍是该旧候选。
- **ENV-2026-12-25-04（测试文件 800 行预警）**：本轮最终测试文件 210 行，无新证据，不等于已实施。

## 次级观察

- 同一个会话跨 41h、6 次 compaction，后半段频繁依赖摘要（#169 的摘要、#33 的续接）和 reviewer 复核；目前没看到由 compaction 直接导致的错误，但「每票结束生成交接并在新会话续接」值得作为下一次试验，而不是本轮新增高优候选。
- 本轮 `review_log` 的自审轮次（#169 4 轮、#33 3 轮，另有 #168 5 轮）主要发现是窄断言/证据缺口，不是架构失败；Gate B reviewer 在 #33 只留下 4 条 non-blocking（已汇总 #178），说明自主双轴+Gate B 有效，但审查轮次要绑定「写回后立即重跑」与预算预授权，才能减少等用户和重跑成本。

> 本文为复盘记录；以上候选均未实施，不构成实施授权。
