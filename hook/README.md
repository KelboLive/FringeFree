# FringeFree system-wide hook (experimental)

This is a separate, opt-in component. The rest of FringeFree only ever flips
Windows' own settings (registry values and `SystemParametersInfo` calls) in
your own user account - it can't reach apps that read those once at startup
and then ignore later changes, which is why some apps (Windows 11's Task
Manager, the Settings app, and other WinUI/DirectWrite-based surfaces) don't
respond to the presets even though plain GDI apps like Notepad do.

There is no Windows API that lets an external, unprivileged program override
how another process draws its own text. Reaching those apps means running
code **inside** them - the same category of technique MacType uses. This
component does that, but as narrowly as the goal allows: it does not replace
DirectWrite's rasterizer or add custom hinting (MacType's actual CPU/GPU
cost). It intercepts exactly one thing, `IDWriteFactory::CreateRenderingParams`,
and substitutes the gamma/contrast/ClearType-level/subpixel-order values
FringeFree's tray menu already has selected, by calling that same factory's
own `CreateCustomRenderingParams`. Everything else about how the app renders
is untouched.

## Read this before enabling it

- **It needs administrator rights once**, at install time, to register the
  hook via `AppInit_DLLs` (a machine-wide, not per-user, setting) and to copy
  the DLL into `%ProgramData%\FringeFree\hook`. It does not need to *run*
  elevated afterward.
- **It loads into every qualifying process on the machine**, not just
  FringeFree's own window. A bug here has a much larger blast radius than
  anything else in this project - which is why the hook is written to fail
  closed at every step (see the comments in `FringeFreeHook.cpp`): if
  anything about the hook, the self-test it runs immediately after
  installing itself in a process, or reading the current settings looks even
  slightly wrong, it backs itself out and that process runs completely
  unmodified.
- **Security software may flag or quarantine it.** Code that loads itself
  into other processes via `AppInit_DLLs` is exactly the pattern real malware
  uses too; there's no way around that resemblance, only around what the
  code actually does once it's there. You may need to add an exclusion.
- **Core system processes and Explorer are excluded by default.** The hook
  itself hard-excludes things like `csrss.exe`, `lsass.exe`, `winlogon.exe`,
  and `dwm.exe` no matter what you configure - those are skipped even if you
  explicitly try to include them. `explorer.exe` is excluded by the default
  config FringeFree writes (not hardcoded), since a problem in the desktop
  shell is the most disruptive case short of the ones above; remove it from
  `exclude=` in `hook.cfg` yourself if you want to take that specific risk.
- **This is unverified on real hardware.** It was written and compile-checked
  (including a real link pass, with MinGW, against a genuine `dwrite.h` /
  `IDWriteFactory` vtable layout) in an environment with no Windows machine
  to actually run it on. Test it, watch for anything unusual, and know how to
  remove it (below) before you rely on it.

## What "Enable system-wide mode" in the tray menu actually does

1. Copies `FringeFreeHook.dll` (which you build yourself - see below) to
   `%ProgramData%\FringeFree\hook\FringeFreeHook.dll`.
2. Backs up the current `AppInit_DLLs` and `LoadAppInit_DLLs` values under
   `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows` to
   `%ProgramData%\FringeFree\hook-backup.ini`, then sets `AppInit_DLLs` to the
   hook DLL's path and `LoadAppInit_DLLs` to 1.
   - If `AppInit_DLLs` already has a different entry on your machine, the
     installer stops and tells you, rather than guessing how to combine them.
   - If `RequireSignedAppInit_DLLs` is turned on, the installer stops and
     tells you, rather than silently turning that protection off for you.
3. Writes `%ProgramData%\FringeFree\hook.cfg` with a starting
   configuration (`mode=all`, `exclude=explorer.exe`), and loosens that one
   file's permissions so later Enable/Disable toggles in the tray menu don't
   need another UAC prompt. The DLL itself and the registry change stay
   admin-only.

"Disable and remove completely" reverses all of the above - restoring the
original `AppInit_DLLs`/`LoadAppInit_DLLs` values and deleting the files
this installed.

## hook.cfg format

One `key=value` line per entry:

```
mode=all
exclude=explorer.exe,SomeOtherApp.exe
```

or, to only cover specific apps instead of "everything except a list":

```
mode=allow
include=Taskmgr.exe,SystemSettings.exe
```

With no `hook.cfg` present at all, the hook DLL does nothing, even if it's
still registered in `AppInit_DLLs` - that's what the tray menu's "Active"
checkbox toggles.

## If something goes wrong and the tray app isn't available

You don't need FringeFree running to undo this by hand:

1. Open `regedit`, go to
   `HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows`,
   and either delete the `AppInit_DLLs` value's contents or check
   `%ProgramData%\FringeFree\hook-backup.ini` for what it was before, and
   restore that.
2. Set `LoadAppInit_DLLs` to `0` if you want to disable the whole mechanism
   immediately without finding the exact prior value.
3. Delete `%ProgramData%\FringeFree\hook.cfg` to make the DLL inert even if
   you leave the registry alone - it will simply load and do nothing.

A process that can't load the AppInit DLL (because you deleted it) does not
fail to start - Windows tolerates a missing/failing AppInit_DLLs entry rather
than blocking the process, so removing the file is itself a safe way to back
out in a hurry.

## Building it

You need a C++ toolchain, unlike the rest of FringeFree. From an **"x64 Native
Tools Command Prompt for VS"** specifically (Visual Studio, or the standalone
Build Tools, with the "Desktop development with C++" workload) - not the
plain "Developer Command Prompt for VS", which defaults to a 32-bit
toolchain. `build.bat` checks for this and refuses to build the wrong
architecture, but it's worth knowing why: a 32-bit DLL can't load into a
64-bit process (almost everything on a modern Windows), and `AppInit_DLLs`
fails to load a mismatched DLL completely silently - so getting this wrong
looks exactly like "installed fine, does nothing," with no error to explain
why.

```
hook\build.bat
```

This compiles the vendored [MinHook](https://github.com/TsudaKageyu/minhook)
library (`hook/third_party/minhook`, MIT-style license, included unmodified -
see `LICENSE.txt` there) together with `FringeFreeHook.cpp`, and produces
`FringeFreeHook.dll`. Put that file next to `FringeFree.exe`, then use
"Enable system-wide mode..." in the tray menu.
