@echo off
title ARC MCP Revit - kiem tra ket noi
setlocal
rem Chi DOC, khong sua gi: xem cac app AI da tro toi server ARC MCP Revit chua,
rem add-in da cai cho ban Revit nao, va file Revit nao dang duoc phuc vu.
rem Ket qua duoc luu thanh file van ban va mo bang Notepad de gui cho nguoi ho tro.

set "SERVER="
for /f "tokens=2,*" %%A in ('reg query "HKLM\SOFTWARE\ARC\ARC MCP" /v ServerPath 2^>nul ^| find "ServerPath"') do set "SERVER=%%B"
if not defined SERVER goto noserver
if not exist "%SERVER%" goto noserver
set "REPORT=%TEMP%\arc-mcp-revit-kiem-tra.txt"
"%SERVER%" status > "%REPORT%" 2>&1 < nul
findstr /C:"AI apps of this Windows user" "%REPORT%" > nul
if errorlevel 1 goto oldserver
type "%REPORT%"
echo.
echo Da luu ket qua vao: %REPORT%
start "" notepad "%REPORT%"
echo.
pause
exit /b 0

:oldserver
echo Ban ARC MCP Revit dang cai la ban cu (truoc 1.0.6), chua co lenh nay.
echo Hay cai ARC MCP Revit 1.0.6 tro len roi chay lai file nay.
echo.
pause
exit /b 1

:noserver
echo Khong tim thay server ARC MCP Revit (registry HKLM\SOFTWARE\ARC\ARC MCP).
echo Hay chay bo cai ARC MCP Revit truoc.
echo.
pause
exit /b 1
