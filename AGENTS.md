# Instructions for AI Agents

## 新会话启动

新 chat session 或恢复上下文后，先按 `docs/agents/workflows/Bliss.AgentSessionStartup.md` 确认仓库根目录、工作区和任务范围；恢复压缩后的上下文时按该文档的「恢复会话的最小读取集」只读必需项。服务器构建与测试见 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md`；Unity 编译、控制台、测试与 Player 构建见 `docs/agents/workflows/Bliss.UnityClientWorkflow.md`。

## 仓库结构
### 1. Unity 目录
 - 用途: Unity客户端工程
 - 测试共享夹具: `Assets/Scripts/PlayModeTests/Support/`；放置规则见 `docs/agents/workflows/Bliss.TestAndBenchmarkConventions.md`。

### 2. Server 目录
 - 用途: 服务器工程

### 3. Tools 目录 
 - 用途: 日常开发所用的工具

### 4. Bliss.ProjectRule 目录 
 - 用途: Unity/Server 工程的代码规范分析器

### 5. Bliss.UnitTest 目录
 - 用途: Unity/Server 工程的单元测试工程
 - 服务端端到端测试（Server E2E）入口: `Bliss.UnitTest/Bliss.ServerE2ETest/run.py`

### 6. BlissBenchMark 目录
 - 用途: Unity/Server 工程的性能测试工程

### 7. Bin 目录
- 用途: Server工程的编译输出目录

### 8. ServerRes 目录
- 用途: Server工程的资源目录

### 9. Logs 目录
- 内容: 服务器日志

### 10. FileServer 目录
- 内容: 客户端资源的文件服务器

### 11. Doc 目录
- 内容: 项目文档

### 12. SpintTest 目录
- 内容: 真实服务器联调编排；`real-server-login/Sprint-1/` 的测试与探针位置见 `docs/agents/workflows/Bliss.TestAndBenchmarkConventions.md`。

### 13. LocalArtifacts 目录
- 内容: 本 worktree 的本地实现与审查临时产物（如审查快照、review log），由 Git 忽略，不提交，也不作为验收证据。
- 规范: [Bliss.LocalArtifactsStandard.md](docs/agents/workflows/Bliss.LocalArtifactsStandard.md)。

## 共享编码规范

Unity 与 Server 的新增、修改及审查代码统一遵循仓库根目录 `CODING_STANDARDS.md`，包括命名例外、注释、容器字段以及 Entity、System 与回调约定。该文档是两端共用规则的唯一来源；本文件只保留仓库导航和 Agent 工作流。测试与基准另遵守 `docs/agents/workflows/Bliss.TestAndBenchmarkConventions.md` 的夹具入口、等待与超时、基准边界约定。

分支命名和清理遵循 [`Bliss.BranchNamingStandard.md`](docs/agents/workflows/Bliss.BranchNamingStandard.md)。DSH 和 Copilot 不得自行使用时间戳、个人名或工具自动生成的临时名作为最终分支名。

仓库工具产生的本地临时产物统一放在当前 worktree 的 `LocalArtifacts/`，遵循 [`Bliss.LocalArtifactsStandard.md`](docs/agents/workflows/Bliss.LocalArtifactsStandard.md)；不得默认写到 worktree 外。

## 提交工作流

完成代码修改后，向用户展示变更及拟创建 commit 的 Summary 和 Description，并征求审查与提交批准。只有获得用户明确同意后才创建 commit，否则保持修改未提交。若用户指定了 issue，拟定提交信息和创建 commit 前都要检查是否正确引用该 issue。

涉及 issue 的交付、提交批准请求或完成声明，先按 `docs/agents/issue-tracker.md#completion-gate` 逐项核对验收与证据，并把原 issue 的 `## Acceptance criteria` 复选框按 verified 结果回写（只勾已验证项，未验证保持为空）；部分交付须列明缺口，提交批准不等于 issue 验收或关闭批准。

跨代理的 issue 标题/正文模板、commit message 与提交批准格式见 `docs/agents/workflows/Bliss.CommitProtocol.md`。

# 每次做出决定时请务必检查代码是否符合上述规范，确保代码的可读性和维护性,执行完毕后再次检测查代码是否符合上述规范
# 做Plane时显示将要提交或修改的代码

## Agent skills

### 会话复盘与后续工作

会话产物统一放在 `docs/agents/sessions/`（复盘 / 工作内容总结 / 交接，见该目录 `README.md`）。继续会话复盘提出的开发环境改进时，先阅读 `docs/agents/sessions/retrospectives/` 下对应日期的复盘；其中区分已完成工作、候选改进和后续验收条件。环境改进进度总表见 `docs/agents/sessions/retrospectives/STATUS.md`（由 `Tools/Retro/retro_status.py --write` 生成，不手工编辑）。

### 工作区代码审查

审查未提交的项目改动时，按 `docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md` 固定基点、选择补丁范围并验证审查前后的补丁一致性。该项目内流程补充外部审查技能，不要求修改用户目录或第三方技能。实现 agent 的自主双轴审查可以使用两个只读并行审查子代理，不需要为单上下文逐票申请例外；单上下文要求仅适用于外部审查（外部审查可用时），外部审查不可用时不阻断自主审查交付。

## 技能触发与排错

用户输入 `/技能名`、`/skill:技能名` 或技能的必要依赖加载失败时，按 `docs/agents/workflows/Bliss.AgentSkillTroubleshooting.md` 调用加载工具并处理结果。工具未识别时暂停原任务，继续查找定义与依赖；完成排查后再决定继续、请求批准或报告阻碍。

### Issue tracker

Issues and specs are tracked in this repository's GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

Use `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, and `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Use the single-context layout: root `GLOSSARY.md` and `docs/adr/`（索引见 `docs/adr/README.md`）。See `docs/agents/domain.md`.

## 大任务工作流（模板 + 切片 + 门禁）

grill 后判断任务规模，以及规划、拆票或实施大任务时，按 [大任务工作流](docs/agents/large-task-workflow.md)执行模板、切片、Sprint 和门禁要求。

并发／生命周期类切片开工前，须按 [issue-tracker](docs/agents/issue-tracker.md#pre-work-acceptance-map) 在 acceptance map 中写 [事件时序矩阵](docs/templates/event-timing-matrix.md)；未写不得进入实现或通过 DoR。
