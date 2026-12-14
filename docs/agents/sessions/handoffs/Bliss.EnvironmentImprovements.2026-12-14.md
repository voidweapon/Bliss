# Bliss 环境改进交接（2026-12-14）

> 用途：新会话接手「开发环境改进」这条工作流。先读本文件，再按 §4 选一项开工；不要重读全部复盘。
> 分支：`develop_issue_31`，已推送至 `8f01140`（与 origin 同步）。

## 1. 已确认方案

- **会话产物**统一放在 `docs/agents/sessions/{retrospectives,summaries,handoffs}`；`Doc/` 只放项目设计，agent 工作流在 `docs/agents/workflows/`。
- **环境改进候选的唯一事实源**是各复盘条目下的 `**状态（日期）：**` 行；`python3 Tools/Retro/retro_status.py --write` 生成 `STATUS.md`（按优先级/需复核视图，支持 `--open/--priority/--review`）。
- **机械检查**：`Tools/ProjectChecks/check_commit.py`、`check_public_docs.py`、`check_public_api.py`，接入 `.githooks/pre-commit`（warn-only）与 `.NET CI`（error）；本地 hook 未安装，CI 权威。
- **设计/ADR/提问**：`docs/templates/design.md`、`docs/adr/README.md`、`docs/agents/large-task-workflow.md` 的 frontier/四条过滤。
- **预算**：以模型请求数计，基线 + 增量；超限先跑完当前验证步骤（`docs/agents/issue-tracker.md`）。

## 2. 当前状态

- 工作区干净；`core.hooksPath` 为空（hook 未启用）。
- 已关闭 issue：**#58**（机械规范 A+B）、**#62**（ADR 索引）、**#69**（公共 API 守卫）、**#70**（R24.1 测试）、**#71**（Luban 空白）。
- 打开的 issue 见 §4。

## 3. 与已确认方案的偏差

- XML 注释与 API 删除检查是 **diff 启发式**，不是 Roslyn analyzer；跨文件移动、partial 拆分可能需要 allowlist。
- 公共 API 守卫只保护 `Unity/Assets/Scripts/Core/**`；`Model` 可热更新，只 warn。
- 审批密度只做了**测量口径修正**（read-only 自动批准被排除）；Copilot/DSH 配置层未改。
- Scriban 风险已降级（构建期依赖、运行时不加载），升级跟踪 **#68**。

## 4. 未完成项

| issue | 剩余工作 | 备注 |
|---|---|---|
| #68 | Scriban 7.6.0：ProtoGenerator 先行，分析器随后 | 预算 30–60 / 上限 80 |
| #57 | 真实 resume 后验证「首轮读取 ≤3 文件」 | 下次压缩/恢复时观察 |
| #56 | 周期性规范/入口审计 | 月度提醒，首次 2027-01-01 |
| #59 | analyzer 强制「测试 Root 绑定 owner」 | 文档部分已完成 |
| #60 | 子代理只收 diff+摘要、ctags、读取统计 | 工具+文档已完成 |
| #61 | 自动校验实施首轮是否引用设计文档 | 模板与规则已完成 |
| #63 | 下一轮设计会话行为验证（每轮 ≤8、问题指到下游） | 规则已落地 |
| #64 | 决策图（结构化数据 + Mermaid + 引用校验） | 暂缓，先观察几个会话 |
| #65 | 工具自动终止审查、finding 类别标签 | 边际收益表已落地 |
| #66 | 行为验证、spend-guard 技能改造 | 预算段已更新 |
| #67 | Copilot/DSH 权限配置层 | 测量脚本已落地 |
| 12-13-10 | 技能/工具索引不一致 | 尚未开 issue |

## 5. 验证证据

- `Tools/ProjectChecks/tests` 36 项通过；`Tools/CodeReview/tests` 30 项通过。
- R24.1 回归测试通过；临时调换校验/自增顺序会失败（已手工验证并恢复）。
- 三项提交守卫在暂存改动上 0 命中；Luban 生成目录 0 行尾空格、0 EOF 空行。
- CI 新增 commit hygiene / XML / API 三步已随 `8f01140` 推送，待真实 PR 验证。

## 6. 下一步建议

1. **开 PR**（`develop_issue_31` → `main`），观察三项新检查在真实 PR 上的表现；历史提交范围可能触发误报，需要 allowlist 或 `--warn-only`。
2. **#68 Scriban 升级**：ProtoGenerator 先升并 diff 产物，再动分析器。
3. 处理 **12-13-10**（技能/工具索引不一致），或推进 #64。
4. #57 在下次真实 resume 时验证；#56 月度提醒到期执行。

## 7. 常用命令

```bash
# 进度表
python3 Tools/Retro/retro_status.py --write
python3 Tools/Retro/retro_status.py --open
python3 Tools/Retro/retro_status.py --priority 中,低

# 提交守卫（CI 同款）
python3 Tools/ProjectChecks/check_commit.py --staged
python3 Tools/ProjectChecks/check_public_docs.py --staged
python3 Tools/ProjectChecks/check_public_api.py --staged

# 测试
python3 -m unittest discover -s Tools/ProjectChecks/tests -p 'test_*.py'
python3 -m unittest discover -s Tools/CodeReview/tests -p 'test_*.py'

# 生成配置（已接空白规范化）
Tools/Configs/gen_code_json_server.sh
```

## 8. 新会话启动

读本文件 → 从 §4 选一项 → 按对应 issue 的验收映射与预算开工；提交仍走仓库的「展示 Summary/Description → 用户批准」流程。
