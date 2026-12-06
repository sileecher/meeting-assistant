# Application Localization

## Scope and architecture

Supported UI languages are tr-TR and en-US; the default is Turkish. Core embeds
`Localization/tr-TR.json` and `en-US.json`, each with **378** matching nonempty UTF-8 keys (including Sprint 3.1 `Local.*` model, runtime, privacy, and manual speaker attribution keys; all obsolete `Soniox*` keys removed).
AppText provides centralized catalog lookup, message formatting and explicit UI
culture. WPF LocalizationService applies that catalog as a dynamic ResourceDictionary,
updates culture-bound values and raises a local presentation event. No duplicated
views, localization server, provider request or runtime AI translation is involved.

Static XAML text uses DynamicResource. C# validation, capture/pipeline/provider
message envelopes, status/source names and dialogs use AppText.Get/Format.
Numbered Message keys are stable identifiers, not values to renumber during edits.
Report output and domain language recognition lexicons are intentionally independent:
report-language headings remain controlled by stored report language, and filler/
weekday lexicons are speech data rather than UI labels.

AppText also recognizes application-owned historical message templates when
relocalizing a displayed error/status. It keeps captured arguments verbatim, so
speaker names, meeting titles, filenames and provider-supplied details are not
translated. Unknown external/OS exception details remain in the language supplied;
this is not an AI translation feature or a rewrite of stored errors. More specific
message envelopes take precedence over generic speaker labels.

## Settings and persistence

Settings contains Appearance and Language / Application Language (Turkish labels:
Görünüm ve Dil / Uygulama Dili), with the self-named options Türkçe and English
rendered using their proper native characters. Changes apply and save immediately,
without restart, through the existing AppSettings JSON infrastructure.

ApplicationLanguage is separate from PreferredLanguage. Older settings without
ApplicationLanguage default to tr-TR even when their live/speech preference is en.
Only supported full language codes are accepted; missing/unsupported values fall
back to Turkish. Existing known settings remain serialized. Save failure retains
the previous preference/culture and shows a localized error. The legacy settings
save implementation is not redesigned into a database or new configuration system.

The four active language concepts remain independent:

1. `ApplicationLanguage`: application-owned UI and presentation culture (`tr-TR` / `en-US`).
2. `PreferredLanguage`: local Whisper transcription language (`auto`, `tr`, or `en`).
3. Original transcript language/text: stored source speech data (plus any historical `segment_translations`), never rewritten when switching UI language.
4. `ReportLanguageIndex`: selects Turkish or English projections from the stored bilingual OpenAI report.

Changing UI language preserves CurrentPage, meeting title, search/filter IDs,
unsaved speaker names, fixture active state and report selection. It rebuilds local
projections only, without reloading the database or starting/stopping a capture.
Dates use the selected culture's short date pattern; display numbers use culture
formatting. JSON/domain serialization and analysis fingerprints remain invariant.
Stable history/assignee filter identifiers are distinct from translated labels.

## Native dialogs and accessibility

Views, settings labels, captions, action buttons, consent text, status/source names,
empty/error/loading messages, confirmations and automation names resolve through
the catalogs. Application-owned confirmation/notification windows use localized
buttons instead of OS-dependent Yes/No controls. File dialog titles/filters are
localized; native Windows file-dialog chrome follows the installed OS language.
Device/application names, paths and API identifiers remain original values.

Language switching on an actual ongoing WASAPI session and complete keyboard/
screen-reader/native-dialog operation still require manual acceptance. The tests
use offscreen, non-activating Windows and do not inject desktop input.

## Adding or maintaining translations

1. Keep the exact same keys in both JSON catalogs. Add descriptive Ui/domain keys
   or retain stable existing Message identifiers; never use translated text as an ID.
2. Translate application-owned wording, retaining format placeholders and their
   formats exactly. Do not translate user text or provider/API identifiers.
3. Use DynamicResource in XAML and AppText.Get/Format in C#. Use culture-observing
   MultiBindings for converters whose input value does not change with the language.
4. Run native and portable tests. Missing, empty, mismatched and referenced unknown
   keys fail verification. Inspect both offscreen language renders for layout issues.
5. A future third language must extend normalization, embedded catalog selection,
   selector options, parity tests and Docker's explicit catalog allowlist together.
   Current implementation deliberately supports only the two required cultures.

## Executed regression evidence

PortableBehaviorTests checks key/placeholder parity, missing keys, fallback, old
settings compatibility, JSON preference round-trip, localized validation/messages,
culture number formatting, untouched names/content and invariant report fingerprints.
BrandingIntegrationTests validates referenced XAML/C# resource keys. Extended T19
checks real WPF resource replacement, retained navigation/input/filter/fixture
recording state, report/speech independence, culture-aware dates, settings write
failure and zero calls at report, batch-STT and realtime-provider boundaries.
Fixtures use an isolated database/settings directory and empty in-memory secrets.
Production startup/recovery is explicitly suppressed; fixture files are cleaned up.

Screenshots under `docs/screenshots/sprint-1-1` are actual offscreen WPF renders of
isolated fixture content in both languages, including settings and confirmation
windows. They are not recordings, live-provider output or interactive shell evidence.

Settings discovery-path regression: loading from a settings file retains that
file as the save target even if DataDirectory redirects audio/database storage.
An isolated temporary-file load/save/reload test verifies language persistence
and unchanged provider options; no production data relocation is performed.

Sprint 2 adds localized integrity/recovery/source/storage/finalization messages and
provider-policy disclosure. Recording.* envelopes also relocalize at runtime.
Regression assertions check Turkish characters and equivalent errors after a
culture switch; no report, transcription or device call is needed for translation.

Message-envelope regexes are cached and prefix-filtered. Messages exceeding 8192
characters are preserved as external content; bounded matching timeouts leave an
envelope unmatched instead of interrupting the language switch or recording.

## Sprint 3.1 UTF-8 repair and local-first catalog update

During Sprint 3.1 migration, a helper script read UTF-8 files using the Windows default single-byte codepage, briefly introducing UTF-8 mojibake. All affected JSON catalogs and C# files were restored and verified with strict UTF-8 decoding (`UTF8Encoding(false, true)`), checking for zero `U+FFFD` replacement characters, zero mojibake sequences, and zero `letter?letter` ASCII substitutions across all **378** matching `tr-TR` and `en-US` keys.

Obsolete Soniox error/status keys were removed and replaced by `Local.*` keys (`Local.Model`, `Local.Language`, `Local.Auto`, `Local.Device`, `Local.Cpu`, `Local.CpuFallback`, `Local.MissingModel`, `Local.InvalidModel`, `Local.DiskFull`, `Local.Loading`, `Local.RuntimeFailure`, `Local.ManualSpeakers`, `Local.Progress`, `Local.Privacy`, `Local.Download`, `Local.Delete`, `Local.DeleteConfirm`, `Local.Installed`, `Local.NotInstalled`, `Local.Downloading`, `Local.DownloadCancelled`, `Local.DownloadFailed`, `Local.Gpu`, `Local.Transcribe`, `Local.ReviewFirst`, `Local.RuntimeUsed`, `Local.SpeakerName`, `Local.AssignSpeaker`). `AppText.TranslateMessage` also relocalizes `Local.*` status/error envelopes and nested `Local.*` reasons inside `Message040`/`Message041` when switching between Turkish and English at runtime.
