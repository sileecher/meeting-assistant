# Meeting Assistant UI design system

The application remains a native WPF desktop application. Resources live in
`src/MeetingAssistant.Wpf/Resources`; the existing singleton MainViewModel owns
the session independently of the visible page.

## Foundations

| Token | Value |
|---|---|
| Background | `#F6F7FA` |
| Surface | `#FFFFFF` |
| Accent / hover | `#2563EB` / `#1D4ED8` |
| Primary / secondary text | `#172033` / `#64748B` |
| Border | `#E2E8F0` |
| Success / warning / error | `#15803D` / `#B45309` / `#DC2626` |
| Selected navigation | `#EAF1FF` |

Typography uses Segoe UI Variable with Segoe UI fallback. Page, section, card,
body, and secondary text sizes are 26, 18, 15, 14, and 12 WPF units. Spacing
uses multiples of four, usually 8, 12, 16, and 24. Cards and controls have small
four-unit corners. Navigation icons are monochrome Path geometry.

## Resource dictionaries

| Dictionary | Responsibility |
|---|---|
| Colors.xaml | Semantic brushes |
| Typography.xaml | Font and heading styles |
| Buttons.xaml | Primary, secondary, destructive, icon buttons |
| Inputs.xaml | Text/search/password inputs and flat ComboBox templates |
| Cards.xaml | Information cards and status badges |
| Tables.xaml | Virtualized lists, data tables, tab navigation |
| Navigation.xaml | Persistent navigation selection and interaction states |
| States.xaml | Empty, loading, error presentation |
| Core Localization/tr-TR.json and en-US.json | Shared embedded UI/message catalogs applied through DynamicResource |
| Assets/Branding/Logo.xaml | Original native vector mark |

Native Windows confirmation dialogs are used for irreversible speaker merging.
Button templates expose hover, press, disabled, and keyboard focus states.
ComboBoxes, tabs, and navigation have explicit focus and selection feedback;
text inputs retain native editing and keyboard behavior. Controls have accessible
names or visible labels. Transcripts and history use recycling ListBoxes.

## Layout and navigation

The sidebar is 220 units, reduced to 176 below an 1100-unit window width.
The minimum window size is 680 × 480 units. Main content uses star-sized Grids,
wrapping action rows, and bounded scrolling. Setup, home, settings, and reports
scroll vertically. History, tasks, transcripts, and evidence retain bounded list
viewports. Recording remains available through a persistent return-to-recording
banner. Opening another meeting during capture returns to the active session;
the existing session/detail model does not load a second meeting while recording.

Settings preserve the existing modal save/cancel boundary. The Settings page
shows providers, storage, and advanced diagnostics; the edit dialog groups all
existing editable settings. Its maximum size respects the current work area.

## Data presentation

All dashboard counts, recent meetings, and tasks originate in SQLite. A ready
report count means a stored, readable latest report, including drafts whose
transcript has since changed. Tasks are extracted items, with no completion
checkbox or invented completion state. Missing assignees and dates read
“Belirtilmedi”. Durations are shown only when recorded; dates use the selected UI culture’s short date format.

Reports project the BilingualMeetingReport fields into seven sections. Action
items use a four-column table. A language selector and optional side-by-side
comparison use the same stored object. Unverified statements, evidence quotes,
source segment IDs, and stale report warnings remain visible. Report text is
always labeled as an AI draft.

Progress comes from JobOrchestrator states and messages. Unknown progress uses
an indeterminate bar. Audio meters use capture health events, and elapsed time
uses a monotonic stopwatch started when capture starts.

## Branding and localization

The original speech/waveform mark uses the existing blue and a white waveform,
with transparent surroundings and a dark-background SVG variant. Sidebar/settings
use BrandLogo, all windows set the embedded ICO and the executable embeds seven
icon sizes. See [branding](BRANDING.md) for actual source/export locations.

AppText embeds matching tr-TR/en-US catalogs; LocalizationService applies a dynamic
ResourceDictionary and refreshes local presentation values. Settings exposes
Appearance and Language / Application Language with immediate persisted changes.
Views are shared; translated labels are independent of stable filter IDs, speech
configuration, original meeting content and the stored report language selector.
No runtime AI translation is used. See [localization](LOCALIZATION.md) for key,
formatting, persistence, invariant data and native-dialog boundaries.

Message, error, status, consent and accessibility wording is resource-based.
Report-language headings use the existing bilingual report selection. Stored
user titles, names, transcripts, paths and provider details are not translated.
Custom native WPF confirmation/notification controls have localized action buttons.
OS file-dialog chrome still follows Windows language while supplied filters/titles
follow UI language. Complete keyboard/DPI/device acceptance remains manual.
