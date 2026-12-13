@echo off
setlocal EnableExtensions DisableDelayedExpansion
set /a "entry=1"
call :count
set /a "a=%errorlevel%"
set /a "entry=2"
call :count
set /a "b=%errorlevel%"
set /a "both=a*1000+b"
exit /b %both%

:count
set /a "trace=0"
set /a "n=1"
if %entry% EQU 2 goto B
:A
set /a "trace=trace*10+n"
:B
set /a "n=n+1"
if %n% LEQ 3 goto A
exit /b %trace%
