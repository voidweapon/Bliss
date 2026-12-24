# #87 会话复盘：子代理在错误 cwd 下越级搜索用户目录（2026-12-24）

> 范围：Copilot 实现 issue #87 的 R17 增量复审。11:35:51 主会话派发 R17 Standards / R17 Spec 两个只读 `code-review` 子代理；11:36:12 用户拒绝 R17 Spec 在 `/Users/voidweapon` 的 glob 权限；11:38:17 主会话被 abort。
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

## 待探索（2026-12-24）

- 隔离容器内能否用 Unity 命令行以 `-nographics`（无图形）运行 Unity 测试，尚未验证。需要确认：Editor 安装与 license 在容器内是否可用；`-nographics` / `-batchmode` 下 EditMode、PlayMode 测试哪些能跑、哪些依赖图形设备而不可跑；Unity PackageCache、`Library/` 的只读挂载或首次导入成本；测试日志、退出码与失败证据如何回收。候选 1 的容器方案不能预设「Unity 测试可在容器内运行」，落地前须先完成这项探索；若不可行，需记录回退到宿主机运行 Unity 测试的边界。
