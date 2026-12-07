// FringeFree - tiny tray utility to switch Windows text antialiasing presets.
// Build: build.bat (uses the C# compiler that ships with Windows, no installs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("FringeFree")]
[assembly: AssemblyVersion("1.2.0.0")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Relaunched by LaunchElevated (see SystemWideHook.cs) to do one privileged
        // action under UAC, then exit immediately - no tray icon in this invocation.
        if (args.Length == 1 && (args[0] == "--install-hook" || args[0] == "--uninstall-hook"))
            return SystemWideHook.RunPrivilegedCommand(args[0]);

        bool created;
        using (Mutex m = new Mutex(true, "OledTextFix_SingleInstance", out created))
        {
            if (!created) return 0;
            Application.EnableVisualStyles();
            Application.Run(new TrayApp());
        }
        return 0;
    }
}

class Preset
{
    public string Name;
    public string Description;
    public int SmoothingType;   // 1 = grayscale (standard), 2 = ClearType
    public int Level;           // Avalon ClearTypeLevel: 0, 50 or 100
    public Color IconColor;
    public Preset(string n, string d, int t, int l, Color c)
    { Name = n; Description = d; SmoothingType = t; Level = l; IconColor = c; }
}

// A named value for a simple radio-style submenu (subpixel order, contrast levels).
class NamedValue
{
    public string Name;
    public int Value;
    public NamedValue(string n, int v) { Name = n; Value = v; }
}

// A small window that renders sample text two ways - grayscale and ClearType - so the
// difference (and the colour fringing ClearType can introduce) is visible directly, instead
// of having to judge it from real app windows. This draws with explicit GDI+ rendering hints,
// so it always shows the same comparison regardless of the live system setting; it's a
// simulation of the two styles, not a live mirror of your exact monitor's subpixel geometry.
class PreviewForm : Form
{
    public PreviewForm()
    {
        Text = "FringeFree - Text Rendering Preview";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(620, 470);
        BackColor = Color.White;

        AddLabel("A simulation of the two rendering styles the presets use, side by side. " +
            "Colour fringing on your own panel depends on its subpixel layout, so treat this as " +
            "a guide and compare with real text after applying a preset.",
            new Point(16, 12), new Size(588, 44));

        AddLabel("Grayscale", new Point(60, 56), Size.Empty);
        AddLabel("ClearType (colour subpixel)", new Point(340, 56), Size.Empty);

        int y = 76;
        string sample = "Aa Bb Fringe 123";
        float[] sizes = { 9f, 11f, 14f };
        foreach (float sz in sizes)
        {
            AddLabel(sz.ToString("0", CultureInfo.InvariantCulture) + "pt", new Point(16, y + 8), Size.Empty);
            using (Font f = new Font("Segoe UI", sz))
            {
                AddImage(RenderSample(sample, f, TextRenderingHint.AntiAliasGridFit, new Size(260, 30)), new Point(60, y));
                AddImage(RenderSample(sample, f, TextRenderingHint.ClearTypeGridFit, new Size(260, 30)), new Point(340, y));
            }
            y += 40;
        }

        y += 8;
        AddLabel("Magnified 8x (9pt \"A\") - look for faint colour edges on the right:", new Point(16, y), new Size(588, 18));
        y += 22;
        using (Font f = new Font("Segoe UI", 9f))
        {
            Bitmap gray = RenderSample("A", f, TextRenderingHint.AntiAliasGridFit, new Size(24, 24));
            Bitmap ct = RenderSample("A", f, TextRenderingHint.ClearTypeGridFit, new Size(24, 24));
            Bitmap grayZoom = Magnify(gray, new Rectangle(2, 2, 18, 18), 8);
            Bitmap ctZoom = Magnify(ct, new Rectangle(2, 2, 18, 18), 8);
            AddImage(grayZoom, new Point(60, y), true);
            AddImage(ctZoom, new Point(340, y), true);
            y += grayZoom.Height + 16;
        }

        AddLabel("The \"Reduced ClearType (50%)\" preset sits visually between these two. The actual " +
            "result on screen also depends on the Subpixel order and Text contrast settings in the tray menu.",
            new Point(16, y), new Size(588, 40));
        y += 48;

        Button close = new Button();
        close.Text = "Close";
        close.Location = new Point(520, y);
        close.Click += delegate { Close(); };
        Controls.Add(close);
    }

    void AddLabel(string text, Point loc, Size size)
    {
        Label l = new Label();
        l.Text = text;
        l.Location = loc;
        if (size == Size.Empty) l.AutoSize = true; else l.Size = size;
        Controls.Add(l);
    }

    void AddImage(Bitmap bmp, Point loc, bool border)
    {
        PictureBox pb = new PictureBox();
        pb.Image = bmp;
        pb.Size = bmp.Size;
        pb.Location = loc;
        if (border) pb.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(pb);
    }
    void AddImage(Bitmap bmp, Point loc) { AddImage(bmp, loc, false); }

    static Bitmap RenderSample(string text, Font font, TextRenderingHint hint, Size size)
    {
        Bitmap bmp = new Bitmap(size.Width, size.Height);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            // ClearTypeGridFit needs an opaque background to render correctly.
            g.Clear(Color.White);
            g.TextRenderingHint = hint;
            g.DrawString(text, font, Brushes.Black, new PointF(2f, 2f));
        }
        return bmp;
    }

    static Bitmap Magnify(Bitmap src, Rectangle crop, int factor)
    {
        Bitmap result = new Bitmap(crop.Width * factor, crop.Height * factor);
        using (Graphics g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(0, 0, result.Width, result.Height), crop, GraphicsUnit.Pixel);
        }
        return result;
    }
}

class TrayApp : ApplicationContext
{
    // NOTE: internal names (OledTextFix) are kept so existing backups/preferences from earlier builds still work.
    const string DesktopKey = @"Control Panel\Desktop";
    const string AvalonKey = @"SOFTWARE\Microsoft\Avalon.Graphics";
    const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "OledTextFix";

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint param, IntPtr data, uint flags);
    // Overload for the two "get" calls below, which fill a UINT rather than taking the value inline.
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint param, out uint data, uint flags);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr h);

    const uint SPI_SETFONTSMOOTHING = 0x004B;
    const uint SPI_SETFONTSMOOTHINGTYPE = 0x200B;
    // Classic GDI ClearType knobs (affect Explorer, Notepad, Office, and most desktop apps -
    // not the WPF/Avalon ClearType level below, which is a separate rendering stack).
    const uint SPI_GETFONTSMOOTHINGCONTRAST = 0x200C;
    const uint SPI_SETFONTSMOOTHINGCONTRAST = 0x200D;
    const uint SPI_GETFONTSMOOTHINGORIENTATION = 0x2012;
    const uint SPI_SETFONTSMOOTHINGORIENTATION = 0x2013;
    const int FE_FONTSMOOTHINGORIENTATIONBGR = 0;
    const int FE_FONTSMOOTHINGORIENTATIONRGB = 1;
    const uint SPIF_UPDATE_AND_BROADCAST = 0x3;

    readonly Preset[] presets = new Preset[] {
        new Preset("Grayscale (no colour fringing)", "Best for WOLED", 1, 0, Color.FromArgb(46, 160, 67)),
        new Preset("Reduced ClearType (50%)", "Good compromise, try on QD-OLED", 2, 50, Color.FromArgb(214, 140, 20)),
        new Preset("Windows default (ClearType)", "Standard Windows behaviour", 2, 100, Color.FromArgb(110, 118, 129)),
    };

    // Fine-tuning beyond the three presets: the actual knobs the Windows ClearType tuner exposes,
    // surfaced directly so a mismatched subpixel order or weak/strong rendering can be corrected
    // without a background process or hooked renderer (what makes MacType heavy). These only affect
    // classic GDI ClearType, not the Avalon/WPF ClearType level the presets above already manage.
    static readonly NamedValue[] orientationOptions = new NamedValue[] {
        new NamedValue("RGB stripe (most monitors)", FE_FONTSMOOTHINGORIENTATIONRGB),
        new NamedValue("BGR stripe (reversed order)", FE_FONTSMOOTHINGORIENTATIONBGR),
    };
    static readonly NamedValue[] contrastOptions = new NamedValue[] {
        new NamedValue("Low (1000)", 1000),
        new NamedValue("Default (1400)", 1400),
        new NamedValue("High (1800)", 1800),
        new NamedValue("Maximum (2200)", 2200),
    };

    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu;
    readonly List<ToolStripMenuItem> presetItems = new List<ToolStripMenuItem>();
    readonly List<ToolStripMenuItem> orientationItems = new List<ToolStripMenuItem>();
    readonly List<ToolStripMenuItem> contrastItems = new List<ToolStripMenuItem>();
    ToolStripMenuItem startupItem;
    ToolStripMenuItem braveItem;
    PreviewForm previewForm;
    ToolStripMenuItem hookInstallItem;
    ToolStripMenuItem hookToggleItem;
    ToolStripMenuItem hookUninstallItem;
    const string BraveFlag = "--disable-lcd-text";
    const string PrefKey = @"SOFTWARE\OledTextFix";
    IntPtr currentHIcon = IntPtr.Zero;
    readonly string dataDir;
    readonly string backupFile;

    public TrayApp()
    {
        dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OledTextFix");
        backupFile = Path.Combine(dataDir, "backup.ini");
        try { Directory.CreateDirectory(dataDir); } catch { }
        EnsureBackup();

        menu = new ContextMenuStrip();
        ToolStripMenuItem header = new ToolStripMenuItem("FringeFree");
        header.Enabled = false;
        menu.Items.Add(header);
        menu.Items.Add(new ToolStripSeparator());

        foreach (Preset p in presets)
        {
            Preset captured = p;
            ToolStripMenuItem it = new ToolStripMenuItem(p.Name);
            it.ToolTipText = p.Description;
            it.Click += delegate { ApplyPreset(captured, true); };
            presetItems.Add(it);
            menu.Items.Add(it);
        }

        ToolStripMenuItem previewItem = new ToolStripMenuItem("Preview rendering styles...");
        previewItem.ToolTipText = "Shows sample text rendered grayscale vs ClearType, including a magnified view, so you can see what the presets below actually change.";
        previewItem.Click += delegate { ShowPreview(); };
        menu.Items.Add(previewItem);

        menu.Items.Add(new ToolStripSeparator());

        ToolStripMenuItem orientationMenu = new ToolStripMenuItem("Subpixel order (classic ClearType)");
        orientationMenu.ToolTipText = "Corrects colour fringing caused by assuming the wrong subpixel order. Affects GDI-rendered text (Explorer, Notepad, Office, most desktop apps).";
        foreach (NamedValue opt in orientationOptions)
        {
            NamedValue captured = opt;
            ToolStripMenuItem it = new ToolStripMenuItem(opt.Name);
            it.Click += delegate { ApplyOrientation(captured.Value); RefreshChecks(); };
            orientationItems.Add(it);
            orientationMenu.DropDownItems.Add(it);
        }
        menu.Items.Add(orientationMenu);

        ToolStripMenuItem contrastMenu = new ToolStripMenuItem("Text contrast (classic ClearType)");
        contrastMenu.ToolTipText = "Finer strength control than the presets above, similar to MacType's contrast setting. Affects GDI-rendered text.";
        foreach (NamedValue opt in contrastOptions)
        {
            NamedValue captured = opt;
            ToolStripMenuItem it = new ToolStripMenuItem(opt.Name);
            it.Click += delegate { ApplyContrast(captured.Value); RefreshChecks(); };
            contrastItems.Add(it);
            contrastMenu.DropDownItems.Add(it);
        }
        menu.Items.Add(contrastMenu);

        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem restore = new ToolStripMenuItem("Restore my original settings");
        restore.Click += delegate { RestoreOriginal(); };
        menu.Items.Add(restore);

        ToolStripMenuItem tuner = new ToolStripMenuItem("Open Windows ClearType tuner");
        tuner.Click += delegate { try { Process.Start("cttune.exe"); } catch { } };
        menu.Items.Add(tuner);

        menu.Items.Add(new ToolStripSeparator());
        braveItem = new ToolStripMenuItem("Brave: force grayscale text (patch shortcuts)");
        braveItem.ToolTipText = "Adds --disable-lcd-text to Brave's shortcuts so Brave never uses colour subpixel text.";
        braveItem.Click += delegate { ToggleBrave(); };
        menu.Items.Add(braveItem);

        ToolStripMenuItem braveRestart = new ToolStripMenuItem("Restart Brave now");
        braveRestart.Click += delegate { RestartBrave(); };
        menu.Items.Add(braveRestart);

        menu.Items.Add(new ToolStripSeparator());
        startupItem = new ToolStripMenuItem("Start with Windows");
        startupItem.Click += delegate { ToggleStartup(); };
        menu.Items.Add(startupItem);

        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem hookMenu = new ToolStripMenuItem("System-wide mode (experimental)");
        hookMenu.ToolTipText = "Forces DirectWrite/WinUI apps (Task Manager, Settings, and others the presets above can't reach) to use these settings too, via a small hook loaded into every process. Needs admin once to turn on.";

        hookInstallItem = new ToolStripMenuItem("Enable system-wide mode...");
        hookInstallItem.Click += delegate { OnInstallHook(); };
        hookMenu.DropDownItems.Add(hookInstallItem);

        hookToggleItem = new ToolStripMenuItem("Active");
        hookToggleItem.Click += delegate { OnToggleHookEnabled(); };
        hookMenu.DropDownItems.Add(hookToggleItem);

        hookUninstallItem = new ToolStripMenuItem("Disable and remove completely...");
        hookUninstallItem.Click += delegate { OnUninstallHook(); };
        hookMenu.DropDownItems.Add(hookUninstallItem);

        menu.Items.Add(hookMenu);

        ToolStripMenuItem exit = new ToolStripMenuItem("Exit");
        exit.Click += delegate { ExitApp(); };
        menu.Items.Add(exit);

        menu.Opening += delegate { RefreshChecks(); };

        tray = new NotifyIcon();
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        // Left click opens the same menu as right click.
        tray.MouseUp += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (mi != null) mi.Invoke(tray, null);
            }
        };

        RefreshChecks();

        // If the exe was renamed or moved, keep the "Start with Windows" entry pointing at it.
        if (IsStartupEnabled())
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
            }
            catch { }
        }

        // Brave updates can recreate its shortcuts; quietly re-apply the flag if it is switched on.
        if (BravePref()) { try { PatchBraveShortcuts(true); } catch { } }
    }

    // ---------- Brave support ----------

    static bool BravePref()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(PrefKey))
                return k != null && Convert.ToInt32(k.GetValue("BraveGrayscale", 0), CultureInfo.InvariantCulture) == 1;
        }
        catch { return false; }
    }

    static void SetBravePref(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(PrefKey))
            k.SetValue("BraveGrayscale", on ? 1 : 0, RegistryValueKind.DWord);
    }

    static object ComGet(object o, string name)
    { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
    static void ComSet(object o, string name, object v)
    { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { v }); }

    static List<string> ShortcutFolders(out List<bool> recursive)
    {
        List<bool> rec = new List<bool>();
        recursive = rec;
        List<string> dirs = new List<string>();
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Action<string, bool> add = delegate(string p, bool r)
        { if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) { dirs.Add(p); rec.Add(r); } };
        add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false);
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false);
        add(Environment.GetFolderPath(Environment.SpecialFolder.Programs), true);
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), true);
        add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), false);
        add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\StartMenu"), false);
        return dirs;
    }

    // Adds or removes the flag on every Brave .lnk we can write to. Returns how many were changed.
    static int PatchBraveShortcuts(bool on)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) throw new InvalidOperationException("WScript.Shell is not available.");
        object shell = Activator.CreateInstance(t);
        int changed = 0;
        List<bool> rec;
        List<string> dirs = ShortcutFolders(out rec);
        for (int i = 0; i < dirs.Count; i++)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(dirs[i], "*.lnk",
                    rec[i] ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            }
            catch { continue; }
            foreach (string f in files)
            {
                try
                {
                    object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { f });
                    string target = Convert.ToString(ComGet(sc, "TargetPath"));
                    if (!target.EndsWith("brave.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string args = Convert.ToString(ComGet(sc, "Arguments")) ?? "";
                    bool has = args.IndexOf(BraveFlag, StringComparison.OrdinalIgnoreCase) >= 0;
                    string newArgs = args;
                    if (on && !has) newArgs = (args + " " + BraveFlag).Trim();
                    else if (!on && has)
                        newArgs = args.Replace(BraveFlag, "").Replace("  ", " ").Trim();
                    if (newArgs == args) continue;
                    ComSet(sc, "Arguments", newArgs);
                    sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                    changed++;
                }
                catch { /* not writable (e.g. all-users folder without admin): skip */ }
            }
        }
        return changed;
    }

    void ToggleBrave()
    {
        bool turnOn = !BravePref();
        try
        {
            int n = PatchBraveShortcuts(turnOn);
            SetBravePref(turnOn);
            RefreshChecks();
            string msg = turnOn
                ? "Flag added to " + n + " Brave shortcut(s). Use \"Restart Brave now\", then launch Brave from a shortcut (taskbar, desktop or Start)."
                : "Flag removed from " + n + " Brave shortcut(s). Restart Brave to go back to normal.";
            if (turnOn && n == 0)
                msg = "No writable Brave shortcuts were found. Pin or create a Brave shortcut, then toggle this again.";
            tray.ShowBalloonTip(7000, "FringeFree: Brave", msg, ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(5000, "FringeFree: Brave", ex.Message, ToolTipIcon.Error);
        }
    }

    static string FindBraveExe()
    {
        string[] candidates = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
        };
        foreach (string c in candidates) if (File.Exists(c)) return c;
        try
        {
            foreach (Process p in Process.GetProcessesByName("brave"))
            {
                try { return p.MainModule.FileName; } catch { }
            }
        }
        catch { }
        return null;
    }

    void RestartBrave()
    {
        string exe = FindBraveExe();
        if (exe == null)
        {
            tray.ShowBalloonTip(4000, "FringeFree: Brave", "Could not find brave.exe.", ToolTipIcon.Warning);
            return;
        }
        DialogResult r = MessageBox.Show(
            "Brave will be closed and reopened" + (BravePref() ? " with colour-free text enabled" : "") + ".\n\n" +
            "Tabs only come back if Brave's startup setting is \"Continue where you left off\". " +
            "Save anything important first.\n\nRestart Brave now?",
            "FringeFree", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;

        try
        {
            foreach (Process p in Process.GetProcessesByName("brave"))
            {
                try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
            }
            for (int i = 0; i < 40 && Process.GetProcessesByName("brave").Length > 0; i++) Thread.Sleep(250);
            // Brave may keep background processes alive; a new launch would join them and ignore the flag.
            foreach (Process p in Process.GetProcessesByName("brave"))
            {
                try { p.Kill(); } catch { }
            }
            Thread.Sleep(600);
            string args = BravePref() ? BraveFlag : "";
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = true;
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(5000, "FringeFree: Brave", ex.Message, ToolTipIcon.Error);
        }
    }

    // ---------- registry helpers ----------

    static int ReadSmoothingType()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(DesktopKey))
            {
                object v = k == null ? null : k.GetValue("FontSmoothingType");
                if (v != null) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            }
        }
        catch { }
        return 2;
    }

    static int ReadLevel()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(AvalonKey + @"\DISPLAY1"))
            {
                object v = k == null ? null : k.GetValue("ClearTypeLevel");
                if (v != null) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            }
        }
        catch { }
        return 100;
    }

    static int ReadContrast()
    {
        uint v;
        if (SystemParametersInfo(SPI_GETFONTSMOOTHINGCONTRAST, 0, out v, 0)) return (int)v;
        return 1400; // Windows default
    }

    static int ReadOrientation()
    {
        uint v;
        if (SystemParametersInfo(SPI_GETFONTSMOOTHINGORIENTATION, 0, out v, 0)) return (int)v;
        return FE_FONTSMOOTHINGORIENTATIONRGB; // Windows default
    }

    static void ApplyContrast(int contrast)
    {
        SystemParametersInfo(SPI_SETFONTSMOOTHINGCONTRAST, 0, (IntPtr)contrast, SPIF_UPDATE_AND_BROADCAST);
    }

    static void ApplyOrientation(int orientation)
    {
        SystemParametersInfo(SPI_SETFONTSMOOTHINGORIENTATION, 0, (IntPtr)orientation, SPIF_UPDATE_AND_BROADCAST);
    }

    static List<string> AvalonDisplays()
    {
        List<string> names = new List<string>();
        names.Add("DISPLAY1");
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(AvalonKey))
            {
                if (k != null)
                    foreach (string n in k.GetSubKeyNames())
                        if (n.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase) && !names.Contains(n))
                            names.Add(n);
            }
        }
        catch { }
        return names;
    }

    // ---------- backup / restore ----------

    void EnsureBackup()
    {
        try
        {
            if (File.Exists(backupFile)) return;
            List<string> lines = new List<string>();
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(DesktopKey))
            {
                lines.Add("FontSmoothing=" + Stringify(k == null ? null : k.GetValue("FontSmoothing")));
                lines.Add("FontSmoothingType=" + Stringify(k == null ? null : k.GetValue("FontSmoothingType")));
            }
            foreach (string d in AvalonDisplays())
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(AvalonKey + "\\" + d))
                    lines.Add("Level:" + d + "=" + Stringify(k == null ? null : k.GetValue("ClearTypeLevel")));
            }
            lines.Add("Contrast=" + ReadContrast());
            lines.Add("Orientation=" + ReadOrientation());
            File.WriteAllLines(backupFile, lines.ToArray());
        }
        catch { }
    }

    static string Stringify(object v) { return v == null ? "null" : Convert.ToString(v, CultureInfo.InvariantCulture); }

    void RestoreOriginal()
    {
        try
        {
            if (!File.Exists(backupFile))
            {
                tray.ShowBalloonTip(3000, "FringeFree", "No backup found.", ToolTipIcon.Warning);
                return;
            }
            string fs = null, fst = null, contrastStr = null, orientationStr = null;
            Dictionary<string, string> levels = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(backupFile))
            {
                int i = line.IndexOf('=');
                if (i < 0) continue;
                string key = line.Substring(0, i), val = line.Substring(i + 1);
                if (key == "FontSmoothing") fs = val;
                else if (key == "FontSmoothingType") fst = val;
                else if (key == "Contrast") contrastStr = val;
                else if (key == "Orientation") orientationStr = val;
                else if (key.StartsWith("Level:")) levels[key.Substring(6)] = val;
            }

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(DesktopKey))
            {
                if (fs == null || fs == "null") k.DeleteValue("FontSmoothing", false);
                else k.SetValue("FontSmoothing", fs, RegistryValueKind.String);
                if (fst == null || fst == "null") k.DeleteValue("FontSmoothingType", false);
                else k.SetValue("FontSmoothingType", int.Parse(fst, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
            }
            foreach (KeyValuePair<string, string> kv in levels)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(AvalonKey + "\\" + kv.Key))
                {
                    if (kv.Value == "null") k.DeleteValue("ClearTypeLevel", false);
                    else k.SetValue("ClearTypeLevel", int.Parse(kv.Value, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                }
            }
            if (contrastStr != null) ApplyContrast(int.Parse(contrastStr, CultureInfo.InvariantCulture));
            if (orientationStr != null) ApplyOrientation(int.Parse(orientationStr, CultureInfo.InvariantCulture));

            int t = (fst == null || fst == "null") ? 2 : int.Parse(fst, CultureInfo.InvariantCulture);
            Broadcast(t);
            RefreshChecks();
            tray.ShowBalloonTip(5000, "FringeFree", "Original settings restored. " + RestartHint(), ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(5000, "FringeFree", "Restore failed: " + ex.Message, ToolTipIcon.Error);
        }
    }

    // ---------- applying presets ----------

    void ApplyPreset(Preset p, bool notify)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(DesktopKey))
            {
                k.SetValue("FontSmoothing", "2", RegistryValueKind.String);
                k.SetValue("FontSmoothingType", p.SmoothingType, RegistryValueKind.DWord);
            }
            foreach (string d in AvalonDisplays())
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(AvalonKey + "\\" + d))
                    k.SetValue("ClearTypeLevel", p.Level, RegistryValueKind.DWord);
            }
            Broadcast(p.SmoothingType);
            RefreshChecks();
            if (notify)
                tray.ShowBalloonTip(6000, "FringeFree: " + p.Name, RestartHint(), ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(5000, "FringeFree", "Could not apply: " + ex.Message, ToolTipIcon.Error);
        }
    }

    static void Broadcast(int smoothingType)
    {
        // Updates the live system parameters and notifies running windows.
        SystemParametersInfo(SPI_SETFONTSMOOTHING, 1, IntPtr.Zero, SPIF_UPDATE_AND_BROADCAST);
        SystemParametersInfo(SPI_SETFONTSMOOTHINGTYPE, 0, (IntPtr)smoothingType, SPIF_UPDATE_AND_BROADCAST);
    }

    static string RestartHint()
    {
        List<string> running = new List<string>();
        string[,] browsers = {
            { "brave", "Brave" }, { "chrome", "Chrome" }, { "msedge", "Edge" },
            { "firefox", "Firefox" }, { "vivaldi", "Vivaldi" }, { "opera", "Opera" }
        };
        for (int i = 0; i < browsers.GetLength(0); i++)
        {
            try { if (Process.GetProcessesByName(browsers[i, 0]).Length > 0) running.Add(browsers[i, 1]); }
            catch { }
        }
        if (running.Count == 0) return "Applied. Some apps need a restart to pick it up.";
        return "Applied. Fully close and reopen " + string.Join(", ", running.ToArray()) +
               " (and any app that still looks fringed) to pick it up.";
    }

    // ---------- preview ----------

    void ShowPreview()
    {
        if (previewForm == null || previewForm.IsDisposed)
        {
            previewForm = new PreviewForm();
            previewForm.Show();
        }
        else
        {
            previewForm.Activate();
        }
    }

    // ---------- system-wide hook ----------

    void OnInstallHook()
    {
        DialogResult r = MessageBox.Show(
            "This installs a small native component that gets loaded into every program that draws its own text (via AppInit_DLLs), so apps that ignore the settings above - Task Manager, Settings, and similar - get the same rendering too.\n\n" +
            "This is a materially bigger step than anything else in FringeFree:\n" +
            "- It needs administrator rights once, now, to set up.\n" +
            "- It runs inside every such program on your PC, not just FringeFree's own.\n" +
            "- Security software may flag or quarantine it, since the technique (code loaded into other processes) is the same one malware uses.\n" +
            "- Explorer and core system processes are excluded by default; everything else is included unless you edit the list yourself (%ProgramData%\\FringeFree\\hook.cfg).\n\n" +
            "Continue?",
            "FringeFree - Enable system-wide mode", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;

        bool ok = SystemWideHook.LaunchElevated("--install-hook");
        tray.ShowBalloonTip(6000, "FringeFree",
            ok ? "System-wide mode installed and active." : "Install didn't complete - see the admin-prompt window for the reason, or it was cancelled.",
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
        RefreshChecks();
    }

    void OnUninstallHook()
    {
        bool ok = SystemWideHook.LaunchElevated("--uninstall-hook");
        tray.ShowBalloonTip(5000, "FringeFree",
            ok ? "System-wide mode removed." : "Removal didn't complete or was cancelled.",
            ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
        RefreshChecks();
    }

    void OnToggleHookEnabled()
    {
        if (!SystemWideHook.IsInstalled())
        {
            tray.ShowBalloonTip(5000, "FringeFree", "Enable system-wide mode first - it needs the one-time admin install.", ToolTipIcon.Info);
            return;
        }
        bool enabling = !SystemWideHook.IsEnabled();
        if (!SystemWideHook.SetEnabled(enabling))
            tray.ShowBalloonTip(5000, "FringeFree", "Couldn't change that - try \"Enable system-wide mode\" again to repair its permissions.", ToolTipIcon.Warning);
        RefreshChecks();
    }

    // ---------- UI state ----------

    void RefreshChecks()
    {
        int type = ReadSmoothingType();
        int level = ReadLevel();
        Preset active = null;
        for (int i = 0; i < presets.Length; i++)
        {
            bool match = presets[i].SmoothingType == type && presets[i].Level == level;
            presetItems[i].Checked = match;
            if (match) active = presets[i];
        }
        int orientation = ReadOrientation();
        for (int i = 0; i < orientationOptions.Length; i++)
            orientationItems[i].Checked = orientationOptions[i].Value == orientation;
        int contrast = ReadContrast();
        for (int i = 0; i < contrastOptions.Length; i++)
            contrastItems[i].Checked = contrastOptions[i].Value == contrast;

        startupItem.Checked = IsStartupEnabled();
        braveItem.Checked = BravePref();

        bool hookInstalled = SystemWideHook.IsInstalled();
        hookInstallItem.Enabled = !hookInstalled;
        hookUninstallItem.Enabled = hookInstalled;
        hookToggleItem.Enabled = hookInstalled;
        hookToggleItem.Checked = hookInstalled && SystemWideHook.IsEnabled();
        hookToggleItem.Text = hookInstalled ? "Active" : "Active (install first)";
        SetIcon(active == null ? Color.FromArgb(150, 60, 160) : active.IconColor);
        tray.Text = "FringeFree - " + (active == null ? "custom settings" : ShortName(active));
    }

    static string ShortName(Preset p)
    {
        int i = p.Name.IndexOf(" (");
        return i > 0 ? p.Name.Substring(0, i) : p.Name;
    }

    void SetIcon(Color c)
    {
        using (Bitmap bmp = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using (GraphicsPath path = RoundRect(new Rectangle(1, 1, 30, 30), 7))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, path);
            using (Font f = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString("Aa", f, Brushes.White, new RectangleF(0, 0, 32, 32), sf);
            }
            IntPtr h = bmp.GetHicon();
            Icon ic = Icon.FromHandle(h);
            tray.Icon = ic;
            if (currentHIcon != IntPtr.Zero) DestroyIcon(currentHIcon);
            currentHIcon = h;
        }
    }

    static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- startup ----------

    static bool IsStartupEnabled()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }
        catch { return false; }
    }

    void ToggleStartup()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (IsStartupEnabled()) k.DeleteValue(RunName, false);
                else k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
            }
            RefreshChecks();
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(4000, "FringeFree", ex.Message, ToolTipIcon.Error);
        }
    }

    void ExitApp()
    {
        tray.Visible = false;
        tray.Dispose();
        if (currentHIcon != IntPtr.Zero) DestroyIcon(currentHIcon);
        if (previewForm != null && !previewForm.IsDisposed) previewForm.Close();
        ExitThread();
    }
}
