param([ValidateSet('full','detail','settings','dialogs','layout','import','coverage','rows','ownership','grid','inference','boundary','navigation','capture','validation')][string]$Stage='full', [string]$RunName='final')
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Set-Location -LiteralPath $root
if ((git branch --show-current) -ne 'sprint6g') { throw 'Run this sprint harness on sprint6g.' }
if ($RunName -notmatch '^[a-zA-Z0-9._-]+$') { throw 'RunName must be a simple directory name.' }
$output=Join-Path $root "artifacts/sprint-6g.4/$RunName"
if (Test-Path -LiteralPath $output) { throw 'Use a new RunName to preserve previous evidence.' }
New-Item -ItemType Directory -Path $output | Out-Null
$env:DOTNET_ROOT=Join-Path $env:LOCALAPPDATA 'MeetingAssistant/dotnet'
$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
$env:TEMP=Join-Path $root '.tmp/test-temp'; $env:TMP=$env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
$sdk=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$publish=Join-Path $output 'publish'
$harness=Join-Path $output 'harness'
& $sdk publish src/MeetingAssistant.Wpf -c Release -r win-x64 --self-contained false -p:RestoreLockedMode=true -o $publish *> (Join-Path $output 'publish.log')
if ($LASTEXITCODE -ne 0) { throw 'Release publish failed; see publish.log.' }
& $sdk publish tools/UiAutomation -c Release -r win-x64 --self-contained false -p:RestoreLockedMode=true -o $harness *> (Join-Path $output 'harness-build.log')
if ($LASTEXITCODE -ne 0) { throw 'Harness publish failed; see harness-build.log.' }
$env:MEETING_ASSISTANT_QA_STAGE=if ($Stage -eq 'full') { '' } else { $Stage }
& (Join-Path $harness 'UiAutomation.exe') (Join-Path $publish 'MeetingAssistant.Wpf.exe') $output
$result=$LASTEXITCODE
Write-Output "UI automation exit=$result; evidence=$output"
exit $result
