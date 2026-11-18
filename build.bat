@echo off
rem Baut BolliSoft-PCUmzugsHelfer.exe mit dem in Windows enthaltenen C#-Compiler (.NET Framework 4.x) - kein SDK noetig.
cd /d "%~dp0"
if not exist dist mkdir dist
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ ^
  /win32manifest:app.manifest /win32icon:app.ico /out:dist\BolliSoft-PCUmzugsHelfer.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll ^
  src\*.cs
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
echo OK: dist\BolliSoft-PCUmzugsHelfer.exe
