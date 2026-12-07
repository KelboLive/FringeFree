// SystemWideHook.cs - installs/removes the optional native hook (hook/FringeFreeHook.cpp)
// that reaches DirectWrite/WinUI apps the registry-only presets can't (see hook/README.md
// for what that hook actually does and why). This file only handles:
//   - the one-time, admin-elevated install/uninstall (AppInit_DLLs registration, copying
//     the hook DLL into a stable machine-wide folder), and
//   - the everyday, non-admin enable/disable toggle (just writing or deleting a small
//     config file the hook reads).
//
// Everything privileged runs by re-launching FringeFree.exe itself with a special
// argument and a UAC prompt (see Program.Main in FringeFree.cs), rather than requiring
// the whole tray app to run elevated all the time.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

static class SystemWideHook
{
    const string AppInitKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";

    static string ProgramDataFolder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FringeFree"); }
    }
    static string HookFolder { get { return Path.Combine(ProgramDataFolder, "hook"); } }
    static string HookDllDest { get { return Path.Combine(HookFolder, "FringeFreeHook.dll"); } }
    static string ConfigFile { get { return Path.Combine(ProgramDataFolder, "hook.cfg"); } }
    static string BackupFile { get { return Path.Combine(ProgramDataFolder, "hook-backup.ini"); } }

    // ---------- status, read freely, no admin needed ----------

    public static bool IsInstalled() { return File.Exists(HookDllDest); }
    public static bool IsEnabled() { return File.Exists(ConfigFile); }

    // ---------- everyday toggle: no admin needed once installed ----------

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                // Conservative default: everything not hard-excluded inside the hook
                // itself, minus Explorer (the desktop shell), which we leave out by
                // default since a problem there is the most disruptive possible case.
                // Edit %ProgramData%\FringeFree\hook.cfg directly to change this list.
                File.WriteAllText(ConfigFile, "mode=all" + Environment.NewLine + "exclude=explorer.exe" + Environment.NewLine);
            }
            else if (File.Exists(ConfigFile))
            {
                File.Delete(ConfigFile);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- launching the elevated helper ----------

    public static bool LaunchElevated(string arg)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Application.ExecutablePath;
            psi.Arguments = arg;
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit();
                return p.ExitCode == 0;
            }
        }
        catch (Win32Exception)
        {
            return false; // UAC prompt was cancelled.
        }
        catch
        {
            return false;
        }
    }

    // ---------- the privileged actions themselves (run only inside the elevated relaunch) ----------

    public static int RunPrivilegedCommand(string command)
    {
        if (command == "--install-hook") return Install() ? 0 : 1;
        if (command == "--uninstall-hook") return Uninstall() ? 0 : 1;
        return 2;
    }

    static void Fail(string message)
    {
        MessageBox.Show(message, "FringeFree - System-wide mode", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    static bool Install()
    {
        try
        {
            string exeDir = Path.GetDirectoryName(Application.ExecutablePath) ?? "";
            string hookDllSource = Path.Combine(exeDir, "FringeFreeHook.dll");
            if (!File.Exists(hookDllSource))
            {
                Fail("FringeFreeHook.dll wasn't found next to FringeFree.exe.\n\nBuild it first with hook\\build.bat (needs the MSVC build tools), then put the resulting FringeFreeHook.dll in the same folder as FringeFree.exe and try again.");
                return false;
            }

            Directory.CreateDirectory(HookFolder);
            File.Copy(hookDllSource, HookDllDest, true);

            using (RegistryKey hklm = Registry.LocalMachine.OpenSubKey(AppInitKey, true))
            {
                if (hklm == null)
                {
                    Fail("Couldn't open the AppInit_DLLs registry key.");
                    return false;
                }

                object existing = hklm.GetValue("AppInit_DLLs");
                string existingStr = existing == null ? "" : Convert.ToString(existing, CultureInfo.InvariantCulture);
                if (existingStr.Trim().Length > 0 &&
                    existingStr.IndexOf(HookDllDest, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    Fail("AppInit_DLLs already has another entry on this machine:\n\n" + existingStr +
                        "\n\nFringeFree won't overwrite that automatically, since the right way to combine two entries depends on what the other one expects. Remove it first (or merge the paths yourself) and try again.");
                    return false;
                }

                object requireSigned = hklm.GetValue("RequireSignedAppInit_DLLs");
                if (requireSigned != null && Convert.ToInt32(requireSigned, CultureInfo.InvariantCulture) != 0)
                {
                    Fail("This machine requires signed AppInit_DLLs (RequireSignedAppInit_DLLs is on), and FringeFreeHook.dll isn't signed. Windows would refuse to load it anyway, so nothing was changed - FringeFree won't turn that policy off for you automatically.");
                    return false;
                }

                List<string> backup = new List<string>();
                backup.Add("AppInit_DLLs=" + (existing == null ? "null" : existingStr));
                object loadAppInit = hklm.GetValue("LoadAppInit_DLLs");
                backup.Add("LoadAppInit_DLLs=" + (loadAppInit == null ? "null" : Convert.ToString(loadAppInit, CultureInfo.InvariantCulture)));
                Directory.CreateDirectory(ProgramDataFolder);
                File.WriteAllLines(BackupFile, backup.ToArray());

                hklm.SetValue("AppInit_DLLs", HookDllDest, RegistryValueKind.String);
                hklm.SetValue("LoadAppInit_DLLs", 1, RegistryValueKind.DWord);
            }

            // hook.cfg is deliberately left writable by standard users (see GrantUsersModify):
            // it can only ever choose WHICH processes get the fixed, harmless parameter
            // override, not change what the override does, so letting Enable/Disable work
            // without a UAC prompt every time is a reasonable trade. The DLL itself, and the
            // registry change above, stay admin-only.
            SetEnabled(true);
            GrantUsersModify(ConfigFile);

            return true;
        }
        catch (Exception ex)
        {
            Fail("Install failed: " + ex.Message);
            return false;
        }
    }

    static bool Uninstall()
    {
        try
        {
            using (RegistryKey hklm = Registry.LocalMachine.OpenSubKey(AppInitKey, true))
            {
                if (hklm != null)
                {
                    object current = hklm.GetValue("AppInit_DLLs");
                    string currentStr = current == null ? "" : Convert.ToString(current, CultureInfo.InvariantCulture);
                    if (string.Equals(currentStr, HookDllDest, StringComparison.OrdinalIgnoreCase))
                    {
                        string restoreValue = "";
                        string restoreLoad = null;
                        if (File.Exists(BackupFile))
                        {
                            foreach (string line in File.ReadAllLines(BackupFile))
                            {
                                int i = line.IndexOf('=');
                                if (i < 0) continue;
                                string key = line.Substring(0, i), val = line.Substring(i + 1);
                                if (key == "AppInit_DLLs") restoreValue = (val == "null") ? "" : val;
                                else if (key == "LoadAppInit_DLLs") restoreLoad = val;
                            }
                        }
                        hklm.SetValue("AppInit_DLLs", restoreValue, RegistryValueKind.String);
                        if (restoreLoad != null && restoreLoad != "null")
                            hklm.SetValue("LoadAppInit_DLLs", int.Parse(restoreLoad, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                        else
                            hklm.DeleteValue("LoadAppInit_DLLs", false);
                    }
                    // If AppInit_DLLs no longer points at us, something else changed it since
                    // install - leave the registry alone and just remove our own files below.
                }
            }

            if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
            if (File.Exists(HookDllDest)) File.Delete(HookDllDest);
            if (File.Exists(BackupFile)) File.Delete(BackupFile);
            return true;
        }
        catch (Exception ex)
        {
            Fail("Removal failed: " + ex.Message);
            return false;
        }
    }

    static void GrantUsersModify(string path)
    {
        try
        {
            // BUILTIN\Users, by SID rather than localized name so this works on any
            // language of Windows.
            ProcessStartInfo psi = new ProcessStartInfo("icacls.exe", "\"" + path + "\" /grant *S-1-5-32-545:(M)");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (Process p = Process.Start(psi)) p.WaitForExit();
        }
        catch
        {
            // Not fatal: worst case, later Enable/Disable toggles need admin too.
        }
    }
}
