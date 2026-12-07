@echo off
rem Builds FringeFreeHook.dll with the MSVC toolchain (cl.exe / link.exe).
rem Run this from a "Developer Command Prompt for VS" (any recent Visual
rem Studio or the standalone Build Tools for Visual Studio - "Desktop
rem development with C++" workload) so cl.exe is on PATH.
rem
rem Unlike FringeFree.exe itself, this needs a real C++ toolchain: it's
rem native code that runs inside other processes, not something csc.exe
rem (a C# compiler) can produce. See README.md in this folder before you
rem build or install this - it is a materially bigger step than the main app.
setlocal
set MH=third_party\minhook

where cl.exe >nul 2>nul
if errorlevel 1 (
    echo cl.exe not found on PATH. Open a "Developer Command Prompt for VS" and run this again.
    exit /b 1
)

cl /nologo /O2 /EHsc /c /DUNICODE /D_UNICODE ^
    "%MH%\src\buffer.c" "%MH%\src\hook.c" "%MH%\src\trampoline.c" ^
    "%MH%\src\hde\hde32.c" "%MH%\src\hde\hde64.c" ^
    "/I%MH%\include" "/I%MH%\src"
if errorlevel 1 goto :error

cl /nologo /O2 /EHsc /c /DUNICODE /D_UNICODE FringeFreeHook.cpp "/I%MH%\include"
if errorlevel 1 goto :error

link /nologo /DLL /OUT:FringeFreeHook.dll ^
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
