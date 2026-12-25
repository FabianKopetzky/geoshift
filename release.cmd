@echo off
rem Double-click to release a new version of the package. Options are passed on, for example: release.cmd -CheckOnly
pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0release.ps1" %*
if errorlevel 1 echo RELEASE FAILED, see the message above.
pause
