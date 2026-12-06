# Docker Development and Testing

## Feasibility and platform boundary

The production Core and WPF projects target net10.0-windows. Core includes NAudio,
Windows Media Foundation, Core Audio COM/process capture and Windows DPAPI; the
native test assembly references WPF and exercises Windows-only components. Running
that solution unchanged in Linux would not prove desktop or WASAPI functionality.
Docker does not replace the native Windows desktop runtime.

A small test-only `MeetingAssistant.Portable.Tests` project targets net10.0 and
links selected actual production files, avoiding a duplicate business implementation
or new backend. It covers models, existing settings serialization, embedded locale
catalogs, post-processing, report evidence/fingerprint/serialization and real temporary
SQLite persistence. The portable test source is also compiled into the Windows
suite to check it against the real Core assembly.

| Operation | Native Windows | Portable Linux test image |
|---|---|---|
| Full WPF solution build and native regression suite | Required | Not supported |
| GUI, taskbar, microphone/process/system capture | Required | Not supported |
| Media Foundation codecs and audible playback | Required | Not supported |
| DPAPI keys and settings/security acceptance | Required | DPAPI deliberately excluded |
| Portable project restore/build | Supported | Configured; actual engine run pending |
| Models, locale parity, transcript post-processing | Supported | Included in portable suite |
| Report grounding/JSON/Markdown and SQLite fixture | Supported | Included in portable suite |
| Token calculations | Integrated Sprint 4A `TokenBudget` | Included in portable suite (`AiOptimizationTests`, 68 cases) |
| Whisper.NET native CPU inference & GGML weights | Supported (`win-x64` native DLLs + `%LOCALAPPDATA%\MeetingAssistant\models`) | Excluded (`Whisper.net.Runtime` & `models/*.bin` never enter portable image) |
| Live OpenAI requests | Separate authorized opt-in verification | No provider implementations, keys or runtime network in this service |

## Image and dependency policy

Dockerfile uses the official `mcr.microsoft.com/dotnet/sdk:10.0` multi-platform
manifest pinned to:

`sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff`

The MCR manifest endpoint returned HTTP 200 and Linux amd64/arm/arm64 entries on
5 December 2026. This verifies a registry manifest, not a downloaded image or
working container. Update the digest deliberately with a successful rebuild/test
when dependencies are refreshed; do not invent a digest. Portable dependencies
use packages.lock.json and Docker restore uses --locked-mode.

The SDK is appropriate for this build/test workload, not a production app-hosting
image. Build networking is needed for MCR/NuGet; test execution is offline. No image
was pulled here because the installed Docker Linux engine endpoint is unavailable.

## Commands

From the repository root, when the existing Docker Linux engine is already available:

```powershell
docker version
docker compose -p meeting-assistant-dev config --quiet
docker compose -p meeting-assistant-dev build portable-tests
docker compose -p meeting-assistant-dev run --rm --no-deps portable-tests
```

The explicit project name isolates this workflow from unrelated Compose projects.
The service has no ports or bind mounts. --rm removes only the run's temporary
container. No global prune, volume cleanup, engine restart or WSL change is needed.
Do not start/restart Docker Desktop on the active user's behalf.

Direct image build is also supported by the configuration:

```powershell
docker build --target portable-tests -t meeting-assistant-portable-tests:local .
```

Prefer the Compose run command so the declared isolation/resource restrictions
are applied. No provider credentials should be passed to this image.

The host equivalent does not require Docker:

```powershell
dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode
dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore
```

The container executes the already-built DLL through dotnet vstest from /tmp;
transient test results, SQLite fixtures and CLI state stay in writable temporary
storage. No build or restore occurs under the runtime read-only filesystem.

## Security and impact limits

- .dockerignore denies all files by default, then permits only specific portable
  production/test/catalog/lock sources and Directory.Build.props. Audio, transcripts,
  SQLite files, local configuration, .env, keys, bin/obj and private folders never
  belong in context. Only the two explicit translation JSON files are allowed.
- Dockerfile copies no key/store/runtime user configuration and includes no DPAPI
  implementation. Windows-protected credentials are neither readable nor needed.
- Execution uses numeric non-root identity 1654:1654, no capabilities, no-new-privileges,
  network_mode none, read-only root and a bounded /tmp tmpfs.
- Compose limits CPU to one core, memory to 768 MiB, processes to 128 and /tmp to
  256 MiB. These limits are configuration, not measured container usage guarantees.
- Provider tests are controlled local fixtures; no external requests are possible
  through the compiled service. Native paid integration tests remain explicit opt-in
  work outside this offline service and require authorized accounts/budget.
- No unrelated containers, images, volumes, Docker contexts or WSL distributions
  were changed by implementation or verification.

## Actual verification and remaining gate

Docker CLI 29.1.3 is installed and context is desktop-linux. Server access failed
because the dockerDesktopLinuxEngine named pipe does not exist. Docker Desktop
was not launched/restarted and no WSL setting was changed. Actual image build and
Linux test execution were not attempted after that feasibility failure and remain
**pending**.

`docker compose -p meeting-assistant-dev config --quiet` succeeded. The pinned
manifest was inspected without a large image pull. All ten portable cases pass
on the Windows .NET 10 host with the net10.0 portable target. This is useful
cross-platform compilation/isolation evidence, but is not Linux runtime evidence.
Run the two Compose build/run commands on an already available Linux Docker engine
and record image digest, exit codes and test results before upgrading acceptance.

## Sprint 2 portable regression update

The portable project now links Audio/AudioIntegrity.cs (pure .NET local structural
checks only) and includes AudioIntegrityTests. The default-deny context adds only
that explicit production source. No capture framework, device, codec, provider
implementation or credentials enter the portable test image. Twenty portable
executions pass on the Windows host with locked restore. Compose config still
passes; Docker version still fails server access at dockerDesktopLinuxEngine.
No image was built or run, no engine was started, and Linux runtime evidence stays
pending. Existing Dockerfile, pinned digest and isolation controls are preserved.

## Sprint 3.1 local-first portable update

- `.dockerignore` keeps its default-deny allowlist (excluding `.worktrees/`, `.tmp/`, and `artifacts/`) and explicitly blocks local model artifacts (`**/models/`, `**/*.bin`, `**/*.onnx`, `**/*.download`). Native `Whisper.net.Runtime`, `WhisperLocalProvider`, `LocalModelManager`, WPF, WASAPI, Media Foundation, and DPAPI remain excluded from the Linux portable container.
- `compose.yaml` removes the obsolete `SONIOX_API_KEY` environment entry while retaining `network_mode: none`, `read_only: true`, non-root `1654:1654`, dropped capabilities, and CPU/memory/PID limits.
- `MeetingAssistant.Portable.Tests` links the updated `IAsyncSttProvider`, `MeetingRepository` (including `AssignSegmentSpeakerAsync`), `TranscriptPostProcessor`, `AppText`, `tr-TR.json` / `en-US.json`, and Sprint 4A `Analysis` sources. Locked host restore and **99 portable tests** pass on `.NET 10.0.404`; `docker compose -p meeting-assistant-dev config --quiet` validates cleanly, while actual container execution remains **BLOCKED** because `dockerDesktopLinuxEngine` is not running on the active host.
