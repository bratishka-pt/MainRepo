@echo off
setlocal
cd /d "%~dp0"
set "output=%~dp0..\..\..\Assets\StreamingAssets\ArgyreaPortal"
dotnet build Argyrea.Portal.csproj --configuration Release --nologo "-p:RestoreConfigFile=%~dp0NuGet.Config"
if errorlevel 1 exit /b 1
if not exist "%output%" mkdir "%output%"
for %%F in (Argyrea.Portal.dll Argyrea.Portal.deps.json Argyrea.Portal.runtimeconfig.json) do (
    copy /Y "bin\Release\net10.0\%%F" "%output%\%%F" >nul
    if errorlevel 1 exit /b 1
)
