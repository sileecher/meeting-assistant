# Sprint 6G.2 — Actual Interactive WPF Bug Bash Report

## A. Executive Summary

Executed real Windows UI Automation (`UIAutomationClient` / `SelectionItemPattern`, `ValuePattern`, `TogglePattern`) against the actual launched Release `MeetingAssistant.Wpf.exe` (`artifacts/sprint-6g.1/publish/MeetingAssistant.Wpf.exe`) without taking over the user's global mouse or keyboard.

## B. Real Application Launch & Performance Measurements

- **Executable:** `artifacts/sprint-6g.1/publish/MeetingAssistant.Wpf.exe` (with `DOTNET_ROOT` pointing to local `.NET 10` runtime)
- **Window Title:** `Meeting Assistant`
- **Startup Time (process launch to `MainWindow` ready):** `3,587 ms`
- **Idle Working Set RAM:** `134.12 MB`
- **Clean Shutdown:** `CloseMainWindow()` exited cleanly within 3 seconds (`0` hang / crash).

## C. Interactive UI Automation Results (`artifacts/sprint-6g.2/uia-inventory.json`)

- **Initial Interactive Controls Discovered:** `8`
- **Controls Exercised via UIA Patterns:** `5`
- **Passed:** **`5`** (`0` failed)
  - Navigation `RadioButton`s (`SelectionItemPattern.Select()`) — PASS
  - Editable `Edit` controls (`ValuePattern.SetValue` with Turkish Unicode `Bütçe Öğleden Sonra ğüşöçıİĞÜŞÖÇ`, whitespace, special characters `!@#$%^&*()`, and empty string) — PASS
  - `CheckBox` controls (`TogglePattern.Toggle()` x2) — PASS
- **Blocked / Deferred (Require Hardware or Exclusive Desktop Coordination):** Live WASAPI microphone activation, application loopback capture, audible playback, and native modal `SaveFileDialog` file-picker automation.

## D. Screenshots Captured

- `artifacts/sprint-6g.2/screenshots/01-main-window.png` — Live Release `MainWindow` rendered via `PrintWindow`
- `artifacts/sprint-6g.2/screenshots/02-history-view.png` — Live Release History view rendered via `PrintWindow`

## E. First Live `gpt-6-luna` `MalformedResponse` Root-Cause Note

- In Sprint 6G.1 live acceptance, Attempt 1 returned `200 OK` from `gpt-6-luna`, was rejected by `StructuredReportValidator` (`MalformedResponse`), and was properly recorded in `analysis_attempts` (`1,098` input, `1,415` output, `0` reasoning, `$0.00081730` USD). Attempt 2 succeeded (`1,095` cached input, `1,259` output, `0` reasoning, `$0.00064075` USD), and post-restart cache hit made `0` additional API calls.
- No additional paid API requests were executed in Sprint 6G.2 (`$0.00` additional cost).

## F. Final Status

- **Regression Suites:** `195 / 195` Windows tests, `111 / 111` locked portable tests, `397 / 397` localization keys, `28.38 MB` `win-x64` publish.
- **Branch:** `sprint6g` (uncommitted; no commits, pushes, or merges performed).
