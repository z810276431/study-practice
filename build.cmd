@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. Please install .NET Framework 4.x.
  exit /b 1
)

set "SPEECH="
for /f "delims=" %%F in ('dir /b /s "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
if not defined SPEECH (
  for /f "delims=" %%F in ('dir /b /s "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Speech\3.0.0.0__31bf3856ad364e35\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
)
if not defined SPEECH (
  echo [ERROR] System.Speech.dll not found in GAC. Speech output unavailable.
  exit /b 1
)

echo Using compiler: %CSC%
echo Using System.Speech: %SPEECH%

rem 所有程序从同一版本源生成程序集信息，测试与正式构建保持一致。
set /p TOOLKIT_VERSION=<"%~dp0version.txt"
echo %TOOLKIT_VERSION%| %WINDIR%\System32\findstr.exe /r /x "[0-9][0-9]*.[0-9][0-9]*.[0-9][0-9]*" >nul
if errorlevel 1 exit /b 1
if not exist "%~dp0obj" mkdir "%~dp0obj"
>"%~dp0obj\VersionInfo.cs" echo [assembly: System.Reflection.AssemblyVersion^("%TOOLKIT_VERSION%.0"^)]
>>"%~dp0obj\VersionInfo.cs" echo [assembly: System.Reflection.AssemblyFileVersion^("%TOOLKIT_VERSION%.0"^)]
set SHARED="%~dp0obj\VersionInfo.cs" "%~dp0UpdateCore.cs" "%~dp0UpdateBootstrap.cs"
set VOICES="%~dp0PracticeSpeech.cs" "%~dp0KokoroSpeech.cs" "%~dp0SpeechSettingsForm.cs"

call :compile winexe PinyinPractice.exe PinyinPractice.cs
if errorlevel 1 exit /b 1
call :compile exe PinyinPracticeTests.exe PinyinPractice.cs
if errorlevel 1 exit /b 1
call :compile_math winexe ArithmeticPractice.exe
if errorlevel 1 exit /b 1
call :compile_math exe ArithmeticPracticeTests.exe
if errorlevel 1 exit /b 1
call :compile_scenario winexe ScenarioMathPractice.exe
if errorlevel 1 exit /b 1
call :compile_scenario exe ScenarioMathPracticeTests.exe
if errorlevel 1 exit /b 1
call :compile winexe PracticeToolkit.exe PracticeToolkit.cs
if errorlevel 1 exit /b 1
call :compile winexe PracticeUpdater.exe PracticeUpdater.cs
if errorlevel 1 exit /b 1

echo Building PracticeKokoro.exe...
"%CSC%" /nologo /langversion:5 /platform:x64 /target:exe /main:KokoroWorker /out:"%~dp0PracticeKokoro.exe" /reference:System.dll /reference:System.Core.dll "%~dp0obj\VersionInfo.cs" "%~dp0KokoroSpeech.cs" "%~dp0KokoroWorker.cs"
if errorlevel 1 exit /b 1

echo [OK] PracticeToolkit.exe, three practice tools, PracticeUpdater.exe and PracticeKokoro.exe created.
exit /b 0

:compile_scenario
set "TARGET=%~1"
set "OUTPUT=%~2"
echo Building %OUTPUT%...
"%CSC%" /nologo /target:%TARGET% /out:"%~dp0%OUTPUT%" /reference:System.dll /reference:System.Core.dll /reference:System.Runtime.Serialization.dll /reference:System.Security.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%SPEECH%" %SHARED% %VOICES% "%~dp0PracticeSettings.cs" "%~dp0ConfirmedComboBox.cs" /resource:"%~dp0情景题库.txt",PracticeScenarioBank "%~dp0ScenarioMathEngine.cs" "%~dp0ScenarioMathPractice.cs"
if errorlevel 1 (
  echo [ERROR] Failed to build %OUTPUT%.
  exit /b 1
)
exit /b 0

:compile_math
set "TARGET=%~1"
set "OUTPUT=%~2"
echo Building %OUTPUT%...
"%CSC%" /nologo /target:%TARGET% /out:"%~dp0%OUTPUT%" /reference:System.dll /reference:System.Core.dll /reference:System.Runtime.Serialization.dll /reference:System.Security.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%SPEECH%" %SHARED% %VOICES% "%~dp0PracticeSettings.cs" "%~dp0ConfirmedComboBox.cs" "%~dp0ArithmeticEngine.cs" "%~dp0ArithmeticPractice.cs"
if errorlevel 1 (
  echo [ERROR] Failed to build %OUTPUT%.
  exit /b 1
)
exit /b 0

:compile
set "TARGET=%~1"
set "OUTPUT=%~2"
set "SOURCE=%~3"
echo Building %OUTPUT%...
set "EXTRA="
if "%SOURCE%"=="PracticeToolkit.cs" set EXTRA="%~dp0UpdateClient.cs" "%~dp0UpdatePanel.cs"
"%CSC%" /nologo /target:%TARGET% /out:"%~dp0%OUTPUT%" /reference:System.dll /reference:System.Core.dll /reference:System.Runtime.Serialization.dll /reference:System.Security.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%SPEECH%" %SHARED% %EXTRA% %VOICES% "%~dp0PracticeSettings.cs" "%~dp0%SOURCE%"
if errorlevel 1 (
  echo [ERROR] Failed to build %OUTPUT%.
  exit /b 1
)
exit /b 0
