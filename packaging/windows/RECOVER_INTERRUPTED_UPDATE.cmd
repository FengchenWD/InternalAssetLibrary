@echo off
where pwsh.exe >nul 2>nul
if errorlevel 1 (
  echo PowerShell 7 is required. Open Recover-InterruptedUpdate.ps1 with -Scope Production in PowerShell 7.
  pause
  exit /b 2
)
pwsh.exe -NoProfile -File "%~dp0Recover-InterruptedUpdate.ps1" -Scope Production
set "_recoveryExit=%errorlevel%"
pause
exit /b %_recoveryExit%
