@echo off
rem Builds SheetViewer.exe, the spreadsheet viewer on its own. Uses the compiler that comes with Windows. Nothing is downloaded.
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
cd /d "%~dp0"
"%FW%\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /define:ALONE /out:SheetViewer.exe /win32manifest:app.manifest /r:System.IO.Compression.dll Sheet.cs SheetLook.cs %*
