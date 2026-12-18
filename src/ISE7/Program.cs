// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;

namespace Ise7;

static class Program
{
    public static void Info(string m) => Log.Write(m);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern void GetStartupInfoW(ref STARTUPINFO si);

    static int ForwardToPwsh(string[] args)
    {
        var pwsh = System.IO.Path.Combine(AppContext.BaseDirectory, "pwsh.exe");
        Log.Write("Aufruf mit PowerShell-Parametern → pwsh.exe " + string.Join(" ", args));
        try
        {
            var psi = new ProcessStartInfo(pwsh) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory, RedirectStandardError = true };
            // Fensterstil bewusst NICHT weiterreichen (wie 3.0.10): ein SW_HIDE würde sonst auch das erste Formular
            // des Skripts unsichtbar machen; -WindowStyle Hidden in den Argumenten wertet pwsh.exe selbst aus.
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            GetStartupInfoW(ref si);
            Log.Write($"Startinfo: Flags 0x{si.dwFlags:X}, ShowWindow {si.wShowWindow}");
            foreach (var a in args) psi.ArgumentList.Add(a);
            var sw = Stopwatch.StartNew();
            using var p = Process.Start(psi)!;
            Log.Write($"pwsh.exe gestartet: PID {p.Id}");
            var err = new System.Text.StringBuilder();
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
            p.BeginErrorReadLine();
            p.WaitForExit();
            var text = err.ToString().Trim();
            Log.Write($"pwsh.exe beendet: Exitcode {p.ExitCode} nach {sw.Elapsed.TotalSeconds:0.0} s" + (text.Length > 0 ? "\n" + text : ""));
            if (text.Length > 0 && (p.ExitCode != 0 || sw.Elapsed.TotalSeconds < 15))
                MessageBox.Show(text.Length > 3000 ? text[..3000] + " …" : text, "ISE7 – Fehler im gestarteten PowerShell-Skript", MessageBoxButton.OK, MessageBoxImage.Warning);
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Write("pwsh.exe konnte nicht gestartet werden: " + ex.Message);
            MessageBox.Show("pwsh.exe konnte nicht gestartet werden:\n" + ex.Message, "ISE7", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Ise7.Core.CimRuntime.InstallResolver();
        if (args.Length > 0 && args[0].StartsWith("-") && args[0] != "--engine")
        {   // Aufruf wie powershell.exe/pwsh.exe (Skripte starten sich über (Get-Process -Id $PID).Path neu) → an pwsh.exe weiterreichen
            Environment.Exit(ForwardToPwsh(args));
            return;
        }
        if (args.Length >= 2 && args[0] == "--engine")
        {   // PowerShell-Prozess einer Registerkarte (ohne Oberfläche)
            Log.Write("Hintergrundprozess gestartet");
            HiddenConsole.Ensure();
            if (args.Length >= 3 && long.TryParse(args[2], out var owner)) LoginParent.Start(new IntPtr(owner));
            Environment.Exit(Ise7.Core.EngineServer.Run(args[1], Log.Write));
            return;
        }
        HiddenConsole.Ensure();
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write("Unbehandelter Fehler: " + e.Exception);
            MessageBox.Show(e.Exception.ToString(), "ISE7 – unerwarteter Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        Log.Write($"ISE7 {typeof(Program).Assembly.GetName().Version} gestartet, Windows {Environment.OSVersion.Version}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Absturz: " + e.ExceptionObject);
        var w = new MainWindow(args);
        app.Run(w);
    }
}

/// <summary>
/// Wie die PowerShell ISE: ein unsichtbares Konsolenfenster.
/// - native Programme (ipconfig, ping, git …) öffnen kein eigenes Fenster und liefern die richtige Codepage,
/// - Anmeldungen über Windows (WAM, z. B. Connect-ExchangeOnline, Connect-MgGraph) brauchen ein Fensterhandle:
///   MSAL nimmt GetAncestor(GetConsoleWindow(), GA_ROOTOWNER). Deshalb gehört das versteckte Konsolenfenster
///   dem ISE7-Hauptfenster → das Windows-Anmeldefenster erscheint über ISE7 statt eines Browsers.
/// </summary>
static class HiddenConsole
{
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 pe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 pe);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    public static IntPtr Window { get; private set; }

    public static void Ensure()
    {
        if (GetConsoleWindow() != IntPtr.Zero) { Window = GetConsoleWindow(); return; }
        try { if (WithWindow()) { Program.Info("Konsole: verstecktes Konsolenfenster " + Window); return; } } catch (Exception ex) { Program.Info("Konsole mit Fenster fehlgeschlagen: " + ex.Message); }
        WithoutWindow();
        Program.Info("Konsole: ohne Fenster (Windows-Anmeldung nutzt dann ggf. den Browser)");
    }

    /// <summary>conhost ausdrücklich starten (kein Windows Terminal), versteckt, und dessen Konsole übernehmen.</summary>
    static bool WithWindow()
    {
        var conhost = System.IO.Path.Combine(Environment.SystemDirectory, "conhost.exe");
        if (!System.IO.File.Exists(conhost)) return false;
        var host = Process.Start(new ProcessStartInfo(conhost, "cmd.exe /d /c pause >nul")
        { UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (host == null) return false;
        int cmd = 0;
        for (int i = 0; i < 80 && cmd == 0; i++) { cmd = ChildOf(host.Id, "cmd.exe"); if (cmd == 0) Thread.Sleep(25); }
        bool ok = false;
        if (cmd != 0)
            for (int i = 0; i < 40; i++) { if (AttachConsole(cmd)) { ok = true; break; } Thread.Sleep(25); }
        try { if (cmd != 0) Process.GetProcessById(cmd).Kill(); } catch { }
        if (!ok) { try { host.Kill(); } catch { } return false; }
        Window = GetConsoleWindow();
        if (Window == IntPtr.Zero) { FreeConsole(); try { host.Kill(); } catch { } return false; }
        ShowWindow(Window, 0);   // SW_HIDE (falls conhost den Startmodus ignoriert)
        return true;
    }

    static int ChildOf(int parent, string exe)
    {
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
        try
        {
            var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32FirstW(snap, ref pe)) return 0;
            do { if (pe.th32ParentProcessID == parent && string.Equals(pe.szExeFile, exe, StringComparison.OrdinalIgnoreCase)) return (int)pe.th32ProcessID; }
            while (Process32NextW(snap, ref pe));
            return 0;
        }
        finally { CloseHandle(snap); }
    }

    static void WithoutWindow()
    {
        try
        {
            // cmd mit CREATE_NO_WINDOW bekommt eine unsichtbare Konsole; wir hängen uns daran und beenden cmd wieder.
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause >nul") { CreateNoWindow = true, UseShellExecute = false });
            if (p == null) return;
            for (int i = 0; i < 40; i++)
            {
                if (AttachConsole(p.Id)) break;
                Thread.Sleep(25);
            }
            try { p.Kill(); } catch { }
        }
        catch { }
    }

    /// <summary>Konsolenfenster dem Hauptfenster unterordnen (Bezugsfenster für Windows-Anmeldedialoge).</summary>
    public static void SetOwner(IntPtr main)
    {
        if (Window == IntPtr.Zero || main == IntPtr.Zero) return;
        try { SetWindowLongPtr(Window, -8, main); ShowWindow(Window, 0); } catch { }
    }
}

/// <summary>
/// Bezugsfenster für Windows-Anmeldedialoge (WAM) im PowerShell-Hintergrundprozess.
/// Exchange Online/Graph nehmen GetAncestor(GetConsoleWindow(), GA_ROOTOWNER). Das muss ein Fenster DIESES Prozesses sein –
/// deshalb ein unsichtbares 1-Pixel-Fenster, das mittig über dem ISE7-Hauptfenster liegt und dem das Konsolenfenster gehört.
/// Der Anmeldedialog erscheint so über ISE7.
/// </summary>
static class LoginParent
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    public static void Start(IntPtr ui)
    {
        var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            try
            {
                var w = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
                    ShowInTaskbar = false, ShowActivated = false, Width = 1, Height = 1, ResizeMode = ResizeMode.NoResize, Title = "ISE7 – Anmeldung",
                    Left = -32000, Top = -32000,
                };
                w.Show();
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                void Center()
                {
                    if (!IsWindow(ui) || !GetWindowRect(ui, out var r)) return;
                    SetWindowPos(h, IntPtr.Zero, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 3, 1, 1, 0x0010 | 0x0004);   // NOACTIVATE | NOZORDER
                }
                Center();
                HiddenConsole.SetOwner(h);
                Ise7.Core.EngineServer.LoginParent = h;
                Program.Info("Anmelde-Bezugsfenster " + h + " (ISE7-Fenster " + ui + ")");
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += (_, _) => Center();
                timer.Start();
                ready.Set();
                System.Windows.Threading.Dispatcher.Run();
            }
            catch (Exception ex) { Program.Info("Anmelde-Bezugsfenster fehlgeschlagen: " + ex.Message); HiddenConsole.SetOwner(ui); ready.Set(); }
        }) { IsBackground = true, Name = "ISE7-Anmeldefenster" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait(5000);
    }
}
