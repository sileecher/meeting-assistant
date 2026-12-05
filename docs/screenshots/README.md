# WPF verification renders

`fixture-*.png` files render the actual implemented WPF controls offscreen using
the presentation integration test. The meeting/report data is an isolated test
fixture, not a real meeting and not production seed data. `fixture-active-no-device`
checks recording presentation and navigation using test state, with no microphone
capture. No screenshot is evidence of successful device capture or cloud AI.

Names ending `1024-100`, `1024-125`, and `1024-150` refer to a 1024 × 768 logical
window rendered at 96, 120, and 144 DPI. Image dimensions exclude the native
window frame. These are raster scaling checks, not Windows display configuration
changes. The test window is placed offscreen and never activated.

Regenerate with a .NET 10 SDK:

```powershell
$env:MEETING_ASSISTANT_UI_ARTIFACTS = Join-Path (Get-Location) 'docs/screenshots'
dotnet test MeetingAssistant.sln -c Release --filter PresentationIntegrationTests
```
