# Meeting Assistant Branding

## Original mark and source

The mark was constructed for this repository: a flat blue conversation bubble,
five white audio bars and a short transcript line. It contains no letters,
framework symbols, external images or third-party logo components. Its primary
color is the existing #2563EB. Transparent surroundings work on light/dark surfaces;
the dark-background SVG adds a subtle light outline. Small ICO sizes use three
bars and omit the transcript line to retain clarity.

Assets are in `src/MeetingAssistant.Wpf/Assets/Branding`:

| File | Purpose |
|---|---|
| logo.svg | Editable original SVG geometry |
| logo-light.svg | Transparent light-surface variant |
| logo-dark.svg | Transparent dark-surface variant |
| Logo.xaml | Native WPF DrawingImage resource BrandLogo |
| app-icon-512.png | Transparent RGBA 512 x 512 PNG |
| app-icon-256.png | Transparent RGBA 256 x 256 PNG |
| app-icon-128.png | Transparent RGBA 128 x 128 PNG |
| app.ico | PNG-backed 16/24/32/48/64/128/256 Windows icon frames |

The source geometry and bitmap/ICO export are reproducible with the Windows
PowerShell/System.Drawing script:

```powershell
./scripts/Generate-Branding.ps1
```

No AI image service, raster editor, network asset or extra production dependency
is needed. The generator contains the geometric master; coordinate changes should
be made there and regenerated consistently. SVG remains directly editable; keep
its native WPF geometry and exports aligned when making manual changes.

## Actual integration

- The persistent sidebar and Settings branding card use the native DrawingImage.
- The settings editor uses the same vector mark.
- MainWindow, SettingsWindow, FloatingCaptionWindow and ConfirmationDialog set
  Window.Icon to the embedded app.ico resource.
- MeetingAssistant.Wpf.csproj sets ApplicationIcon, embedding the ICO in the
  actual native executable/apphost. These resources supply the Windows taskbar
  and Alt+Tab icon paths; their actual shell presentation remains a manual check.
- PNG/ICO resources compile into WPF output; SVG content is copied to build and
  publish output. Logo.xaml is compiled as a WPF resource.
- README uses the original local vector. There was no About screen to update.

Product name stays Meeting Assistant. Default generic executable/window icons
are replaced through normal project/window configuration. No runtime metadata is
changed to hide the framework; developer diagnostics may still name .NET/WPF.
Do not recolor arbitrary framework/runtime binaries or clear the user's icon cache.

## Verification

BrandingIntegrationTests checks SVG/native/PNG/ICO existence, RGBA PNG dimensions,
project icon configuration, every window icon reference and all seven executable
PE icon resources byte-for-byte against the ICO payloads. Offscreen native WPF
renders show sidebar/settings marks in both languages. A Release publish to an
isolated temporary directory checks distribution asset inclusion.

Foreground titlebar/taskbar/Alt+Tab, icon cache refresh and real high-DPI Windows
shell review are pending because the PC is actively used. PE resource inspection
and offscreen fixtures are not claims of interactive shell verification.
