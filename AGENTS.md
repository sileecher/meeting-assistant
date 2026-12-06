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

## Mandatory initial repository inspection

- At the beginning of every task, inspect the actual repository state (`git status`, current branch, `HEAD`, commit ancestry, untracked/modified files, SDK versions, and build/test state) before making edits or planning work.
- Treat historical sprint reports and audit documents as point-in-time records rather than assumptions about the current working tree. Preserve uncommitted work unless explicitly instructed otherwise.

## Active computer and credential safety rules

- Assume the user is actively using this computer during development sessions.
- Never move the mouse, simulate keyboard input, steal window focus, launch foreground GUI automation, activate the microphone, capture live system/application audio, or play audible test output unless explicitly authorized for a dedicated manual session.
- Never restart Windows or Docker Desktop, alter system-wide firewall/network settings, modify unrelated WSL distributions or Docker containers, terminate unrelated processes, install GPU drivers, run uncontrolled CPU/GPU stress tests, or perform unnecessary large downloads.
- Never make paid external API calls during automated development/testing, modify production user databases (`%LOCALAPPDATA%\MeetingAssistant\meetings.db`), or log/expose stored credentials. Use synthetic fixtures, public licensed speech samples, isolated temporary databases, and non-activating offscreen WPF windows.

## Permanent approved project architecture

- **Approved stack:** Native Windows desktop application in C# / .NET 10 (`net10.0-windows`), WPF/XAML, MVVM, WASAPI and Process Loopback, Windows Media Foundation, `Whisper.NET` (`Whisper.net` + `Whisper.net.Runtime` CPU baseline; optional GPU acceleration only when genuinely verified safe), local anonymous speaker diarization when technically verified with manual per-segment speaker attribution as fallback, SQLite WAL for local persistence, OpenAI exclusively for explicitly authorized post-transcript analysis, Turkish (`tr-TR`) and English (`en-US`) UI localization, original branding/Windows icon, and portable `net10.0` / Docker test support.
- **Target data flow:** `WASAPI / Audio Import -> Local Audio Validation -> Local Audio Preparation -> Whisper.NET Local Inference -> Local Speaker Attribution -> Canonical Transcript -> SQLite Persistence -> Local Transcript Review -> Explicit OpenAI Analysis -> Structured Meeting Report -> Local Presentation and Export`.
- **Prohibited components:** Do **not** reintroduce Soniox in any form (optional, fallback, batch, live, or translation). Do **not** introduce WhisperX, Python workers, FastAPI, web backends, Electron, additional cloud transcription or cloud diarization APIs, external translation APIs, RAG, vector databases, AI agents, or local LLM infrastructure.
- **Privacy and authorization boundaries:** Raw meeting audio must never leave the local computer. Model downloads require explicit user setup action and SHA-256 verification. After model installation, transcription works offline without any API key. OpenAI is the sole external inference service and may receive only compact included transcript text and meeting context after explicit user action.

## Permanent implementation reporting policy

Future implementation reports must record the starting baseline, scope and
architectural decisions, meaningful file inventory, requirement traceability,
defects and fixes, actual verification commands/results, security and API usage
review, remaining blockers, reproducible manual acceptance checklist, and an
evidence-based readiness verdict. Separate implementation, automated tests,
hardware/live-provider acceptance, Docker execution, and production readiness.
Never report an unexecuted check as passing or mocked evidence as live acceptance.

Every subsequent sprint report must explicitly include:

- Starting repository state (branch, `HEAD`, working tree, SDK, baseline tests, blockers).
- Architecture and technical decisions.
- File-by-file change inventory.
- Requirement traceability and status accounting (active, retired, superseded).
- Defects, root causes, fixes, regression tests, and residual risks.
- Actual verification evidence (distinguishing test doubles from real inference/hardware).
- Security, privacy, and external API usage accounting.
- Local resource consumption (CPU threads, duration, RTF, memory, model storage) when relevant.
- Build, publish, native runtime, and Docker delivery evidence with exact commands and exit codes.
- Remaining limitations and blockers.
- Reproducible manual acceptance criteria (flagging any potentially paid or hardware step).
- Evidence-based GO / CONDITIONAL GO / NO-GO readiness verdicts. Short optimistic completion summaries are insufficient.

## Commit & Pull Request Standards
- Use Conventional Commits (`feat(scope): ...`, `fix(scope): ...`, `docs: ...`, `test: ...`) with a clear imperative subject line.
- Include a concise commit body summarizing: scope of changes, verification evidence (exact test counts, build/publish results), known limitations, and linked report path when applicable.
- Pull request descriptions must state: objective, summary of changes, exact verification commands/results, privacy/security impact, and explicit known limitations (never claim unexecuted live API or long-duration tests).
