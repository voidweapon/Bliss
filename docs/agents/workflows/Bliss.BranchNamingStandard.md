---
graph:
  id: REQ-BLISS-BRANCHNAMINGSTANDARD
  kind: requirement
  title: "Bliss 分支命名与生命周期规范"
---

# Bliss 分支命名与生命周期规范

本规范适用于在 Bliss 仓库创建、命名、推送、合并和删除分支的所有参与者，包括 DSH、Copilot 和人工。分支名必须能说明改动类型和关联 issue，并保持可脚本化、可审查、可自动清理。

## 1. 短生命周期工作分支

由 issue 驱动的新分支使用：

```text
<type>/<issue>-<slug>
```

- `type` 使用下表的小写类型，并与主要改动性质一致。
- `issue` 是 GitHub issue 的十进制数字，不带 `#`、不补零。
- `slug` 用 2–5 个简短的英文词描述改动，使用小写 ASCII、数字和单个连字符。
- 一个分支只承载一个 issue 或一个明确授权的任务；不要在同一分支混入无关改动。
- 短生命周期工作分支名只使用小写 ASCII 字母、数字、`-` 和 `/`；不得含空格、中文、`_`、`#`、`@`、`..` 或连续连字符。

| type | 用途 | 示例 |
|---|---|---|
| `feat` | 新功能 | `feat/34-unity-real-server-login` |
| `fix` | 修复缺陷 | `fix/87-tree-access-analyzer` |
| `hotfix` | 生产紧急修复 | `hotfix/87-login-crash` |
| `chore` | 工具、流程、环境维护 | `chore/160-document-graph-core` |
| `docs` | 文档或规范 | `docs/57-session-reading-set` |
| `refactor` | 不改变行为的重构 | `refactor/115-constraint-validation` |
| `test` | 仅测试或测试基础设施 | `test/34-login-evidence` |
| `perf` | 性能优化 | `perf/33-root-scheduling-benchmark` |
| `ci` | CI 配置 | `ci/98-windows-e2e` |
| `build` | 构建、依赖、打包 | `build/68-scriban-upgrade` |

确实没有对应 issue 的小修小改，只有在用户明确同意后才能使用：

```text
<type>/<slug>
```

例如 `chore/local-artifacts`。不得编造 issue 编号，也不得把 `develop_issue_*`、个人名或时间戳当作无 issue 时的替代格式。

## 2. 长期分支和特殊分支

- `main`：稳定基线，只有合并批准后才能更新。
- `develop_networked_move_mgr`：当前长期集成基线，属于存量命名例外；`develop_issue_32` 已合入该分支，不再作为当前长期集成基线。未经用户批准不得改名或删除存量分支。
- `integration/<issue>-<slug>`：多轮次 Epic 的临时集成分支，规则见第 5 节。
- `release/<x.y.z>`：仅在存在明确发布流程并由用户指定时使用，例如 `release/1.4.0`；不是日常 issue 分支。
- `hotfix/<issue>-<slug>`：生产紧急修复仍使用标准 issue 格式，并说明目标发布分支。

`main`、`develop_networked_move_mgr`、`integration/*` 和 `release/*` 不得作为普通工作分支的临时替代。

## 3. 存量分支

已有的 `develop_issue_*`、`followup/*`、`pilot/*`、`ci/required-dotnet-check` 以及 `copilot/worktree-*` 等分支按存量处理：

- 不进行批量改名，也不为统一命名而重写已推送历史。
- 仍有活动 worktree、未合并改动或待审批 Gate 的存量分支保持原名，完成工作后再按生命周期清理。
- 新任务不得再复制这些存量命名。

工具自动生成的 `copilot/worktree-<timestamp>` 等临时名只允许存在于任务刚开始、尚无提交和推送的过渡阶段。代理应在首次修改文件前把它改名为规范名；改名只移动当前分支引用，不改变提交。

## 4. DSH 和 Copilot 的执行要求

- 创建 worktree 或分支前，先确定规范名；优先从用户或已确认的 issue 编号取 `<issue>`，从任务标题取简短 `<slug>`。
- 无法确定 issue 或规范名时，停止并向用户提出一个具体候选名；不得自行使用日期、随机词、个人名或工具自动名作为最终分支名。
- DSH 创建 worktree 时应显式传规范分支名，例如：

  ```bash
  git worktree add ../Bliss.worktrees/issue-34 \
    -b feat/34-unity-real-server-login <base>
  ```

- Copilot 新建 worktree 后，在第一次修改任何文件前必须执行 `git branch --show-current`，并与开工提示指定的规范分支名逐字比对。若不一致且它只是本次新建、尚无提交的 `copilot/worktree-*` 等临时分支，立即执行：

  ```bash
  git branch -m <type>/<issue>-<slug>
  ```

- 如果是其他已有分支、分支已有提交，或该 worktree 不是本次任务新建的，停止并报告，不得切换、reset 或强行抢改。**HEAD 相同不能作为跳过分支核对或继续修改的理由。**
- 开工提示、worktree 记录、issue 评论和评审记录中使用同一个规范分支名；worktree 的目录路径可以不同，但分支名不能随意另起。
- 不得把自动生成的临时名用于推送或 PR；推送、改名和合并仍须遵守既有的用户审批流程。
- 当前分支已符合本规范时不要重复改名；存量分支正在被其他人使用时，不得抢改。

## 5. 多轮次 Epic 和大型任务

以下规则是向远期单主干目标迁移期间的受控结构；长期目标见第 8 节。新的多轮次任务应优先拆成可独立合入 `main` 的子票，而不是默认新建长期 Epic 集成分支。

Epic issue（例如 #27）不是实现分支单位；分支单位是能独立交付和验证的子票。跨越多个 Sprint、多个审查轮次的 Epic 使用以下结构：

- 仓库已有约定且仍在使用的长期集成基线（第 2 节的 `develop_networked_move_mgr`）可以直接作为 Epic 的接受基线，子票从它最新的已验证提交创建。
- 如果没有可用基线且 Epic 必须在合并到 `main` 前持续集成，则为该 Epic 建立唯一的长生命周期集成分支：

  ```text
  integration/<issue>-<slug>
  ```

  例如 `integration/27-unity-server-test-env`。创建前必须在 issue 或交接记录中写明基线、目标合并分支、负责人和清理条件。它只能存活到该 Epic 最终验收并合入目标分支，不能成为逃避合并的长期分支。
- 每个子票仍使用自己的编号和短生命周期分支，例如 `feat/34-unity-real-server-login`、`fix/87-tree-access-analyzer`。不要用一条 `feat/27-...` 承载所有子票，也不要按轮次创建 `sprint-2/*`、`round-2/*` 或日期分支。
- 子票分支从 Epic 集成基线创建，经过验证后合入该基线；合并后按第 6 节删除子票分支。Sprint 和审查轮次只是子票分支上的阶段，不为每一轮另建分支。
- 只有确实拥有多张子票和独立验收门槛的子 Epic 才值得建立自己的 `integration/<子票>-<slug>`（例如 #31 的 Root 调度子 Epic）；从父 Epic 的集成基线分出，验收后合回。不要为同一份工作同时维护两条长期分支。
- Epic 最终验收通过后，将集成分支合入约定目标分支，再删除集成分支。每个 Sprint 里程碑如需标记，使用提交 tag 或交接记录，不另复制一条分支。

### 同步集成分支

子分支创建后不是冻结的快照，必须能合入当前的集成分支。集成分支前进时：

- 变更涉及子分支正在修改的文件、公共 API、依赖或测试夹具时，立即把集成分支同步进子分支，不要等到最后合并才第一次面对冲突。
- 变更与子票范围确实无关时可以暂缓，但在启动实现、送 Gate B、最终验证和申请合并前必须同步并重跑受影响验证；不能把“最后一起解决”当作常规策略。
- 同步方向始终是 `集成分支 → 子分支`。推荐在子分支上用 `git merge <integration-branch>` 合入集成分支并在子分支解决冲突；不要向集成分支直接提交未验收的修复，也不要用强推重写共享集成分支。
- 仅在子分支尚未推送、没有活跃 Gate/审查快照且用户同意时，才考虑 `git rebase`。已有 `headAtApproval` 或 review snapshot 时，同步会改变 `HEAD` 并让旧记录过期：先报告，必要时取得用户对基准的确认，再重新运行验证并重新 capture 快照，不能静默沿用旧评审结论。

以 #27 为例：使用 `develop_networked_move_mgr` 作为长期集成基线；每条子票使用自己的编号和短分支（如 `feat/50-dedicated-root-ownership`），再按验收结果合入集成基线。已有在途分支按已批准的安排处理，不因基线变更而强制改名或重写历史。如果之后要迁移为 `integration/27-unity-server-test-env`，先取得用户明确同意，在无活动 worktree 的已验收集成点创建新分支并记录迁移，不能静默改名或另外再建一条并行集成线。

## 6. 合并后删除与回滚

- 分支已合入目标分支、合并后必要验证通过、没有活跃 worktree 或待处理 Gate/审批后，才可删除。
- 优先用 `git worktree remove <path>` 移除 worktree，再用 `git branch -d <branch>` 删除本地分支；`-d` 拒绝尚未合并的分支，不要用 `-D` 跳过保护。
- GitHub 的合并后自动删除源分支可以使用；若合并后验证仍依赖源分支引用，等验证完成再删。远端清理可使用 `git push origin --delete <branch>` 或平台自动删除。
- 不因“以后可能要回滚”而保留源分支。已合并的提交由目标分支历史保存；回滚用新的 revert 提交，不依赖原分支。合并提交用 `git revert -m 1 <merge-sha>`；squash 提交用 `git revert <squash-sha>`；不要对共享分支强推或 `git reset --hard` 重写历史。
- 误删尚未合并的本地分支时，可从 `git reflog --all --date=iso` 找到提交并重新建分支，或使用 `git fsck --unreachable`；有 PR 时可使用平台的 Restore branch/PR head ref。reflog 和 PR ref 不是长期备份，未合并的分支不应删除。

## 7. 生效与变更

自 2026-12-22 起，新创建的分支必须遵守本规范。已有分支按第 3 节处理。若某任务确有不能套用本规范的长期分支或特殊命名，先取得用户明确同意，并在对应 issue 或交接记录中说明原因和生命周期。

本规范由根 [`AGENTS.md`](../../../AGENTS.md)、[`Bliss.AgentSessionStartup.md`](Bliss.AgentSessionStartup.md) 和 [`worker-kickoff.md`](../../templates/worker-kickoff.md) 入口共同引用；规范更新时同步这些入口。

## 8. 远期目标：受控的 Trunk-Based Development

用户于 2026-12-22 确认，Bliss 的远期分支方向是**受控的 Trunk-Based Development**：`main` 为唯一长期主干，工作通过短生命周期分支和小批量合并进入主干。这是迁移目标，不表示当前已经具备全部门槛。

目标状态：

- `main` 始终可构建、可验证；所有新工作从最新 `main` 创建 `<type>/<issue>-<slug>` 分支。
- 分支寿命按可独立交付的切片衡量，通常以小时或天计，不按 Sprint 计；同一 issue 多轮审查仍在同一分支上完成。
- 大 Epic 拆成可独立合入 `main` 的子票；尚未完成的行为用 feature flag 或等价机制隔离，不再默认建立跨多个 Sprint 的 Epic 集成分支。
- 合入 `main` 需要要求的检查与人工批准；多分支并发时使用 merge queue 或等价机制，确保针对最新 `main` 重新验证后才能合并。
- 发布用 tag 和不可变构建产物标记；只有确实需要维护多个版本时才临时使用 `release/*` 或 `hotfix/*`。
- `integration/*` 和 `develop_networked_move_mgr` 属于迁移期例外；迁移完成后不再作为默认工作方式。

迁移顺序：

1. 先收敛 `main` 与 `develop_networked_move_mgr` 的差异，确定唯一权威主干，不能让两套基线长期并存。
2. 让 `main` 具备可信门禁：受影响范围的构建、测试、审查记录和必要的平台证据；慢验证可以分层，但不能以旧基线或口头结论代替。
3. 把 #27 这类 Epic 继续拆成可独立交付、可合入的子票，逐步减少对长期 Epic 集成分支的依赖。
4. 在并发合并和 CI 成熟后启用 merge queue 或等价门禁，并自动删除已合并源分支。
5. 用分支寿命、合并前落后主干的提交数及冲突率评估迁移效果。

迁移完成前，`#27` 和 `#34` 等在途工作继续按第 5 节及已批准的过渡安排执行，不因本目标中途强切或重写历史。
