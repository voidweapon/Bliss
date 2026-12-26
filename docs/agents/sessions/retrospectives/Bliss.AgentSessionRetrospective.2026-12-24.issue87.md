# #87 会话复盘：实现实体树访问约束分析器与环境改进（2026-12-24）

> 范围：Copilot 实现 issue #87 的完整会话（Gate A/B、R1–R25 自主复审、R17 中断事件）及接管后的续审。11:35:51 主会话派发 R17 Standards / R17 Spec 两个只读 `code-review` 子代理；11:36:12 用户拒绝 R17 Spec 在 `/Users/voidweapon` 的 glob 权限；11:38:17 主会话被 abort。
> 依据：Copilot 会话 `da6834e8-5834-4330-b9a6-57ec8bea0a84` 的 `events.jsonl`（时间为 UTC，本地 +8）、`workspace.yaml`、worktree 的 `LocalArtifacts/code-review/review-log.json`、`.review-git/issues/#87/implementation/state.json` 和 `~/.copilot/logs/process-1798080659729-77553.log`。
> 以下是候选改进，不构成实施授权。

## 事实与证据

- Copilot 主会话的 `workspace.yaml` 记录 `cwd: /Users/voidweapon/GameDevelop/Unity/Bliss`、分支 `develop_issue_32`（主仓库）；实现 worktree 是 `/Users/voidweapon/GameDevelop/Unity/Bliss.worktrees/copilot-worktree-2026-12-23T15-37-11-f0b7`。主会话与子代理没有绑定到实现 worktree 的 cwd。
- 11:35:51，派发 R17 的 `task` prompt 给出的是 `LocalArtifacts/code-review/r17-incremental.diff`、`Bliss.ProjectRule/...` 等相对实现 worktree 的路径，没有 worktree 前缀。子代理继承主会话 cwd 后，11:35:59 的 `view` 把路径解析到主仓库并报 `Path does not exist`。
- 11:36:01，R17 Spec 子代理（`agentDisplayName: R17 Spec`，`agentId: 2e44d35d-5c35-45ea-83d4-e274ac0656df`）发出 `glob {"pattern":"**/r17-incremental.diff","paths":"/Users/voidweapon"}`，同一批还有 `glob {"pattern":"**/snapshot-r24/patch.diff","paths":"/Users/voidweapon"}`。权限引擎日志记录 `Read-only directory candidate is too broad or sensitive: /Users/voidweapon`。此时它已读过 review.md，但增量 diff 与快照的路径不存在。
- 11:36:12.407，用户拒绝第一个请求（`denied-interactively-by-user`，requestId `0f53472b-fc60-4bcf-bc07-a3197dace19e`），同批第二个被标 `cancelled`。11:36:12.432，R17 Spec 变为 `subagent.failed`："The user rejected a tool call this agent made, so it stopped without a response."（`response_length: 0`、`totalToolCalls: 8`）。
- 11:36:12 后主会话继续做了约两分钟只读调查（`git log`、`git fsck` 等），没有向用户输出任何 `assistant.message` 文本。11:38:17.438，R17 Standards 子代理完成并返回 "No significant issues found in the reviewed changes."；11:38:17.473，主会话收到 `abort {reason:"user_initiated"}`，日志到此结束。最后一条主会话可见文本是 11:18:58。
- `review-log.json` 中 R17 仍是 `status: "active"`，`completed_at: null`，`reports: []`、`occurrences: []`、`interruption_reason: null`；DSH Gate B 的 `state.json` 仍是 round 7 / `reviewed` / `CONDITIONAL` / 76，没有新的待审 request。
- 已有 [工作区代码审查流程](../../workflows/Bliss.WorktreeCodeReviewWorkflow.md) 写明「审查子代理只接收当前 worktree 内的实际路径；路径不存在时停止并报告，不得逐级向上搜索」。规则已经存在，但这次仍发生了越级 glob，说明它只靠 prompt 约束并不可靠。

## 候选改进（按优先级）

### 1. 高：按 worktree 给 agent 隔离运行环境，并把 cwd 固定在 worktree

**证据：** 本次主会话与子代理的 cwd 是主仓库，而 prompt 的路径相对实现 worktree；子代理随后 `glob /Users/voidweapon`。这正是「worktree 隔离了代码，却没有隔离进程文件系统与 cwd」的缺口：worktree 不是沙箱，权限提示只是事后拦截。

**建议：** 每个任务（或至少每个实现会话）使用独立 worktree 加一个受限运行环境（Docker、VM 或等价的桌面沙箱）：只把该 worktree 挂载为工作区并把进程 `cwd` 设为其根；`$HOME` 使用一次性空目录；不挂载宿主 `/Users/voidweapon`、主仓库、其他 worktree、`.copilot` 会话状态或用户凭证。需要共享的 `.review-git` 快照和评审输入按只读、精确路径挂载。若暂时不能用容器，最小兜底是把子代理 cwd 显式设为 worktree，并在 prompt 中传 worktree 绝对路径；同时禁止把用户目录作为搜索根。

**验收：** 在一个全新的独立 worktree 容器中重放 R17：子代理用相对路径能直接读到 `LocalArtifacts/code-review/r17-incremental.diff` / `snapshot-r24`；进程 `git rev-parse --show-toplevel` 与 `pwd` 都是该 worktree；对 `/Users/voidweapon` 的 glob 因路径不存在而失败，不产生宿主机权限请求，也不能读其他 worktree 或其他会话产物。宿主机上仍可验证主仓库 worktree 状态不受影响。

**落点：** [Bliss.AgentSessionStartup.md](../../workflows/Bliss.AgentSessionStartup.md) 的「定位仓库与工作区」以及 agent 编排器的启动/挂载配置（先写入启动流程，再由编排器实际执行）。

**状态（2026-12-24）：** 未实施。

### 2. 高：子代理的权限拒绝必须可见、可恢复，并给审查轮次收尾

**证据：** 11:36:12 拒绝后 R17 Spec 直接 `subagent.failed` 且 `response_length: 0`；R17 Standards 正常完成但结果没有登记；11:38:17 主会话 `abort {reason:"user_initiated"}`，没有面向用户的消息，R17 仍 `active` 且 `reports: []`。此后没有 Gate B request。容器边界不能消除所有用户拒绝，不能依赖「拒绝即终止整个流程」。

**建议：** 把子代理的工具拒绝当作可恢复的 `blocked` 结果：子代理返回结构化的拒绝原因；主会话必须输出可见说明并给出继续选项（换路径、缩小范围或重新规划）；不得把拒绝升级成主会话静默 abort。中断时用现有 `review_log.py interrupt-round --reason` 记录，至少不能把没有报告的轮次留在 `active`。

**验收：** 重放「用户拒绝子代理一次工具调用」：子代理返回带拒绝原因的结构化结果，主会话继续且出现可见提示；`review-log.json` 的 R17 不再是 `active`（`interrupted_at` / `interruption_reason` 有值）或已按用户选择重新派发；不产生未登记结果的 `completed` 轮次或新 Gate B request。

**落点：** [Bliss.WorktreeCodeReviewWorkflow.md](../../workflows/Bliss.WorktreeCodeReviewWorkflow.md) 的「每轮时间与原始发现」/「自审启动前检查点」以及 `Tools/CodeReview/review_log.py`；agent runtime 的 subagent 权限拒绝返回值是实际实现点。

**状态（2026-12-24）：** 未实施。

### 3. 高：Gate B request 的 base 从已批准 plan state 自动填充，校验拒绝必须可见

**证据：** 2026-12-23 `16:58:42Z` 和 `16:58:52Z` 两次 Gate B 请求因手写 base 错误被判 `base-invalid`：`state.json` 已写 `status: error`，但 watcher 没有创建评审会话，也没有会话内提示，只能人工读 `state.json` 发现。正确值其实在 Gate A 的 `plan/state.json: headAtApproval`；文档也明确其他前置拒绝仍无会话内提示。本次直到用户问“为什么没有评审会话”才定位。

**建议：** `send-review` / request 写入端从 `plan/state.json` 的 `headAtApproval` 自动填 `base`，并在写文件前用 `git cat-file -t` 校验 commit 存在；watcher 对 `base-invalid` 等前置拒绝也创建提醒或通知（可复用 `limit-reached` 的提醒会话机制），并保留 `lastRejection`。人只应确认批准对象，不应手抄 40 位 hash。

**验收：** 写一个错误 base 的 request：立即看到包含字段名、错误值、正确候选值（来自 state）的反馈；用自动填充路径送审无需手抄 hash 即可一次领取；`base-invalid` 不再静默。

**落点：** review-bridge 文件通道的前置校验/通知，以及 `send-review` 技能里的 request 写入步骤。

**状态（2026-12-24）：** 未实施。

### 4. 高：Gate B 审查会话需要独立可写的构建输出

**证据：** round 8 的 review 指出 Server build 因沙箱拒绝写 `Bin/` 出现 5 个 MSB3021；round 11 PASS 的“未评审”仍包括 Server Debug build、PublishUnityAnalyzer 与 Unity 编译。实现者能跑过 29/29 和 Server build 0 error，但 Gate B 审查者无法独立复跑这些验收命令。

**建议：** 给审查会话每轮独立可写的 artifacts / output 目录（例如 `BaseOutputPath`、`IntermediateOutputPath`、`--artifacts-path`），不要写共享 `Bin/`；把确认可复跑的命令与参数写进审查 prompt。Unity 编译可用性另按环境预检结论决定。

**验收：** Gate B 审查会话能独立执行 Server Debug build / PublishUnityAnalyzer 并得到 0 error；不需要人工在本地补跑后才敢接受结论。

**落点：** review-bridge 的评审沙箱/启动配置、[Bliss.ServerValidationWorkflow.md](../../workflows/Bliss.ServerValidationWorkflow.md)。

**状态（2026-12-24）：** 未实施。

### 5. 中高：送 Gate B 前先建立“等价语法矩阵”

**证据：** Gate B round 8–11 连续发现同一类提交边界：switch 语句与位置模式、接口泛型约束、`?.` 递增、括号递增重复诊断、无属性约束类型误豁免。10 轮 CONDITIONAL（分数 70–78）累计约 30 条 blocking，25 轮自主双轴复审也没能在 Gate B 前覆盖完。根因类别是 Roslyn 语法入口的覆盖矩阵缺失。

**建议：** 在开工验收映射中要求枚举语法等价类（普通成员访问、`?.` 成员绑定、属性模式 + switch、赋值/复合赋值、递增、泛型约束、静态 helper），每类至少一个正例与负例；评审先核对矩阵是否完整，再进入实现/送审。

**验收：** 同类分析器任务在首次 Gate B 前就有逐语法入口的正反例表与对应测试；复盘时可比较同类任务的 Gate B 轮次/blocking 数量是否下降。

**落点：** [ticket 模板](../../../templates/ticket.md) 的验收映射、[Bliss.WorktreeCodeReviewWorkflow.md](../../workflows/Bliss.WorktreeCodeReviewWorkflow.md) 的自审检查清单。

**状态（2026-12-24）：** 未实施。

### 6. 中高：进入 Gate B 前必须把 valid finding 全部裁定，verify 也要强制

**证据：** R9 的 7 条 valid substantive finding（F-016…F-022）到 Gate B PASS 时仍是 `open`；最终 `review-summary.md` 仍为 `Unique valid substantive findings: 24 (fixed 17, accepted 0, deferred 0, open 7)`，而 `review_log.py verify` 每一轮都通过。台账状态与“本轮 0 新增实质”的收敛判断并不可靠。

**建议：** 在 `review_log.py` 增加 Gate B ready 校验：valid substantive finding 必须全部为 `fixed`/`accepted`/`deferred`，存在 `open` 就拒绝写 Gate B request；并提供批量裁定/状态更新入口，让“验证通过”与“无遗留 open”对得上。

**验收：** 在含 1 条 open valid substantive 的临时台账上运行 readiness 校验必然失败；全部裁定后通过；尝试写 Gate B request 时能被此检查拦住。

**落点：** `Tools/CodeReview/review_log.py` 与 [Bliss.WorktreeCodeReviewWorkflow.md](../../workflows/Bliss.WorktreeCodeReviewWorkflow.md) 的 Gate B 送审前检查。

**状态（2026-12-24）：** 未实施。

### 7. 中：行数上限不应迫使测试压成不可读长行

**证据：** 2500 行上限只剩 1 行时，新增回归用例只能压成 200+ 字符的长行和 `i == 9 ? 6 : i > 9 ? i - 1 : i` 的下标映射；round 11 review 把它列为 non-blocking，说明行数审批按“所有新增行”统一计数会牺牲可读性。

**建议：** 行数审批口径区分生产代码与测试夹具，或在批准时提前计入测试所需行数并留出修复余量；不要用可读性换行数。测试可复用 helper/partial，但不得因压缩而隐藏断言语义。

**验收：** 新测试可保持可读格式且仍在批准上限内；审批评论给出的是“生产代码净行 + 测试预算”两个明确数，避免到 2499/2500 才停。

**落点：** issue 行数审批口径、[Bliss.WorktreeCodeReviewWorkflow.md](../../workflows/Bliss.WorktreeCodeReviewWorkflow.md) 及工单 checklist。

**状态（2026-12-24）：** 未实施。

## 待探索（2026-12-24）

- 隔离容器内能否用 Unity 命令行以 `-nographics`（无图形）运行 Unity 测试，尚未验证。需要确认：Editor 安装与 license 在容器内是否可用；`-nographics` / `-batchmode` 下 EditMode、PlayMode 测试哪些能跑、哪些依赖图形设备而不可跑；Unity PackageCache、`Library/` 的只读挂载或首次导入成本；测试日志、退出码与失败证据如何回收。候选 1 的容器方案不能预设「Unity 测试可在容器内运行」，落地前须先完成这项探索；若不可行，需记录回退到宿主机运行 Unity 测试的边界。
