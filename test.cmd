@echo off
setlocal
if "%~1"=="--isolated" goto run_tests
call "%~dp0build.cmd"
if errorlevel 1 exit /b 1

rem 在忽略目录内运行测试，避免测试确认设置时覆盖使用者的 conf 配置。
set "TESTRUN=%~dp0obj\test-run-%RANDOM%-%RANDOM%"
mkdir "%TESTRUN%\tests"
if errorlevel 1 exit /b 1
copy /y "%~dp0*.exe" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0*.txt" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0*.cs" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0package.ps1" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0install-kokoro.ps1" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0install-kokoro.cmd" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0release.ps1" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
mkdir "%TESTRUN%\obj" "%TESTRUN%\conf"
copy /y "%~dp0obj\VersionInfo.cs" "%TESTRUN%\obj\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0conf\README.txt" "%TESTRUN%\conf\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0test.cmd" "%TESTRUN%\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0tests\*.cs" "%TESTRUN%\tests\" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0tests\*.ps1" "%TESTRUN%\tests\" >nul
if errorlevel 1 exit /b 1
call "%TESTRUN%\test.cmd" --isolated
exit /b %errorlevel%

:run_tests

"%~dp0PinyinPracticeTests.exe" --selftest
if errorlevel 1 exit /b 1
"%~dp0ArithmeticPracticeTests.exe" --selftest
if errorlevel 1 exit /b 1
"%~dp0ScenarioMathPracticeTests.exe" --selftest
if errorlevel 1 exit /b 1

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

"%CSC%" /nologo /target:exe /out:"%~dp0KeyboardTests.exe" /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%~dp0PinyinPractice.exe" "%~dp0tests\KeyboardTests.cs"
if errorlevel 1 exit /b 1
"%~dp0KeyboardTests.exe"
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /out:"%~dp0ArithmeticKeyboardTests.exe" /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%~dp0ArithmeticPractice.exe" "%~dp0tests\DropdownKeyboardChecks.cs" "%~dp0tests\ArithmeticKeyboardTests.cs"
if errorlevel 1 exit /b 1
"%~dp0ArithmeticKeyboardTests.exe"
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /out:"%~dp0ScenarioKeyboardTests.exe" /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%~dp0ScenarioMathPractice.exe" /reference:"%~dp0PracticeToolkit.exe" "%~dp0tests\DropdownKeyboardChecks.cs" "%~dp0tests\ScenarioKeyboardTests.cs"
if errorlevel 1 exit /b 1
"%~dp0ScenarioKeyboardTests.exe"
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /out:"%~dp0ToolkitTests.exe" /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%~dp0PracticeToolkit.exe" "%~dp0tests\ToolkitTests.cs"
if errorlevel 1 exit /b 1
"%~dp0ToolkitTests.exe"
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /out:"%~dp0PersistenceTests.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:"%~dp0PinyinPractice.exe" /reference:"%~dp0ArithmeticPractice.exe" /reference:"%~dp0ScenarioMathPractice.exe" "%~dp0tests\PersistenceTests.cs"
if errorlevel 1 exit /b 1
"%~dp0PersistenceTests.exe"
if errorlevel 1 exit /b 1

set "SPEECH="
for /f "delims=" %%F in ('dir /b /s "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
if not defined SPEECH for /f "delims=" %%F in ('dir /b /s "%WINDIR%\assembly\GAC_MSIL\System.Speech\3.0.0.0__31bf3856ad364e35\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
if not defined SPEECH (
  echo [ERROR] System.Speech.dll not found in GAC.
  exit /b 1
)

rem 语音测试仅使用隔离配置、虚拟播放动作及 HTTP 回环，不发声、不访问外网。
"%CSC%" /nologo /langversion:5 /target:exe /main:SpeechTests /out:"%~dp0SpeechTests.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Security.dll /reference:System.Runtime.Serialization.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:"%SPEECH%" "%~dp0PracticeSettings.cs" "%~dp0PracticeSpeech.cs" "%~dp0KokoroSpeech.cs" "%~dp0SpeechSettingsForm.cs" "%~dp0tests\SpeechTests.cs"
if errorlevel 1 exit /b 1
"%~dp0SpeechTests.exe"
if errorlevel 1 exit /b 1

rem 更新测试使用假网络、隔离进程和逐文件故障注入，不发布真实版本。
"%CSC%" /nologo /target:winexe /out:"%~dp0UpdateHold.exe" "%~dp0tests\UpdateHold.cs"
if errorlevel 1 exit /b 1
"%CSC%" /nologo /target:exe /main:UpdateTests /out:"%~dp0UpdateTests.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Runtime.Serialization.dll /reference:"%SPEECH%" "%~dp0obj\VersionInfo.cs" "%~dp0UpdateCore.cs" "%~dp0UpdateBootstrap.cs" "%~dp0UpdateClient.cs" "%~dp0UpdatePanel.cs" "%~dp0PracticeUpdater.cs" "%~dp0tests\UpdateTests.cs"
if errorlevel 1 exit /b 1
"%~dp0UpdateTests.exe"
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tests\PackageTests.ps1" -SourceRoot "%~dp0."
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tests\ReleaseTests.ps1" -SourceRoot "%~dp0."
exit /b %errorlevel%
