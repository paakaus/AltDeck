@echo off
rem Builds RuneLiteSwapper.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist app.ico powershell -NoProfile -ExecutionPolicy Bypass -File make-icon.ps1
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:RuneLiteSwapper.exe /win32icon:app.ico ^
  /lib:"%FW%\WPF" ^
  /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll ^
  /r:System.Web.Extensions.dll /r:System.Core.dll /r:System.Security.dll ^
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Security.winmd" ^
  /resource:Styles.xaml,Styles.xaml /resource:MainWindow.xaml,MainWindow.xaml ^
  /resource:Dialog.xaml,Dialog.xaml /resource:OptionsDialog.xaml,OptionsDialog.xaml ^
  /resource:app.ico,app.ico ^
  RuneLiteSwapper.cs
if errorlevel 1 (echo Build failed. & pause & exit /b 1)
echo Built RuneLiteSwapper.exe
