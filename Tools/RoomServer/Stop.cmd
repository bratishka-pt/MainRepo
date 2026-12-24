@echo off
setlocal
cd /d "%~dp0"
if exist "Argyrea.RoomServer.exe" "%~dp0Argyrea.RoomServer.exe" --stop
