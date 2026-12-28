# 新 chat session 启动流程

## 1. 定位仓库与工作区

终端可能从 `Server/`、`Unity/` 或其他子目录启动。先定位 Git 根目录，再执行文档中的相对路径命令；不要假定当前目录就是仓库根目录。

```bash
# macOS / Linux / Bash
cd "$(git rev-parse --show-toplevel)" &&
pwd &&
git status --short --branch
```

```powershell
# Windows PowerShell
$root = git rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0) { throw "当前目录不在 Git 仓库内" }
Set-Location -LiteralPath $root
Get-Location
git status --short --branch
```

若不在 Git 仓库内，先取得当前 checkout 的路径再继续。以实际根目录为准，不使用上一会话或其他机器的绝对路径。

| 路径（相对仓库根目录） | 用途 |
|---|---|
| `.`（Bliss 仓库） | 根 `AGENTS.md`、`CODING_STANDARDS.md` 及工作区边界 |
| `Server/` | 服务器工程，构建入口 `Server/Server.sln` |
| `Unity/` | 客户端工程，Editor 版本见 `ProjectSettings/ProjectVersion.txt` |
| `Bliss.UnitTest/` | 共享代码单元测试与 Server 进程内业务集成测试 |
| `Unity/Tests/` | 客户端 EditMode 和协议模拟 PlayMode 命令入口 |
| `Bliss.ProjectRule/` | 共享代码分析器及其测试 |
| `Bliss.sln`（本地生成，忽略） | Rider 聚合入口，按 Server、Client、Shared、Tools、Benchmarks 分组；不作为默认 `dotnet build` / `dotnet test` 入口 |

记录分支和已有修改；保留他人的未提交内容。每次独立 shell 调用重新切换到根目录，或使用已解析的绝对路径。

新任务创建或改名分支时按 [`Bliss.BranchNamingStandard.md`](Bliss.BranchNamingStandard.md) 执行。Copilot 新建 worktree 后、第一次修改任何文件前，先用 `git branch --show-current` 核对开工提示指定的规范分支名；若分支不一致且它只是本次新建、尚无提交的自动临时分支，立即按规范用 `git branch -m` 改名。其他不一致应停下报告，不能因 HEAD 相同而继续。存量分支不要自行批量改名或删除。

仓库工具的日志、快照、报告和预检草稿等本地临时产物，按 [`Bliss.LocalArtifactsStandard.md`](Bliss.LocalArtifactsStandard.md) 写入当前 worktree 的 `LocalArtifacts/`，不要使用用户目录、系统临时目录或 worktree 外的输出路径。

使用根 `Bliss.sln` 作为 Rider 聚合入口前，先启动 Unity Editor 生成被忽略的 `Unity/Unity.sln`，再从仓库根运行 `python3 Tools/Dev/generate_solution.py`；用 `python3 Tools/Dev/generate_solution.py --check` 检查是否同步。`Bliss.sln` 的 solution folders 按领域组织：`Server` 下放服务端运行时、ThirdParty 和集成测试；`Client` 下放客户端运行时、Generated、ThirdParty、Tools 和按类型分类的测试；跨端生产依赖放 `Shared`，通用工具和基准分别放顶层 `Tools`、`Benchmarks`。工程必须在生成器分类表中有唯一归属；新增或重命名工程后，更新分类表与测试，否则生成会失败。当前集合要求 15 个已跟踪的非 Unity `.csproj` 与 `Unity/Unity.sln` 中的 30 个工程合计 45 个；验收记录中保存 `dotnet sln Bliss.sln list` 的完整输出并注明实际工程数。工程集合变化时，须同步更新生成器的预期计数、分类和相应用例。`Bliss.sln` 仅供 Rider 聚合使用且不会提交；`Server/Server.sln` 和 `Unity/Unity.sln` 保持各自原有工作流入口；避免在仓库根目录直接运行未指定项目的 `dotnet build` 或 `dotnet test`，以免默认发现聚合解决方案。

本地可选：`git config core.hooksPath .githooks` 启用提交守卫（既有 ProjectChecks 的 whitespace、`.meta` 配对、新增 public 成员的 XML 注释与公共 API 删除/签名检查；API 检查在本地只警告，CI 为权威）。需要 WorkflowGate 时启用还会同时运行 `Gate B → commit/push` 门禁，见 [Bliss.WorkflowGate.md](Bliss.WorkflowGate.md)；本仓库已显式启用。破坏性 API 变更需在 `.github/api-breaking-allowlist.txt` 登记或给 PR 打 `api-breaking` 标签。

## 2. 加载任务上下文

### 恢复会话的最小读取集

上下文压缩或 resume 后，只按下列四项恢复，不要重读全部规范：

1. 分支与工作区：`git status --short --branch`，确认分支与未提交改动。
2. 当前 issue 与验收：issue 正文、验收标准，以及最近一次检查点或交接文档。
3. 上一个交接文档：`docs/agents/sessions/handoffs/` 中与当前 issue 对应的文件（如有）。
4. 预算与检查点：当前预算上限与最近一次检查点。

`CODING_STANDARDS.md` 只在本次修改涉及共享代码、或与现有规范冲突时读取；构建/测试工作流只在需要执行验证时读取。恢复会话首轮读取不超过 3 个文件。

新会话按下面的顺序加载完整上下文。

1. 读取根 `AGENTS.md`；涉及服务器或客户端时，再读对应 `Server/AGENTS.md`、`Unity/AGENTS.md`。共享源码修改读取两端说明及根 `CODING_STANDARDS.md`。
2. 用户指定 issue 时获取其正文、验收标准和必要依赖；恢复会话时读取相关 checkpoint，但用当前代码、工作区和 issue 状态核对历史结论。
   继续 #50 的 Root owner 调度工作时，先读 [#50 实施交接](../sessions/handoffs/Bliss.RootOwnerSchedulingHandoff.md) 和其中的设计文档，核对工作区及验收状态。
3. 确认实际源码位置：Server 的 Base、Core 及共享 Model/Logic 通过 `.csproj` 链接 `Unity/Assets/Scripts/`，修改源文件而非 Unity 自动生成的工程文件。
4. 按任务加载技能；工具未识别或依赖读取失败时，执行 [Skill 加载排错](Bliss.AgentSkillTroubleshooting.md)，完成排查后再判断能否继续。

开始修改前，明确本次范围、已有修改以及需要运行的验证层级；issue 实施还须按 [开工前验收映射](../issue-tracker.md#pre-work-acceptance-map)准备预算与检查点，逐项确定本轮切片、验证命令/断言、环境/平台、预期证据及未完成项，并在首次代码修改前展示给用户。获得用户对切片和预算上限的确认后再开始实施。不要为新会话无差别启动全部构建、测试或服务器进程。

开工前按 [环境预检](Bliss.EnvironmentPreflight.md) 核对这台机器 / 这个 worktree 的实际命令形状（模板：[environment-preflight.md](../../templates/environment-preflight.md)）；把结果作为 issue 评论，并让 acceptance map / 开工提示引用它。它是环境预检，不是新增验收范围。

需要查看当前流程游标或开工上下文时，可运行只读的 `python3 Tools/Workflow/workflow_gate.py kickoff --issue <N>`；它不写 issue、评论或仓库。命令的固定输出、绑定与 Gate B → commit/push 准入规则见 [Bliss.WorkflowGate.md](Bliss.WorkflowGate.md)。动态开工事实由其输出嵌入 worker 开工提示，不再手工拼装。

## 3. 选择验证入口

| 变更或请求 | 入口与完成依据 |
|---|---|
| Server 代码或共享代码 | [Server 验证流程](Bliss.ServerValidationWorkflow.md)：构建及相关 .NET 测试 |
| Unity 代码或共享代码 | [Unity 工作流](Bliss.UnityClientWorkflow.md)：使用项目版本 Editor 编译，并按行为选择客户端测试 |
| 客户端独有纯逻辑 | Unity 工作流中的 EditMode 入口 |
| 客户端登录协议路径 | Unity 工作流中的批处理协议模拟 PlayMode 入口（验收优先；Editor Test Runner 手动运行等效）；不等于真实 Server 联调 |
| Player 构建请求 | Unity 工作流中的 Player 构建分支，先确定目标与输出位置 |
| 真实 Server 启动或端到端业务 | Server 验证流程中的真实进程边界；不以进程内测试替代 |
| 仅文档修改 | 核对路径、命令与现有实现，不启动无关运行时 |

共享源码改动须验证 Server 与 Unity 两端编译；测试按受影响行为选取，测试职责和未实施范围分别见 [Server 测试计划](../../plans/Bliss.ServerTestEnvironmentPlan.md)及 [Unity 测试计划](../../plans/Bliss.UnityTestEnvironmentPlan.md)。

## 4. 交付

记录本次实际执行的验证层级与阻碍，区分编译、测试、Player 构建、真实进程和运行时结论；历史通过记录不作为本次结果。涉及 issue 时执行 [完成门槛](../issue-tracker.md#completion-gate)，逐项给出验收状态与证据。检查最终工作区与提交范围，按根 `AGENTS.md` 展示拟提交的 Summary、Description，获得明确批准后才提交。
