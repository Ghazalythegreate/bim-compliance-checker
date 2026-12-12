@echo off
rem Starts the BIM Agent on Windows. Keep this window open while you use it.
cd /d "%~dp0"
echo Starting the BIM Agent. Your browser will open in a moment.
echo Keep this window open while you use it. Close it to stop the BIM Agent.
echo.
"%~dp0windows\BimAgent.exe"
pause
