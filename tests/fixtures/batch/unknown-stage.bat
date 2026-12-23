@echo off
setlocal EnableExtensions DisableDelayedExpansion
echo alpha|polypiler-test-unregistered
exit /b %errorlevel%
