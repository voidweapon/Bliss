# Instructions for AI Agents

## 新会话启动

新 chat session 或恢复上下文后，先按 `Doc/Bliss.AgentSessionStartup.md` 确认仓库根目录、工作区和任务范围。服务器构建与测试见 `Doc/Bliss.ServerValidationWorkflow.md`；Unity 编译、控制台、测试与 Player 构建见 `Doc/Bliss.UnityClientWorkflow.md`。

## 仓库结构
### 1. Unity 目录
 - 用途: Unity客户端工程

### 2. Server 目录
 - 用途: 服务器工程

### 3. Tools 目录 
 - 用途: 日常开发所用的工具

### 4. Bliss.ProjectRule 目录 
 - 用途: Unity/Server 工程的代码规范分析器

### 5. Bliss.UnitTest 目录
 - 用途: Unity/Server 工程的单元测试工程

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

## 共享编码规范

Unity 与 Server 的新增、修改及审查代码统一遵循仓库根目录 `CODING_STANDARDS.md`，包括命名例外、注释、容器字段以及 Entity、System 与回调约定。该文档是两端共用规则的唯一来源；本文件只保留仓库导航和 Agent 工作流。

## 提交工作流

完成代码修改后，向用户展示变更及拟创建 commit 的 Summary 和 Description，并征求审查与提交批准。只有获得用户明确同意后才创建 commit，否则保持修改未提交。若用户指定了 issue，拟定提交信息和创建 commit 前都要检查是否正确引用该 issue。

涉及 issue 的交付、提交批准请求或完成声明，先按 `docs/agents/issue-tracker.md#completion-gate` 逐项核对验收与证据；部分交付须列明缺口，提交批准不等于 issue 验收或关闭批准。

# 每次做出决定时请务必检查代码是否符合上述规范，确保代码的可读性和维护性,执行完毕后再次检测查代码是否符合上述规范
# 做Plane时显示将要提交或修改的代码

## Agent skills

### 会话复盘与后续工作

继续会话复盘提出的开发环境改进时，先阅读对应复盘：`Doc/Bliss.AgentSessionRetrospective.2026-11-20.md` 或 `Doc/Bliss.AgentSessionRetrospective.2026-11-27.md`；其中区分已完成工作、候选改进和后续验收条件。

### 工作区代码审查

审查未提交的项目改动时，按 `Doc/Bliss.WorktreeCodeReviewWorkflow.md` 固定基点、选择补丁范围并验证审查前后的补丁一致性。该项目内流程补充外部审查技能，不要求修改用户目录或第三方技能。

## 技能触发与排错

用户输入 `/技能名`、`/skill:技能名` 或技能的必要依赖加载失败时，按 `Doc/Bliss.AgentSkillTroubleshooting.md` 调用加载工具并处理结果。工具未识别时暂停原任务，继续查找定义与依赖；完成排查后再决定继续、请求批准或报告阻碍。

### Issue tracker

Issues and specs are tracked in this repository's GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

Use `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, and `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Use the single-context layout: root `GLOSSARY.md` and `docs/adr/`. See `docs/agents/domain.md`.

## 大任务工作流（模板 + 切片 + 门禁）

### 何时算大任务

grill 之后，满足任一条件即视为大任务：跨 >1 个 Sprint、预计 >5 张 ticket、跨仓库/跨端，或单张 ticket 装不进一个上下文窗口。

### 写 PRD

- 必须使用 `docs/templates/PRD.md`，保存为 `docs/epics/<编号>-<slug>/PRD.md`，并作为 Epic issue 正文。
- `Delivery Plan` 章节不得为空：至少包含切片策略、Sprint 表、依赖、门禁。
- 切片的第一张必须是 tracer bullet（端到端的窄路径），后续按垂直切片加厚。

### 拆 ticket

- 必须使用 `docs/templates/ticket.md`。
- 每张 ticket 的 `Meta` 段必须包含且非空：`Sprint`、`Part of`、`Acceptance`、`Write scope`。
- `Blocked by` 表达先后，不要用 sub-issue 表示顺序；sub-issue 只表达"父子组成"。
- 一张 ticket 只允许改 `Write scope` 内的路径；越界必须先改 ticket。
- 大任务的第一张 ticket 标记 `Slice: tracer-bullet`。

### 迭代节奏

- 默认 1–2 周一个 Sprint，WIP = 1。
- 每个 Sprint 一个可演示目标；Demo 命令写在 PRD 的 Sprint 表里。
- Sprint 结束前不开始下一个 Sprint 的实现；未完成项手动移到下一个 Sprint。

### 门禁

- 开工前：`bash scripts/check-ticket.sh <issue>` 必须通过，并按 `docs/agents/issue-tracker.md` 产出 acceptance map。
- 完成前：按 completion gate 的四状态（verified / unverified / not implemented / blocked）逐项核对；部分交付必须列明缺口。
- 审计：`.github/workflows/meta-audit.yml` 每周生成报告，只报告、不阻断 PR。
- 单票门禁卡的是"开始实现"这个动作，不是"issue 存在"。

### 豁免与过渡

- 不要求 ticket Meta 的 issue：已关闭、标签 `epic`、`legacy`、`icebox`、`needs-triage`、`ready-for-human`。
- `docs/workflow/meta-audit.yml` 的 `cutoff` 之前的 issue 只报告不阻断。
- 旧 issue 补完 Meta 后移除 `legacy` 标签；`legacy` 标签应带到期日。
- 每周回填数量见配置 `backfill_batch`，优先处理仍有执行意图的 open issue。
