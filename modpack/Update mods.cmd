@echo off
set "PSModulePath="
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup.ps1" -Update
if errorlevel 1 echo Setup did not finish. Please send the message above to the host.
pause