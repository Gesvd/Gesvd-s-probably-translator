@echo off
"%~dp0LocalEngine\runtime\python.exe" -B -u "%~dp0StartLocalEngine.py" %*
if errorlevel 1 pause
