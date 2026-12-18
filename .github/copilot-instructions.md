# Copilot instructions

Repository rules for all agents live in these documents; read them before acting:

1. [AGENTS.md](../AGENTS.md) — navigation, startup and commit workflow.
2. [issue-tracker.md](../docs/agents/issue-tracker.md) — issue conventions, acceptance map, budgets, completion gate.
3. [Bliss.CommitProtocol.md](../docs/agents/workflows/Bliss.CommitProtocol.md) — issue title/body template, commit message format, approval format, partial and slice commits.
4. [CODING_STANDARDS.md](../CODING_STANDARDS.md) — code rules.

Do not create commits without the user's explicit approval; request it with the format in the commit protocol. Do not close issues unless explicitly asked.

Do not add defensive checks or assumptions without a triggerable path or contract basis just to satisfy review; record them as assumptions or risks in the 未覆盖 / 下一步 section of the approval request instead.

For issue implementation, if the `spend-guard` skill is available in the current Copilot session, use it automatically: mark a baseline before the first implementation action, query status at the budget checkpoints, and settle at task end; record the result or why it is unavailable in the issue delivery notes. Keep model requests as the authoritative budget unit and treat spend-guard credits as an auxiliary reading. See [issue-tracker.md](../docs/agents/issue-tracker.md#task-budget-and-checkpoints).
