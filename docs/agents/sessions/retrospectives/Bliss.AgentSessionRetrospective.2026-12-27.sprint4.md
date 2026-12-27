# Sprint 4 会话复盘：四张平台票与 #27 收口（2026-12-27）

> 范围：2026-12-27 12:23:20 至 20:51:31（Asia/Shanghai），#48 → #98 → #181 → #99，以及随后的 #27 Sprint 4 收口。00:29–00:55 的 Sprint 4 规划评估与 `b81f81b` 规划提交不在本轮实施统计内。  
> 依据：当前 DSH 主会话 `session-0593c4c3-657f-480d-8972-dd9f85615130` 的 `session.v4.jsonl.zstd`（事件时间戳、`tool/call` / `tool/result` / 用户消息）、18 次 `gh run list --workflow sprint-4-server-platform.yml` 结果、#48/#98/#181/#99/#27 的 issue/completion 评论、`git log` 与 `.review-git/issues/*` 的 Gate 状态。自主双轴 `LocalArtifacts/code-review` 位于各 worktree 内，随合并后的 worktree 删除而不可读；本轮 review 轮次/发现数取自各票 completion 评论，这也是候选 5 的证据。  
> 以下是候选改进，不构成实施授权。旧候选中仍有未实施的，只在「旧候选复现」指出，不重复建条目。

## 事实与证据

- **交付**：#48/#98/#181/#99 全部验证关闭（各 5/5 AC），最终功能集成 commit `a2c91df`；#27 Sprint 4 收口文档 `5f90472` 与 `Status: done`/关闭文档 `83a8e2d`；#27 于 20:51:31 关闭。后台 `check-acceptance-checkboxes.sh 27` 4/4、issue 8/8 复选框；check-local 29/144/268/53。
- **墙钟与交互**：实现窗口 **8 小时 28 分**；33 条用户消息（首条启动，后续 32 条为批准/确认或少量补充要求）；`ask_user_question` **0** 次，`approval/asked` 1 次。工具调用 **651** 次：bash 582、wait_agent 28、subagent 20、todo_write 6、job_output 4、apply_patch 4、job_kill 3、skill 2、web_search 1、list_agents 1。
- **提交/运行**：`git log` 显示 22 个提交（16 个功能/修复 + 4 个 merge + 2 个 #27 收口 docs）；`sprint-4-server-platform.yml` 共 **18 次** push run（13 success / 5 failure：`test/48` 8 次、`test/98` 5 次、`test/181` 3 次、`test/99` 2 次；含 2 次合并前 Windows 确认 run）。34 次 tool call 含 `git push`；15 条 tool result 含 GitHub 连接 `fatal`/超时；54 条 bash 命令含 `sleep` 轮询。
- **审查成本**：Gate A 共 **9 轮**，其中 **5 轮 CONDITIONAL**（#48 R1–R3、#98 R1、#181 R1），最终分数 87/88/87/88；Gate B 4 轮全部 R1 PASS（87/87/88/89）。自主双轴 **10 轮**、44 条 stable findings（2 substantive / 42 suggestion）；Gate B non-blocking 共 **20 条**，汇总为 #183–#186；无未决 P0。
- **平台差异**：18 次 run 的 5 次失败为 #48 4 次、#98 1 次（#48 为 Windows 兼容性迭代；#98 是新增自测的路径分隔符断言）。#181/#99 的 Ubuntu run 均成功（各 3/2 次），但共享代码变更仍需 **2 次人工批准的 Windows 确认 run**（`52104497720`、`52108279965`）。#181 的 R1 Spec substantive 是 `mock.patch.object(runner.os, "killpg")` 缺 `create=True`，Ubuntu 不会触发，若不修会在 #48/#98 Windows job 的 Sprint-4 自测 step 失败。
- **检查脚本**：#27 收口时 `check-acceptance-checkboxes.sh 27` 因 PRD 模板标题 `## Acceptance（Epic 级）` 不被识别而返回 exit 2；`83a8e2d` 扩展了正则。之后只做了手工正/负例与 #51 回归验证，尚未给脚本留下自动测试。
- **记录留痕**：四票的自主双轴 `review-log.json`、`review-summary.md`、raw reports 均在 worktree 的 `LocalArtifacts/code-review/`，worktree 删除后无法再审计；本次复盘只能依赖 issue completion 评论与 `.review-git` Gate 状态。

## 候选改进（按优先级）

### 1. 中高：共享 Python 自测的 Windows 确认自动化，避免跨平台回归靠自审或人工补跑

**证据：** #181 Spec R1 的 substantive 是 F-3 测试缺 `create=True` 的 `os.killpg` patch：Windows 无此属性，Ubuntu run 52097492959 的 32/21 自测全绿，但合并后会让 #48/#98 Windows job 的 Sprint-4 自测 step 直接失败。#98 首个 Windows run（52080660981）也因新增自测断言 `self-tests\\...` 与 `/` 差异而失败；#48 期间已有自测 POSIX 假设需 skip 的修复。因为 #181/#99 分支只跑各自平台 job，最终分别由用户批准额外运行 `52104497720` 与 `52108279965` 才确认 Windows 自测；这两次是手工例外，不是流程保障。  
**建议：** 为平台票的 feature branch push 增加一个**仅跑两套 Python 自测的 Windows test-only job**（不产 evidence、不上传验收 artifact、不作为合并门禁），或在现有 Windows job 上增加 test-only dispatch；仅在共享测试/harness 文件变更时触发。若新增 job 成本不被接受，至少把「共享测试属性 patch 必须 `create=True` 或按平台 skip」写成 `check_test_hygiene.py` 的确定性规则。  
**验收：** 把 #181 的 `killpg` 用例还原（去掉 `create=True`）时 Windows 自测 job 必须失败；当前 head 的 Sprint-4/ServerE2E 自测在 Windows 通过（含 2 个 POSIX skip）；Ubuntu E2E job 与 #48/#98 的验收 job 触发/artifact 不变；不接 pull_request/main。  
**落点：** `.github/workflows/sprint-4-server-platform.yml`（test-only job 或步骤）、`Tools/ProjectChecks/check_test_hygiene.py`（备选规则）、`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`、`docs/agents/workflows/Bliss.TestAndBenchmarkConventions.md`。  
**状态（2026-12-27）：** 未实施。

### 2. 中高：Python 自测的期望收集数/skip 单一来源，并在 workflow 中机械断言

**证据：** Sprint-4 自测总数随票从 25 增至 32、再增至 35；文档中的期望值曾停留在 25（#181 R1 Spec 的 F-006 修复同时要求把 #98 文档计数 25→32；#99 又同步 32→35）。#98 Gate B non-blocking 4 明确指出 workflow 自测只查退出码、不校验 `Ran 25 tests`/`Ran 21 tests`，「测试被少收集时会静默绿灯」；#99 Gate A non-blocking 1 指出 `unittest` 退出码不反映 skip，completion 评论才人工记录 `skipped=0`。当前 workflow 的两个自测 step 仍只是 `python -m unittest discover` 后检查退出码。  
**建议：** 把期望 `(总测试数, skipped)` 放进一个 checked-in 单一来源（按 suite × platform，例如 Sprint-4 自测在 Windows/Ubuntu 均 35/0；ServerE2E 在 Windows 21/2、Ubuntu 21/0），由一个小 helper 运行 `unittest discover` 并解析 `Ran N tests` / `OK (skipped=K)`、断言一致；workflow 改调 helper，文档计数由同一来源校验或不再手写。  
**验收：** 删去一个测试或新增一个 Windows skip 时 helper 非零退出；当前 Windows/Ubuntu 的 35/0、21/0、35/0、21/2 全部通过；文档计数过期时检查失败。  
**落点：** `SpintTest/server-platform/Sprint-4/` 的 helper + 期望清单，`.github/workflows/sprint-4-server-platform.yml` 自测 step，相关 docs 的计数说明，`Tools/CodeReview/check-local.sh`（如接入门禁）。  
**状态（2026-12-27）：** 未实施。

### 3. 中高：给收口检查脚本补可执行自测并接入 check-local

**证据：** `check-acceptance-checkboxes.sh 27` 在 #27 收口时返回 exit 2（找不到 `## Acceptance criteria`/`## 验收标准`），因为 PRD 模板使用 `## Acceptance（Epic 级）`。`83a8e2d` 已扩展标题正则并手工验证（PRD 4/4、负例 3/4、#51 5/5），但仍没有测试文件；`check-local.sh` 运行 `Tools/ProjectChecks/tests`，不覆盖这个脚本。  
**建议：** 为脚本增加 `--body-file` 测试夹具，覆盖三种标题（`Acceptance criteria`、`验收标准`、`Acceptance（Epic 级）`）、全勾/部分勾/无标题的 0/1/2 退出码；把测试接入 `check-local.sh`（以及任何工具自检入口），并在 issue-tracker 的 completion gate 说明 PRD Epic 也支持。  
**验收：** 删掉 Epic 标题支持会让测试失败；当前 #27 PRD 4/4、#51 5/5、未勾选 3/4 exit 1、缺标题 exit 2。  
**落点：** `Tools/ProjectChecks/tests/` 或 `scripts/` 的新测试、`Tools/CodeReview/check-local.sh`、`docs/agents/issue-tracker.md`、`scripts/check-acceptance-checkboxes.sh` 头注释。  
**状态（2026-12-27）：** 部分（`83a8e2d` 已加 `Acceptance（Epic 级）` 支持；自动测试未加）。

### 4. 中高：平台工作流 ticket 的开工清单与 YAML 触发矩阵校验

**证据：** Gate A 9 轮中 5 轮 CONDITIONAL，主要内容是平台验证设计：  
- #98 R1：新 job 漏列 `SpintTest/server-platform/Sprint-4` 自测；旧 #48 job 与新 job 的 `workflow_dispatch` 触发重叠；Windows 清理证据不足。  
- #181 R1：acceptance map 缺完整的生命周期/所有权矩阵（尽管事件时序矩阵模板已存在）；job 的 ref 子句未限定 `push`，`workflow_dispatch` 的跨平台/跨 ref 触发归属不清。  
- #48 R1–R3：迁移冲突、fatal/benchmark manifest、N/A 唯一规则、换行与 stop 阈值等逐轮补充。  
- 触发口径漂移：PRD 多处以「仅 workflow_dispatch、不接 push」描述 Sprint 4，实际四票均经用户逐票批准 feature branch push 临时触发；直到 #27 收口才在 PRD 记录例外。  
**建议：** (a) 在 acceptance map / ticket 模板增加平台工作流开工清单：event × ref × platform → job 的触发矩阵、每平台唯一 dispatch owner、自测命令与期望、失败/清理/新鲜度证据、跨平台确认、生命周期矩阵或「不适用」所依赖的既有契约；(b) 给 workflow 加一个小型 YAML 自检：每个 `push.branches` 必须被某 job 的 `push && ref` 条件接收，任何 `github.ref` 条件必须带 `event_name == 'push'`，`inputs.platform` 的每个取值至多对应一个 dispatch job；在 check-local 运行，并让 PRD 触发描述随批准例外更新。  
**验收：** 用清单重放 #98 R1/#181 R1 的 plan 能列出上述全部 blocking；把当前 workflow 的任一 ref 子句去掉 `push` 守卫、或加入重复 dispatch owner 时 lint 非零；当前 matrix 的 windows→#98、ubuntu→#99、#48/#181 push-only 通过。  
**落点：** `docs/agents/issue-tracker.md` / acceptance map 模板、`docs/agents/workflows/Bliss.ServerValidationWorkflow.md`、新 `Tools/ProjectChecks/check_workflow_triggers.py`（或等价脚本）、`Tools/CodeReview/check-local.sh`。  
**状态（2026-12-27）：** 未实施。

### 5. 中：把自主双轴 review log 持久化到 worktree 外，保证合并后可审计

**证据：** 四票的 `LocalArtifacts/code-review/review-log.json`、`review-summary.md`、raw reports 位于各自 worktree；合并后 worktree 删除，本轮复盘无法读取（只能引用 completion 评论中的「15/10/11/8 findings」等汇总）。Gate A/B 状态保存在共享 `.review-git/issues/*`，但自主双轴的边际收益/stop gate/原始发现记录丢失，影响后续审计与复盘。  
**建议：** 让 `review_log.py` 默认或可选择把产物写入共享路径（如 `.review-git/issues/<n>/self-review/` 或主仓库 `LocalArtifacts/...` 的持久根），并在 worktree 删除前自动复制/校验；更新 review workflow 的收尾步骤。  
**验收：** 删除 worktree 后，#48/#98/#181/#99 的 review log/summary/raw reports 仍可读且 `review_log.py verify` 通过；这些文件不入 Git；Gate A/B 路径不变。  
**落点：** `Tools/CodeReview/review_log.py`（默认/输出目录）、`docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md`、worktree 清理/合并步骤。  
**状态（2026-12-27）：** 未实施。

## 旧候选复现（不新建重复条目）

- **ENV-2026-12-13-04（审批密度过高，部分）/ ENV-2026-12-26-03（预算预授权，未实施）**：Sprint 4 实施窗口内 33 条用户消息、32 条后续批准/确认（多为单字「批准」），651 次工具调用，22 个提交、18 次 workflow run；审批主要贯穿每个 commit/push/merge/close 及 stop gate。用户政策未变，预授权仍是可评估的减负点。
- **ENV-2026-12-26-06（GitHub 网络超时降级，未实施）**：本轮 34 次含 `git push` 的 tool call、15 条含连接 `fatal`/超时的 tool result；出现 HTTP/2 framing、SSL/Recv 超时，重试和连通性探测仍重复发生。
- **ENV-2026-12-24-01（worktree 运行隔离/cwd，未实施）**：新 worktree 仍缺 `Unity/Library`、需手工建 `.review-git` 软链；#98 的 `check-local.sh` 因无 Unity.Mathematics 缓存失败，`#181`/`#99` 提前软链主 checkout 缓存。该候选下的环境初始化摩擦仍在。
- 其余旧候选本轮未观察到新的复发证据；Gate B 顺序、Gate 提交路径与事件时序矩阵均未出现新的流程事故。

## 次级观察

- 18 次 workflow run 的 5 次失败集中在 #48 的 Windows 环境/产品适配与 #98 的一次自测路径断言；其余为真实平台发现，不把这些失败本身再列为流程候选。
- Gate B 四票均 R1 PASS，自主双轴 10 轮找到 2 条 substantive（#48 配置透传、#181 `killpg` Windows 兼容）；现有「自审 + Gate A/B + 用户批准」在正确性上没有出现漏网 P0。20 条 non-blocking 已进 #183–#186，未阻塞关闭。
- 会话日志有 1 次 `compaction`；本次未观察到由压缩直接导致的错误；但 review log 随 worktree 删除使后续只能依赖摘要/评论，进一步支持候选 5。
- 两个平台（Windows/Ubuntu）验收证据都以 Server runner 为准，不是桌面环境；`workflow_dispatch` 在 workflow 未进默认分支时未实跑，只有静态核对，这是已接受的边界，不是新候选。

> 本文为复盘记录；以上候选均不构成实施授权。
