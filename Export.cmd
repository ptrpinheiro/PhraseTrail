@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "compiler=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" (
  echo Cannot find the Windows .NET Framework C# compiler.
  popd
  exit /b 1
)
if not exist "build\" mkdir "build"
if errorlevel 1 goto failed
for %%F in ("%compiler%") do set "framework=%%~dpF"
"%compiler%" /nologo /target:exe /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Runtime.Serialization.dll /r:System.Xml.dll /r:System.Xaml.dll /r:"%framework%WPF\WindowsBase.dll" /r:"%framework%WPF\PresentationCore.dll" /r:"%framework%WPF\PresentationFramework.dll" /out:"build\PhraseExpressExporter.exe" "src\Program.cs" "src\Editor.cs" "src\ClipboardCopy.cs" "src\Conversion.cs" "src\RichLinks.cs" "src\FolderLayout.cs" "src\ExportDestination.cs"
if errorlevel 1 goto failed
if /i "%~1"=="build" (
  popd
  exit /b 0
)
"build\PhraseExpressExporter.exe" %*
set "code=%errorlevel%"
goto done
:failed
set "code=1"
:done
if "%~1"=="" pause
popd
exit /b %code%
