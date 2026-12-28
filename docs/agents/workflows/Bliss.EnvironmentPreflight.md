# 环境预检与首次 Setup

环境预检回答：**这台机器、这个 worktree，能不能按本任务所需的命令形状执行？** 它不是新增验收范围，也不替代 acceptance map——验收回答“交付什么”，环境预检回答“环境是否 ready”。预检结果随 acceptance map / worker 交接一起给 worker，避免把“路径存在”误当成“命令可用”。

## 什么进版本库，什么不进

**进版本库**：本流程和 [`docs/templates/environment-preflight.md`](../../templates/environment-preflight.md) 模板。模板只放通用检查项、命令形状和占位符，不放机器特有的绝对路径。

**不进版本库**：一次实际预检的结果（物理机/OS、worktree 绝对路径、Editor `.app` 路径、license 状态、日志路径、时间戳等）。把它作为 **issue 评论**（建议标题 `## 环境预检 — <日期时间>`）记录，并在 acceptance map 或 worker 开工提示里链接这条评论。

这样处理 worktree 的原因：

- 模板和流程在 Git 里：新建 worktree 会自动带上，不需要复制文件。
- 实际结果在 issue 评论里：任何 worktree 的 worker 都能用 `gh issue view` / URL 读到，不依赖未跟踪文件或只放在 `.review-git` 的本地副本。Gate 评审通道本身仍按 [issue-tracker](../issue-tracker.md#worktree-的-gate-评审通道) 的符号链接规则接入。
- 换物理机、换 worktree、升级工具或环境变化后，重新做预检并留下新记录；不要把旧机器的路径抄过来。
- 如果本地留草稿，放到当前 worktree 的 `LocalArtifacts/preflight/`（已被 Git 忽略），不能提交。**不要**把机器路径写进仓库文件，也不要写到用户级临时目录或 worktree 外。

## 首次 Setup（每个物理机做一次）

这是一次性的项目安装清单，不随每张 issue 重复；后续每张 issue 的环境预检从它取答案。

1. **.NET**：安装 .NET 8 SDK，实际运行 `dotnet --version` 记录版本。
2. **Unity**：安装 `Unity/ProjectSettings/ProjectVersion.txt` 指定的 Editor（当前为 6000.3.6f1）；确认 license 可用。
3. **Unity CLI**：安装并实际运行 `unity --version`；确认它能看到项目版本的 Editor。
4. **可选 Git hooks**：`git config core.hooksPath .githooks`（本地可选，CI 才权威；不要在这类预检中绕过已启用的 hooks）。
5. **其他工具**：Python 3、构建/测试所需的 NuGet 与 Unity.Mathematics 缓存；按实际命令确认是否可用。

首次 Setup 的检查结果也按下面的预检流程记录；它不构成某个 issue 的验收项。

WorkflowGate 任务需要本地门禁生效；首次 Setup 的 Git hooks 配置在每任务预检中记录实际状态，必要时显式执行 `git config core.hooksPath .githooks`。`workflow_gate.py bind` 不会自动修改该配置。

## 每个任务开工前的环境预检

- 先核对 worktree、branch、HEAD、Gate A `headAtApproval` / 用户同意的 Gate B base、`planHash`。若 `headAtApproval` 与当前 worker 实际起点不同，停下来请用户确认记录的 base；**不要 reset 分支**。
- Git hooks：记录 `git config --get core.hooksPath`；需要 WorkflowGate 门禁时显式设为 `.githooks` 并复验（会同时启用既有 ProjectChecks；`bind` 不自动改配置）。
- .NET：`dotnet --version` 可运行；本任务需要的 Server 构建 / 单测命令形状可用（记录实际执行的命令和结果，不只写版本号）。隔离 worktree 若缺 `Unity/Library`，记录实际需要的 `UnityMathematicsPackagePath` 和命令参数。新 worktree 首次预检时不要先给命令加 `--no-restore`；先正常执行一次 `dotnet test`/`dotnet build` 或 `dotnet restore` 生成 `obj/project.assets.json`，正常 restore 不需要用户审批（详见 [NETSDK1004 排错](Bliss.ServerValidationWorkflow.md)）。若构建输出写入被拒（如 `CS2012`），先只读核对权限、flags 与占用；在无异常且用户明确批准后，可针对原命令重试一次并追加 `--disable-build-servers -p:UseSharedCompilation=false`（取舍见 [Server 验证流程](Bliss.ServerValidationWorkflow.md#共享构建服务的取舍)）。仍失败就停止，不改权限或删除文件。
- Unity：`Unity/ProjectSettings/ProjectVersion.txt` 版本是否正确（当前 6000.3.6f1）；`unity editors --installed --format json` 是否有该版本；许可证是否有效（`unity license status` / `unity preflight --format json`，如实记录哪一节失败）。
- Editor 路径与参数形状：记下 **`.app` bundle 的完整绝对路径**，不要用 `Contents/MacOS/Unity` 当作 `--editor-path` 的值。以当前 Unity CLI 实际接受的参数为准（本机实测：`unity run --editor-path <…>.app ...`）；升级 CLI 后要重新确认参数形式。
- Editor 是否可批处理启动：记录实际的 CLI 调用、退出码、日志路径；超时值要写清。只看二进制可执行不等于命令可用。
- 日志路径可写；共享源码改动所需的 Server/Unity 两端构建入口及定向测试命令明确。
- 写下预期证据：Server build 结果、测试数、Unity 编译退出码 / 日志无 C# 错误的核对方式等。
- 任何一项不可用：停止并报告 **未验证 / blocked**，写清缺什么。**不要**自动改用其他 Editor、安装或登记版本；确需修正重试时先取得用户明确批准，并记录这次重试及其结果。

使用 [`docs/templates/environment-preflight.md`](../../templates/environment-preflight.md) 记录每项的实际命令、结果和证据；只写“存在/版本号”不算预检完成。

## 可选：只读采集草稿

`Tools/Environment/collect_preflight.py` 是可选的只读辅助入口，不替代上面的流程、任务特定验证或人工核对；它不调用 GitHub 写入，不写仓库文件，不修改 Git 状态、hooks 或 Editor，只调用本机工具的版本/状态查询命令。

```bash
python3 Tools/Environment/collect_preflight.py --issue <N> \
  --expect-worktree "$(git rev-parse --show-toplevel)" \
  --expect-branch <branch> --expect-head <sha> \
  [--probe-dotnet] [--probe-unity]
```

- 输出到 stdout，标题为 `## 环境预检 — <日期时间> — #<issue>`；需要 W1/W2 标识时由调用方在粘贴时补上。草稿包含模板字段、基础工具版本和实际执行命令/结果。
- 默认只做基础采集；`--probe-dotnet`／`--probe-unity` 显式选择可选事实，未选择的不计入通过或失败。`--probe-unity` 只查询版本、已安装 Editor、license 状态和 `Unity/Library/PackageCache` 存在性，不启动 Editor，不运行构建或 restore。
- 期望 worktree/branch/HEAD 不一致、基础工具不可用或选中的探测失败时，报告 `BLOCKED` 并以 1 退出；`READY` 只表示本脚本已选探测通过。未提供的期望值在报告中明确标为未比较。
- 输出只是草稿：调用方仍需核对事实、填写任务特定验证与缺口，并以 issue 评论发布。Gate A `headAtApproval`、`planHash` 和实例绑定仍以开工流程游标为准，本脚本不判定，也不作为第二份流程真源。
