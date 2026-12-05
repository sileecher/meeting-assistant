# Mandatory workspace boundary

The project root is `C:\Users\Admin\Desktop\meeting-assistant`.
All project-related development must remain within this directory. These rules
apply to all future sprints, integration tasks, builds, tests, and parallel
workstreams.

- Do not create project folders outside the repository, additional folders on
  the Desktop, sibling repositories or worktrees, temporary project files outside
  the repository, or duplicate project copies outside the repository.
- Do not modify unrelated files or directories.
- When isolated Git worktrees are required, place them under
  `.worktrees/<branch-name>/` within this repository.
- Use `.tmp/` for temporary project files and `artifacts/` for generated build
  and verification artifacts. Keep these directories and `.worktrees/` excluded
  in `.gitignore` and `.dockerignore` where appropriate.
- Standard SDK installations, system-managed caches, and existing application
  runtime storage are exempt. Do not relocate or modify them unnecessarily.

## Existing external worktrees

- Inspect previously created external worktrees before considering migration.
- Do not delete, move, or modify active worktrees while other development
  sessions are running.
- Once their development tasks are complete and all changes are safely
  committed, migrate existing external worktrees into the repository's internal
  `.worktrees/` directory using appropriate Git worktree operations.
- Preserve all committed and uncommitted work. Never use destructive cleanup
  commands.
- A missing worktree directory or a prunable registration is not evidence that
  its task is complete or that all work is safely committed. Preserve such
  registrations and branches until their state can be established.

Continue authorized work within this boundary without creating additional
external project directories.

## Permanent implementation reporting policy

Future implementation reports must record the starting baseline, scope and
architectural decisions, meaningful file inventory, requirement traceability,
defects and fixes, actual verification commands/results, security and API usage
review, remaining blockers, reproducible manual acceptance checklist, and an
evidence-based readiness verdict. Separate implementation, automated tests,
hardware/live-provider acceptance, Docker execution, and production readiness.
Never report an unexecuted check as passing or mocked evidence as live acceptance.
