@echo off
rem Right-click this file and choose "Run as administrator".
rem Copies SafeSpace to Program Files, where other programs can't change it, and adds it to the Start menu.
rem To undo: delete "%ProgramFiles%\SafeSpace" and the SafeSpace shortcut in the Start menu.
setlocal
"%WINDIR%\System32\fltmc.exe" >nul 2>&1 || (echo Please right-click install.cmd and choose "Run as administrator". & pause & exit /b 1)
set "DEST=%ProgramFiles%\SafeSpace"
if not exist "%DEST%" mkdir "%DEST%"
copy /y "%~dp0SafeSpace.exe" "%DEST%\" >nul || (echo Copy failed. Close SafeSpace and try again. & pause & exit /b 1)
if not exist "%DEST%\rules.txt" copy "%~dp0rules.txt" "%DEST%\" >nul
"%WINDIR%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:ProgramData+'\Microsoft\Windows\Start Menu\Programs\SafeSpace.lnk'); $s.TargetPath=$env:ProgramFiles+'\SafeSpace\SafeSpace.exe'; $s.Save()"
echo Installed. Open SafeSpace from the Start menu.
pause
