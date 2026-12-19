@echo off
rem Rebuilds install_GTA_IV_DLSS5.exe with the C# compiler that comes with Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /warn:4 /target:exe /platform:anycpu /win32manifest:app.manifest /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Management.dll /out:..\install_GTA_IV_DLSS5.exe Installer.cs
if errorlevel 1 (echo BUILD FAILED& exit /b 1)
echo Built install_GTA_IV_DLSS5.exe
