@echo off
title ARC MCP Revit - dang ky lai cho cac app AI
setlocal
rem Dang ky lai MCP "arc-mcp-revit" cho moi app AI cua tai khoan Windows dang dang nhap
rem (Claude Desktop, Claude Code, ChatGPT Codex, Grok Build, Cursor, VS Code...),
rem tro toi ban server dang cai (doc tu registry).
rem Dung khi: app AI khong thay arc-mcp-revit, app AI duoc cai sau ARC MCP Revit, hoac vua cap nhat ARC MCP Revit.
rem Chi them/sua muc arc-mcp-revit va thay muc ten cu "arc-mcp" cua chinh server nay;
rem cac MCP server khac khong bi dung toi. Moi file cau hinh deu duoc backup truoc khi sua.

set "SERVER="
for /f "tokens=2,*" %%A in ('reg query "HKLM\SOFTWARE\ARC\ARC MCP" /v ServerPath 2^>nul ^| find "ServerPath"') do set "SERVER=%%B"
if not defined SERVER goto noserver
if not exist "%SERVER%" goto noserver
set "REPORT=%TEMP%\arc-mcp-revit-kiem-tra.txt"
rem Ban truoc 1.0.6 khong co lenh status: dung lai truoc khi sua gi.
"%SERVER%" status > "%REPORT%" 2>&1 < nul
findstr /C:"AI apps of this Windows user" "%REPORT%" > nul
if errorlevel 1 goto oldserver

echo Server ARC MCP Revit dang cai:
echo   %SERVER%
echo.
echo Neu Claude Desktop dang mo, hay THOAT HAN no:
echo   chuot phai bieu tuong Claude o khay he thong (goc phai thanh taskbar), chon Quit.
echo Cua so nay tu chay tiep khi Claude Desktop da dong. Dung dong cua so nay.
echo.
"%SERVER%" register --wait < nul
echo.
echo ================ Ket qua kiem tra ================
"%SERVER%" status < nul
echo.
echo XONG. Mo lai app AI de nhan arc-mcp-revit.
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
