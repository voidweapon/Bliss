# Issue tracker: GitHub

Issues and specs for this repository live in GitHub Issues. Use the `gh` CLI for issue operations; infer the repository from `git remote -v`.

## Conventions

- Create an issue with `gh issue create --title "..." --body "..."`. Use a heredoc for multi-line bodies.
- Read an issue with `gh issue view <number> --json number,title,body,labels,comments`.
- List issues with `gh issue list --state open --json number,title,body,labels,comments`.
- Comment with `gh issue comment <number> --body "..."`.
- Add or remove labels with `gh issue edit <number> --add-label "..."` or `--remove-label "..."`.
- Close an issue with `gh issue close <number>`; add an explanation with `gh issue comment` first.
- Represent parent-child work using GitHub sub-issues where available. Otherwise, add `Part of #<parent>` to the child issue body.
- Represent blocking with GitHub issue dependencies where available. Otherwise, add `Blocked by: #<number>` to the blocked issue body. A ticket is unblocked when all blockers are closed.

## Associating implementation commits

When implementing a numbered issue, include its reference (for example, `#123`) in the commit message so GitHub links the pushed commit to the issue. Keep the issue open unless closure is explicitly requested: do not use closing keywords such as `Fixes`, `Closes`, or `Resolves` in commit messages or pull request descriptions.

## Completion gate

Apply this gate before an issue-related handoff, commit approval request, or completion claim:

1. Re-read the current issue acceptance criteria, required dependencies, and any explicitly agreed scope changes. If a criterion is ambiguous, obtain clarification before treating it as satisfied.
2. Account for every criterion in a delivery checklist. Split compound criteria when their parts have different outcomes. For each item, cite the implementation location and the relevant verification evidence, including the command or test, result, and platform where applicable.
3. Use one status per item: **verified** (implemented and required verification passed), **implemented, unverified**, **not implemented**, or **blocked** (state the blocker). A code inspection may be evidence for a structural requirement; it does not prove runtime behavior. Required negative, concurrency, timeout, failure, and platform cases need their own applicable evidence.
4. Check the final patch against the required review findings and verification results. Resolve findings that contradict acceptance criteria, or record them as remaining gaps. Evidence must apply to the delivered code; after a relevant change, repeat the affected verification and review.
5. Claim the issue complete only when every current criterion is verified and no acceptance-blocking finding remains. Otherwise report **partial delivery** and list the remaining work, blockers, and required verification.

Use this checklist shape in the handoff or PR body; do not create a separate tracking document for each issue:

| Acceptance criterion | Status | Implementation and verification evidence / remaining gap |
|---|---|---|
| One independently assessable requirement | One status above | Source location; verification result and platform, or the specific missing work |

Build success, an unrelated green suite, a running process, or historical test results cannot substitute for the behavior a criterion requires. In particular, distinguish Server in-process tests from real-process/network verification, and Unity script compilation from tests, Player builds, and runtime verification. An unavailable environment leaves the affected item unverified or blocked.

**Partial commits are allowed with explicit approval.** State their scope and outstanding criteria before requesting approval; approval to commit is not acceptance of the whole issue, permission to waive criteria, or permission to close it. Deferring a requirement to a follow-up issue does not satisfy it: obtain explicit agreement to change the scope and record that decision in the issue before using the revised criteria.

Completion and closure are separate decisions. Even when the gate passes, close the issue only when explicitly requested, using the existing issue-comment convention above. An explicit request to cancel or close incomplete work must be recorded as such, not described as verified completion.

## Pull requests as a triage surface

**PRs as a request surface: no.** Pull requests are not triaged as feature requests by default.

## Publishing specs

When a skill says to publish a spec to the issue tracker, create a GitHub issue.
