# Bliss LocalArtifacts 本地产物规范

本规范规定仓库工具产生的本地临时产物、日志、快照和报告应放在哪里。自 2026-12-23 起，新工具和现行工作流统一遵循；DSH、Copilot 和人工执行者同样适用。

## 1. 根目录

所有由仓库工具产生、需要保留到任务结束的本地临时产物使用：

```text
<当前 worktree>/LocalArtifacts/
```

- 该目录位于当前 worktree 内，由根 `.gitignore` 的 `/LocalArtifacts/` 忽略；每个 worktree 各自独立，不在 worktree 间共享。
- 如果需要保存，工具自行创建目录；不要再修改 `.gitignore` 或添加 `.gitkeep`。
- `LocalArtifacts` 是本地产物，不是源码、提交内容或共享台账。验收结论仍须按各工作流记录在 issue、提交说明或手写证据中；不能只把本地文件当作唯一真相源。
- 既有允许的 worktree 内输出目录如下；它们已在 `.gitignore` 中忽略，继续沿用，不需要搬到 `LocalArtifacts/`：
  - 构建与编辑器：`Bin/`、`obj/`、`Unity/Library/`；
  - 测试结果：`Unity/TestResults/`、`Bliss.UnitTest/Bliss.UnitTest/TestResults/`、`Bliss.UnitTest/Bliss.ServerE2ETest/TestResults/`；
  - 服务器进程日志：`Logs/`（只用于服务器日志，不放实现和审查临时产物）；
  - 重复度报告：`Tools/ProjectChecks/duplication-report/`；
  - 生成器输出：`Tools/Configs/Generate/`、`Tools/ProtoGenerator/Generate/`；
  - 基准输出：`BlissBenchMark/artifacts/`、`BlissBenchMark/BenchmarkDotNet.Artifacts/`。

  后续新增的临时/诊断输出如果不在上述清单，就必须写入 `LocalArtifacts/`；确实需要新增既有允许目录时，先更新本清单并取得用户确认，不能静默扩展。

## 2. 推荐布局

| 领域 | 路径 | 当前用途 |
|---|---|---|
| 代码审查 | `LocalArtifacts/code-review/` | `review_snapshot.py` 快照、`review_log.py` 日志、`raw-reports/` |
| Unity 编译与构建 | `LocalArtifacts/unity/`、`LocalArtifacts/unity/player/` | 编译日志、Player 构建输出与构建日志 |
| 测试报告 | `LocalArtifacts/test-results/<run>/` | 需要保留的 `dotnet test` TRX 或其他测试报告 |
| 环境预检 | `LocalArtifacts/preflight/` | 带机器路径的本地预检草稿 |

没有合适分类的工具使用 `LocalArtifacts/<tool-or-area>/`，并在自己的帮助或流程文档中说明。同一种产物不要再造 `Logs/`、`.review-artifacts/` 等平行目录。

## 3. 工具实现要求

1. 工具必须定位**当前 worktree 根**（例如 `git rev-parse --show-toplevel` 或根据脚本位置解析），不能用调用者当前目录、用户 home 或主 worktree 作为默认输出根。
2. 新增的日志、快照、报告、生成物和预检草稿默认写入 `LocalArtifacts/`；不得默认写到 `Logs/`、`~/.copilot`、用户配置目录、`/tmp`、`%TEMP%`、主仓库或 worktree 父目录。
3. 需要多轮或并行运行时，工具应使用独立、可区分的文件名或子目录，并打印实际路径，防止把旧结果当成本次结果。
4. 提供 `--output`/`--directory` 等覆盖参数时，默认值和正常文档都使用 `LocalArtifacts/`；写入前应规范路径并拒绝通过绝对路径或 `..` 逃出该目录。确需写到仓库外时，必须有单独且明确的授权选项并先取得用户同意，不能静默接受。
5. 工具测试至少验证默认落点、自动编号或路径隔离、失败时不留下外部产物；工具说明不得给出 `/tmp`、`~/` 或父目录的推荐输出路径。为测试夹具使用会自动清理的系统临时目录不在此限。
6. 发现工具受外部框架限制只能写 worktree 外时，停止并说明原因，先取得用户批准并在流程中记录；不要私自增加一个外部路径约定。
7. 这是后续工具的验收项：新增或修改工具时，默认输出不在 `LocalArtifacts/`（或已约定的仓库内标准目录）内，应视为未完成的实现。

## 4. 允许的例外

- **短暂系统临时目录**：测试或原子写入内部使用系统临时目录，且在同一次执行内可靠清理、不会交给用户作为产物或作为审查输入的，可以使用。
- **工具链缓存**：NuGet、npm/npx、Unity 等由工具链自行管理的缓存不在本规范范围，不要求搬进仓库。
- **读取外部输入**：为了分析已有日志或用户显式指定的输入而只读访问 worktree 外路径（例如 `Tools/Retro/permission_stats.py` 读取 Copilot 事件日志）是允许的；本规范约束输出，不禁止显式输入。
- **CI 平台目录**：GitHub Actions 的 `$RUNNER_TEMP`、`GITHUB_OUTPUT`、`GITHUB_STEP_SUMMARY` 等平台托管的位置属于有意使用；不要把 CI 临时缓存当作本地产物。

## 5. 现行入口

- 代码审查快照和日志：`LocalArtifacts/code-review/`，见 [工作区代码审查流程](Bliss.WorktreeCodeReviewWorkflow.md)。
- Unity 编译日志和 Player 构建输出：`LocalArtifacts/unity/`，见 [Unity 客户端流程](Bliss.UnityClientWorkflow.md)。
- 需要保存的 Server 测试报告：`LocalArtifacts/test-results/`，见 [Server 验证流程](Bliss.ServerValidationWorkflow.md)。
- 机器相关的本地预检草稿：`LocalArtifacts/preflight/`，见 [环境预检](Bliss.EnvironmentPreflight.md)。
- DSH/Copilot 开工提示必须引用本规范；不得再把 `.copilot/session-state/...` 或 `/tmp` 下的旧产物交给审查子代理。已有外部产物只作为历史资料，不是新工作的输入要求。

## 6. 检查与变更

- 新增工具或修改输出路径时，在 review 中核对默认路径、显式覆盖、失败清理和文档示例。
- 用 `git check-ignore -v LocalArtifacts/...` 确认产物被忽略，并确认 `git status` 不因运行工具出现新的未跟踪文件。
- 若未来确需改变统一根目录或允许新的例外，先更新本规范并取得用户确认，再修改工具。
