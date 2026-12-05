# Sprint 1.1 offscreen WPF evidence

These PNGs render the actual implemented WPF visual tree with isolated test data.
`fixture-*` primary views are Turkish; `english-*` primary views are English.
`tr-TR-settings-dialog` / `en-US-settings-dialog` and the confirmation PNGs show
localized secondary windows. The mark is the actual native DrawingImage resource.

The recording view uses a fixture state flag and zero captured audio. These are
not real meetings, paid API responses, hardware recordings or Windows shell captures.
Original Turkish fixture meeting titles/speech/names remain unchanged in English
UI renders, and report content retains its independent report language.

Windows are placed offscreen with ShowActivated=false and ShowInTaskbar=false.
The test Application explicitly suppresses production startup/recovery. It uses
empty in-memory secrets and report/STT/live provider spies. No desktop input or
foreground activation is used by the final fixture harness.

Names ending `1024-100/125/150` are a 1024 x 768 logical window rendered at
96/120/144 DPI, excluding the native frame. They are raster checks, not OS DPI
changes. Real keyboard/screen reader, taskbar/Alt+Tab and device verification remain
manual gates. The existing parent-folder fixtures are historical earlier UI evidence.

Regenerate on Windows with .NET 10:

```powershell
$env:MEETING_ASSISTANT_UI_ARTIFACTS = Join-Path (Get-Location) 'docs/screenshots/sprint-1-1'
dotnet test MeetingAssistant.sln -c Release --filter PresentationIntegrationTests
```
