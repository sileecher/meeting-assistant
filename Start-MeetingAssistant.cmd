@echo off
setlocal
set "DOTNET=dotnet"
if exist "%LOCALAPPDATA%\Microsoft\dotnet\sdk\10.0.*" (
    set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
    set "DOTNET_ROOT_X64=%LOCALAPPDATA%\Microsoft\dotnet"
)

"%DOTNET%" build "%~dp0src\MeetingAssistant.Wpf\MeetingAssistant.Wpf.csproj" -c Release --nologo
if errorlevel 1 (
    echo Derleme basarisiz. .NET 10 SDK ve yukaridaki hata bilgilerini kontrol edin.
    exit /b 1
)
start "" "%~dp0src\MeetingAssistant.Wpf\bin\Release\net10.0-windows\MeetingAssistant.Wpf.exe"
