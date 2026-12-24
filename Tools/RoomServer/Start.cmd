@echo off
setlocal
cd /d "%~dp0"
if not exist "Argyrea.RoomServer.exe" (
  call Build.cmd
  if errorlevel 1 (
    pause
    exit /b 1
  )
)
start "" "%~dp0Argyrea.RoomServer.exe"
