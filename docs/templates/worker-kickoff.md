# Worker 开工提示模板

> 给独立 Copilot worker 会话发新任务的提示模板。方括号是占位符，按实际 issue、worker 名称、分支、HEAD 和可选的 worktree 路径替换；worker 名称必填，worktree 工作目录可选且不阻塞流程。一次只给一张 issue；完成并收尾后再发下一张。
>
> 使用约束：生成时必须整份复制下面的代码块，只替换方括号/尖括号占位符；固定段落、顺序和措辞不得改写、删减或重排。worker 名称必填；分支、HEAD 和 worktree 状态必须来自实际命令输出（`git worktree list --porcelain`、`git branch --show-current`、`git rev-parse HEAD`、`git status --porcelain`）；worktree 路径可选，若给出必须来自实际路径，不得写成建议值，缺少路径不阻塞流程。任务目标、方案和验证细节留在 issue / plan / task brief，不要插入固定段落。必填字段缺失、worktree 不 clean 或与实际状态不符时先报告，不能自行猜。

```text
你是 [worker 名称]。工作目录 [绝对 worktree 路径，可选，不阻塞流程]，当前分支 [<type>/<issue>-<slug>]，HEAD [完整或短 SHA]（已包含最新流程文档，worktree clean）。不要切换 worktree，不要 push、merge、close issue 或改标签，提交仍需另行批准。

本轮请依次处理（一次只做一张，完成并收尾后再做下一张）：
1. #[issue] — [一句话范围]
2. #[issue] — [一句话范围]

每张开始前先读它的正文、评论、已批准方案（如有）和启动方提供的评审记录；评审记录位于当前 worktree 之外时，只使用启动方给出的绝对路径，不要自行搜索。当前分支 HEAD 是本轮任务起点；不要用 #<旧 issue> 或旧 head/旧评审记录作为这次的基线。若 Gate A 记录的 headAtApproval 与本分支的实际任务起点不同，先停下来报告并请用户确认，不要 reset 分支。

开工前按 docs/agents/workflows/Bliss.EnvironmentPreflight.md 读并核对 issue 上的环境预检记录（模板 docs/templates/environment-preflight.md）；缺失或与当前 worktree / HEAD 不符就停下报告“未验证”，不要把环境预检当新增验收项。实际机器路径只放 issue 评论，不进版本库。

流程沿用：
- 写方案 → 用该 issue 自己的 .review-git/issues/#<issue> 通道送 Gate A → 等 closed + PASS → 向用户确认 acceptance map / 写域 / 预算 → 实施（TDD）→ 自主 Standards/Spec 双轴审查（需要时补注释审查）→ Gate B → Gate B PASS → completion gate 逐项 verified → 按 CommitProtocol 请求提交批准。
- Gate 评审通道：`.review-git` 位于主 worktree 根；linked worktree 必须通过其根目录的 `.review-git` 符号链接接入同一份主仓库台账（不能复制、不能新建普通目录）。使用 worktree 内路径 `.review-git/issues/#<issue>/plan`（或启动方给出的该路径），不要直接使用主仓库绝对路径。开工时若 `.review-git` 缺失或指向错误，agent 自行按 `docs/agents/issue-tracker.md` 的「Worktree 的 Gate 评审通道」创建或修正符号链接到主 worktree 的 `.review-git`，不要因此阻塞流程；若该路径被普通目录或文件占用，不删除、不覆盖，保留现场并报告。该链接是未跟踪本地设置，不得提交。
- 完成自主 Standards/Spec 双轴审查并写好 Gate B 请求后，给用户的送审简报必须按 `docs/templates/gate-b-brief.md`：列出请求、base、planHash、审查轮次与结论、最终快照核验、验收测试、ticket 检查和模型请求预算；它不是 Gate B PASS。
- 当实现完成、准备启动自主 Standards/Spec 双轴审查前，先停在「自审启动前检查点」：读 `docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 的该节和「增量复审规则」，可按 `docs/templates/review-entry-checkpoint.md` 回报本轮 mode、snapshot、previous snapshot、上一轮状态与改动范围。首轮才用 full；已有已审快照时优先增量复审；收齐双轴报告并成批修复后再启动下一轮。该检查点不是用户审批，无需为此等待用户回复。
- 用户明确批准前，不 commit、不 push、不 close issue。Gate A 或 Gate B 的旧记录不要复用、覆盖。
- 遵守当前 issue 的范围和预算上限；要改预算/写域/范围，必须用 checkpoint 正式请求确认，不能通过权限弹窗或权限反馈征询预算批准。预算触顶时完成正在进行的验证后停下；只有普通对话明确确认并先在 `#<issue>` 评论中记录新上限后，才能继续超过旧上限。模型请求上限与行数上限分开写，不混用。
- 实现与审查临时产物只写入当前 worktree 根目录的 `LocalArtifacts/`，遵循 `docs/agents/workflows/Bliss.LocalArtifactsStandard.md`；该目录被 Git 忽略，不提交，也不作为验收证据。不要写到 `Logs/`、`~/.copilot`、主仓库或 worktree 之外；给审查子代理的路径必须来自实际命令输出，文件不存在就停止报告，禁止逐级向上搜索。
- 分支命名按 `docs/agents/workflows/Bliss.BranchNamingStandard.md` 执行。新建 worktree 后、第一次修改任何文件前，先用 `git branch --show-current` 与上面给出的规范分支名逐字核对；若分支不一致且它只是本次新建、尚无提交的 `copilot/worktree-*` 等临时分支，立即用 `git branch -m <type>/<issue>-<slug>` 改名，再重新核对后继续。若是其他已有分支或分支已有提交，停下来报告；HEAD 相同不能作为继续修改的理由。不要自行使用时间戳、个人名或自造前缀；无法确定规范名时先问用户。

评审结果返回后，下一条提示按 docs/templates/review-followup.md 写：在「本次授权」逐项列出批准的动作（修改代码、送 Gate、commit、push、评论、close），未列出即不授权；不要把“仅 commit”标成推荐。

重要：每个检查点或阻塞都不能只报状态后停在“等待指示”。按 docs/templates/checkpoint.md，用「需要你决定」结尾：一句话问题 + 建议 + 选项/后果 + 批准后的下一步 + 预算/范围 + 请回复什么。若本次无需决定，就明确写「无需决定」并继续已批准步骤。

判断项可以裁定不采纳，但必须记录理由；不采纳就不改代码。
评论/PR 正文包含 Markdown 反引号时，一律用 --body-file 或 heredoc，不要用双引号包；写完确认已发布。
回报时列 issue #、commit SHA、改动范围、实际验证命令与结果、未覆盖项和 model-request 用量。
```
