@echo off
setlocal
set "setup="
if /i "%~1"=="x64" set "setup=vcvars64.bat"
if /i "%~1"=="arm64" set "setup=vcvarsamd64_arm64.bat"
if /i "%~1"=="x86" set "setup=vcvarsamd64_x86.bat"
if not defined setup exit /b 1
rem The second argument names the DLL. MediaMatch.ExplorerMenu.dll is the build without package identity.
set "output=%~2"
if not defined output set "output=MediaMatch.ExplorerCommand.dll"
set "define="
if /i "%output%"=="MediaMatch.ExplorerMenu.dll" set "define=/DMEDIAMATCH_UNPACKAGED"

set "tools="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -all -products * -prerelease -find VC\Auxiliary\Build\%setup%`) do if not defined tools set "tools=%%i"
if not defined tools (
    echo Install the Visual Studio C++ tools for %~1 and the Windows 11 SDK to build the Explorer command. 1>&2
    exit /b 1
)
call "%tools%" >nul || exit /b 1
cl /nologo /std:c++17 /EHsc /W4 /WX /O2 /MT /LD /guard:cf /DUNICODE /D_UNICODE %define% "%~dp0ExplorerCommand.cpp" ^
    /link /OUT:%output% /GUARD:CF /DEF:"%~dp0ExplorerCommand.def" ole32.lib shlwapi.lib runtimeobject.lib advapi32.lib
exit /b %errorlevel%
