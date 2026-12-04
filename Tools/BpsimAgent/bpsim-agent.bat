@echo off
setlocal
set PYTHONIOENCODING=utf-8
where py >nul 2>nul
if %errorlevel%==0 (
    py -3 "%~dp0bpsim_agent.py" %*
) else (
    python "%~dp0bpsim_agent.py" %*
)
