@echo off
setlocal EnableDelayedExpansion
set "args="
:next
if "%~1"=="" goto run
set "arg=%~1"
set "arg=!arg:C:\=/mnt/c/!"
set "arg=!arg:E:\=/mnt/e/!"
set "args=!args! "!arg!""
shift
goto next
:run
C:\Windows\System32\bash.exe %args%
