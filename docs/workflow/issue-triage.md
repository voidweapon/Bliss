# Issue Triage（自动分类、查重、优先级）

`.github/workflows/issue-triage.md` 是一个 [GitHub Agentic Workflow](https://github.github.io/gh-aw/)。
它在新 issue 被创建（`opened`）或重新打开（`reopened`）时运行，读取 issue 和仓库上下文，
然后通过 gh-aw 的 safe outputs 添加标签、设置 issue type 并发表一条维护者报告。

它**不会**关闭 issue、删除标签、修改标题/正文或修改代码。

## 触发与手动运行

- 自动：`issues` 的 `opened`、`reopened` 事件。
- 手动：Actions → **Issue Triage** → Run workflow，填写 `issue_number`（用于补做存量 issue 或重新 triage）。
- 工作流允许 `roles: all`，因此外部贡献者创建的 issue 也会被处理；安全边界依靠 safe-output 白名单和
  gh-aw 的 threat detection。

## 前置配置

1. 仓库 secret `COPILOT_GITHUB_TOKEN`：个人账户的 fine-grained PAT，Account permissions 中
   **Copilot Requests** 设为 **Read**。它只用于 Copilot 推理，不用于写 issue。
   配置命令：`gh secret set COPILOT_GITHUB_TOKEN --repo voidweapon/Bliss`。
2. 下列标签必须存在（`gh aw compile` 也会检查 `add-labels.allowed` 里的标签）：
   - 类型：`bug`、`enhancement`、`documentation`、`question`、`test`、`chore`、`refactor`
   - 状态：`needs-info`、`duplicate`、`invalid`
   - 优先级：`priority/p0`、`priority/p1`、`priority/p2`、`priority/p3`
   - 领域：`area/entity`、`area/root`、`area/network`、`area/unity`、`area/server`、
     `area/tooling`、`area/testing`、`area/process`、`area/platform`
3. 仓库 Settings → Actions 允许 GitHub Actions 运行；仓库默认的 `GITHUB_TOKEN` 权限保持只读即可，
   工作流对所需写权限有显式声明。

## 标签约定

每个维度最多一个标签；已有同类标签时保持已有值。

| 维度 | 标签 | 含义 |
|---|---|---|
| 类型 | `bug` | 行为错误、崩溃或回归 |
| 类型 | `enhancement` | 新功能或可感知的改进 |
| 类型 | `documentation` | 仅文档 |
| 类型 | `test` | 只改测试、基准或测试环境 |
| 类型 | `chore` | 维护、工具链、配置、CI、流程或依赖 |
| 类型 | `refactor` | 不改变外部行为的重构 |
| 类型 | `question` | 使用或设计上的疑问 |
| 状态 | `needs-info` | 需要报告人补充信息 |
| 状态 | `duplicate` | 与已有 issue 是同一个问题或请求 |
| 状态 | `invalid` | 垃圾或无效提交 |
| 优先级 | `priority/p0` | 紧急：活跃安全事件、数据丢失、全仓不可用或发布阻断 |
| 优先级 | `priority/p1` | 高：核心流程严重回归或阻塞，无合理绕过 |
| 优先级 | `priority/p2` | 中：正常可执行的 bug 或改进，无立即运营影响 |
| 优先级 | `priority/p3` | 低：清理、润色、可选增强或不确定价值的评估 |

领域标签：`area/entity`（实体/组件/场景树/访问约束）、`area/root`（Root 调度/生命周期/线程）、
`area/network`（网络/协议/状态同步）、`area/unity`（Unity 客户端/编辑器）、`area/server`（Server 运行时）、
`area/tooling`（构建/代码生成/工具/配置/依赖）、`area/testing`（测试/基准/测试环境）、
`area/process`（流程/评审/复盘/文档）、`area/platform`（CI/平台兼容/发布环境）。

issue type 使用 GitHub 原生字段：`Bug`、`Feature`、`Task`，与类型 label 保持同一判断。
`ready-for-agent`、`ready-for-human`、`follow-up`、`epic` 等流程标签由维护者维护，triage 不处理。

## 查重

triage 会在 open 与 closed issue 中搜索候选。只有确认是**同一个问题或请求**时才加 `duplicate`，
并在报告中写出 canonical issue。相关但不是重复的 issue 只在「相关 issue」中列出，不加 `duplicate`。
自动化流程不会关闭重复 issue；是否关闭由维护者决定。

## 实现要点

- 工作流设置 `checkout: false`：triage 通过 GitHub 工具（`get_file_contents`、`search_code` 等）按需读取仓库，不需要签出整个仓库。
- activation 仍会读取 workflow 源码和 `.github` 配置用于校验。
- `gh aw compile` 会把 `github/gh-aw-actions/setup` 等 action 固定到具体 SHA；`.github/aw/actions-lock.json` 是编译器的 action pin 缓存，需要一起提交。
- 首次 smoke test（run 50595567600）曾因 wasm/editor 编译产物缺少 `# gh-aw-metadata` 头而触发 `E009 CONFIG_HASH_MISMATCH`；请使用官方 `gh aw compile` 生成并提交 lock 文件。

## 维护

- 修改 `.github/workflows/issue-triage.md` 的 frontmatter 或提示词后，重新生成 lock 文件：
  `gh aw compile issue-triage`，然后同时提交 `.md` 与 `.lock.yml`。
- 不要直接编辑 `.lock.yml`。
- 新增或改名标签时，要同时更新 `safe-outputs.add-labels.allowed` 并重新编译。
- action 依赖由 lock 文件固定到具体 commit；升级 gh-aw 时重新编译并在 PR 中审查 lock 差异。
- 每次运行会消耗 Copilot 推理额度；不想自动运行时，可把 `on.issues` 事件改成只保留
  `workflow_dispatch`。

## 相关文档

- 仓库 issue 约定：`docs/agents/issue-tracker.md`（在 `develop_issue_32` 等开发分支上）
- triage 角色标签：`docs/agents/triage-labels.md`（同上）
- gh-aw issue triage 示例：<https://github.github.io/gh-aw/gallery/ai-issue-triage/>
