@echo off
rem Builds SafeSpace.exe with the compiler that comes with Windows. Nothing is downloaded.
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
cd /d "%~dp0"
"%FW%\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /out:SafeSpace.exe /win32manifest:app.manifest /win32icon:SafeSpace.ico /resource:SafeSpace.ico,SafeSpace.ico ^
 /r:System.Security.dll /r:System.ServiceProcess.dll /r:Microsoft.CSharp.dll /r:System.Management.dll /r:System.IO.Compression.dll ^
 /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
 /r:"%WINDIR%\System32\WinMetadata\Windows.ApplicationModel.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Data.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" ^
 Engine.cs Program.cs Room.cs Look.cs Drive.cs Guard.cs Net.cs Rescue.cs Web.cs Frame.cs Tasks.cs Kit.cs Trust.cs Sheet.cs SheetLook.cs %*
if errorlevel 1 exit /b 1
rem Tells Windows to keep the whole program in memory when it runs from a USB or network drive.
"%WINDIR%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$f=(Resolve-Path 'SafeSpace.exe').Path; $b=[IO.File]::ReadAllBytes($f); $p=[BitConverter]::ToInt32($b,60)+23; $b[$p]=$b[$p] -bor 12; for($i=0;;$i++){try{[IO.File]::WriteAllBytes($f,$b);exit 0}catch{if($i -ge 20){exit 1};Start-Sleep -Milliseconds 250}}"
exit /b %ERRORLEVEL%
