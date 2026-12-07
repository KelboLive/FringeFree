@echo off
rem Builds FringeFreeHook.dll with the MSVC toolchain (cl.exe / link.exe).
rem Run this from an "x64 Native Tools Command Prompt for VS" specifically -
rem NOT the plain "Developer Command Prompt for VS", which defaults to a
rem 32-bit (x86) toolchain. A 32-bit DLL can never load into a 64-bit
rem process - which is almost everything on a modern 64-bit Windows - and
rem AppInit_DLLs fails to load a mismatched DLL completely silently, so a
rem wrong-architecture build looks exactly like "installed fine, does
rem nothing," with no error anywhere to explain why.
rem
rem Unlike FringeFree.exe itself, this needs a real C++ toolchain: it's
rem native code that runs inside other processes, not something csc.exe
rem (a C# compiler) can produce. See README.md in this folder before you
rem build or install this - it is a materially bigger step than the main app.
setlocal
set MH=third_party\minhook

where cl.exe >nul 2>nul
if errorlevel 1 (
    echo cl.exe not found on PATH. Open an "x64 Native Tools Command Prompt for VS" and run this again.
    exit /b 1
)

if /i not "%VSCMD_ARG_TGT_ARCH%"=="x64" (
    echo.
    echo This looks like a 32-bit ^(x86^) build environment - VSCMD_ARG_TGT_ARCH is "%VSCMD_ARG_TGT_ARCH%", not x64.
    echo Close this window and open "x64 Native Tools Command Prompt for VS" instead
    echo ^(a different Start menu shortcut from the plain "Developer Command Prompt for VS"^),
    echo then run build.bat again from there.
    exit /b 1
)

cl /nologo /O2 /EHsc /MT /c /DUNICODE /D_UNICODE ^
    "%MH%\src\buffer.c" "%MH%\src\hook.c" "%MH%\src\trampoline.c" ^
    "%MH%\src\hde\hde32.c" "%MH%\src\hde\hde64.c" ^
    "/I%MH%\include" "/I%MH%\src"
if errorlevel 1 goto :error

cl /nologo /O2 /EHsc /MT /c /DUNICODE /D_UNICODE FringeFreeHook.cpp "/I%MH%\include"
if errorlevel 1 goto :error

link /nologo /DLL /MACHINE:X64 /OUT:FringeFreeHook.dll ^
    FringeFreeHook.obj buffer.obj hook.obj trampoline.obj hde32.obj hde64.obj ^
    dwrite.lib shell32.lib ole32.lib user32.lib advapi32.lib
if errorlevel 1 goto :error

del *.obj >nul 2>nul
echo.
echo Built FringeFreeHook.dll
echo Copy it next to FringeFree.exe, then use "Enable system-wide mode..." in the tray menu.
pause
exit /b 0

:error
echo.
echo Build failed.
pause
exit /b 1
