# Copilot instructions

Repository rules for all agents live in these documents; read them before acting:

1. [AGENTS.md](../AGENTS.md) — navigation, startup and commit workflow.
2. [issue-tracker.md](../docs/agents/issue-tracker.md) — issue conventions, acceptance map, budgets, completion gate.
3. [Bliss.CommitProtocol.md](../docs/agents/workflows/Bliss.CommitProtocol.md) — issue title/body template, commit message format, approval format, partial and slice commits.
4. [CODING_STANDARDS.md](../CODING_STANDARDS.md) — code rules.

Do not create commits without the user's explicit approval; request it with the format in the commit protocol. Do not close issues unless explicitly asked.

Do not add defensive checks or assumptions without a triggerable path or contract basis just to satisfy review; record them as assumptions or risks in the 未覆盖 / 下一步 section of the approval request instead.
