@echo off
rem Buduje TesterSpeeduino.exe kompilatorem wbudowanym w Windows (.NET Framework 4).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /win32manifest:app.manifest /out:TesterSpeeduino.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll ^
  TesterClient.cs MainForm.cs
exit /b %ERRORLEVEL%
