// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Reflection;
using Microsoft.PowerShell;

namespace Ise7.Core;

/// <summary>
/// Ein PowerShell-7-Runspace mit eigenem STA-Thread, Ausführungswarteschlange, Eingabe- und Debugger-Steuerung,
/// Remotesitzungen (Enter-PSSession / Enter-PSHostProcess über PushRunspace) und verschachtelten Eingabeaufforderungen.
/// </summary>
public sealed class Engine : IEngine
{
    sealed record DebugItem(string Command, Action<string?>? Reply);

    readonly IFrontend fe;
    readonly BlockingCollection<Action> work = new();
    readonly Thread thread;
    readonly SemaphoreSlim gate = new(1, 1);
    Runspace rs = null!;
    volatile Runspace? pushed;
    volatile PowerShell? current;
    volatile BlockingCollection<string?>? inputWait;
    volatile BlockingCollection<DebugItem>? debugWait;
    volatile BlockingCollection<(string? Script, string? Echo)>? nestedWait;
    volatile EngineState state = EngineState.Starting;
    volatile bool syncingBreakpoints, exitNested;
    int nestedLevel;

    public IseHost Host { get; }
    public EngineState State => state;
    public string Prompt { get; private set; } = "PS> ";
    public bool LoadProfiles { get; set; } = true;
    public string ProfileName { get; set; } = "Microsoft.ISE7_profile.ps1";
    /// <summary>Variablen, die beim Start angelegt werden (z. B. $psISE).</summary>
    public Dictionary<string, object> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Skript, das nach dem Öffnen und vor den Profilen läuft (psedit, Out-GridView …).</summary>
    public string? StartupScript { get; set; }
    public event Action? Ready;

    public Runspace LocalRunspace => rs;
    public Runspace CurrentRunspace => pushed ?? rs;
    public bool IsRemote => pushed != null;
    public string? RemoteName { get; private set; }
    public bool IsEngineThread => Thread.CurrentThread == thread;
    public bool InNestedPrompt => nestedWait != null;
    public int ProcessId => Environment.ProcessId;
    /// <summary>Beim Start die neueste MSAL vorab laden (siehe IdentityPreload).</summary>
    public bool PreloadIdentity { get; set; } = true;
    /// <summary>Registerkarte läuft mit Windows PowerShell 5.1 (powershell.exe als Unterprozess, wie eine dauerhafte Remotesitzung).</summary>
    public bool WindowsPowerShell { get; set; }
    /// <summary>Anzeigename (RemoteName) einer Windows-PowerShell-5.1-Registerkarte.</summary>
    public const string WinPsName = "Windows PowerShell 5.1";
    volatile Runspace? winPs;
    /// <summary>Die Sitzung ist gerade das lokale Windows PowerShell 5.1 (Dateien sind lokal, keine Remote-Dateien).</summary>
    public bool IsWinPs => pushed != null && pushed == winPs;
    public ConsoleColor GetStreamColor(string name, ConsoleColor def) => Host.StreamColor(name, def);
    public void SetStreamColor(string name, ConsoleColor c) => Host.SetStreamColor(name, c);
    public void ResetStreamColors() => Host.ResetStreamColors();

    public Engine(IFrontend fe)
    {
        this.fe = fe;
        Host = new IseHost(this, fe);
        thread = new Thread(Loop) { IsBackground = true, Name = "ISE7-Engine" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start()
    {
        work.Add(Open);
        thread.Start();
    }

    void Loop()
    {
        foreach (var a in work.GetConsumingEnumerable())
        {
            try { a(); }
            catch (Exception ex) { fe.Write("Interner Fehler: " + ex + "\n", ConsoleColor.Red); }
        }
    }

    void SetState(EngineState s)
    {
        state = s;
        fe.StateChanged(s, s == EngineState.Debugging ? "[DBG]: " + Prompt : Prompt);
    }

    void Open()
    {
        var iss = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows()) iss.ExecutionPolicy = ExecutionPolicy.RemoteSigned;
        iss.ThreadOptions = PSThreadOptions.UseCurrentThread;
        foreach (var (n, v) in Variables)
            iss.Variables.Add(new SessionStateVariableEntry(n, v, "ISE7", ScopedItemOptions.ReadOnly | ScopedItemOptions.AllScope));
        if (PreloadIdentity) IdentityPreload.Run(m => Diagnostic?.Invoke(m));
        IdentityPreload.Watch(m => Diagnostic?.Invoke(m));
        IdentityResolver.Register(m => Diagnostic?.Invoke(m));
        rs = RunspaceFactory.CreateRunspace(Host, iss);
        rs.ThreadOptions = PSThreadOptions.UseCurrentThread;
        Diagnostic?.Invoke("Runspace wird geöffnet …");
        rs.Open();
        Diagnostic?.Invoke("Runspace offen");
        rs.Debugger.SetDebugMode(DebugModes.LocalScript);
        rs.Debugger.DebuggerStop += OnDebuggerStop;
        rs.Debugger.BreakpointUpdated += OnBreakpointUpdated;
        Runspace.DefaultRunspace = rs;

        // $PSHOME (mit pwsh.exe) ans Ende von PATH: Skripte finden pwsh.exe per Get-Command; installiertes PowerShell 7 hat Vorrang
        try
        {
            var ph = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!path.Split(Path.PathSeparator).Any(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar), ph, StringComparison.OrdinalIgnoreCase)))
                Environment.SetEnvironmentVariable("PATH", path.TrimEnd(Path.PathSeparator) + Path.PathSeparator + ph);
        }
        catch { }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell");
        var pshome = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var profiles = new[]
        {
            ("AllUsersAllHosts", Path.Combine(pshome, "profile.ps1")),
            ("AllUsersCurrentHost", Path.Combine(pshome, ProfileName)),
            ("CurrentUserAllHosts", Path.Combine(docs, "profile.ps1")),
            ("CurrentUserCurrentHost", Path.Combine(docs, ProfileName)),
        };
        using (var ps = PowerShell.Create())
        {
            ps.Runspace = rs;
            ps.AddScript("""
                param($home2, $p)
                $global:PROFILE = [psobject]$p[3][1]
                foreach ($e in $p) { $global:PROFILE | Add-Member -NotePropertyName $e[0] -NotePropertyValue $e[1] -Force }
                Set-Location -LiteralPath $home2
                """).AddArgument(home).AddArgument(profiles.Select(p => new object[] { p.Item1, p.Item2 }).ToArray());
            ps.Invoke();
        }
        gate.Wait();
        try
        {
            if (!string.IsNullOrWhiteSpace(StartupScript)) { RunCore(StartupScript, false, null); Diagnostic?.Invoke("Startskript fertig"); }
            if (WindowsPowerShell && StartWinPs()) { }
            else if (LoadProfiles)
                foreach (var (_, path) in profiles.DistinctBy(p => p.Item2))
                    if (File.Exists(path)) { Diagnostic?.Invoke("Profil wird geladen: " + path); RunCore(". " + Quote(path), false, null); Diagnostic?.Invoke("Profil fertig"); }
        }
        finally { gate.Release(); }
        UpdatePrompt();
        SetState(EngineState.Idle);
        Ready?.Invoke();
    }

    public static string Quote(string path) => "'" + path.Replace("'", "''") + "'";

    // =====================================================================  Ausführen

    /// <summary>Befehl in die Warteschlange (Konsole, F5, F8). echo = was in der Konsole als Befehl angezeigt wird.</summary>
    public void Execute(string script, string? echo) => Enqueue(script, echo, null, null);

    /// <summary>Skriptblock ausführen (Add-Ons-Menü) – ohne Echo in der Konsole.</summary>
    public void ExecuteScriptBlock(ScriptBlock sb) => Enqueue(null, null, sb, null);

    /// <summary>Ausführen und warten ($psISE.CurrentPowerShellTab.InvokeSynchronous). Nicht vom eigenen Engine-Thread aufrufen.</summary>
    public bool ExecuteAndWait(string script, string? echo, int timeoutMs)
    {
        if (IsEngineThread) throw new InvalidOperationException("InvokeSynchronous kann nicht in derselben PowerShell-Registerkarte aufgerufen werden.");
        using var done = new ManualResetEventSlim();
        Enqueue(script, echo, null, done);
        return done.Wait(timeoutMs <= 0 ? Timeout.Infinite : timeoutMs);
    }

    void Enqueue(string? script, string? echo, ScriptBlock? sb, ManualResetEventSlim? done)
    {
        if (nestedWait is { } nq && script != null) { nq.Add((script, echo)); done?.Set(); return; }
        work.Add(() =>
        {
            gate.Wait();
            try
            {
                SetState(EngineState.Busy);
                if (echo != null) fe.Write(Prompt + echo + "\n");
                RunCore(script, true, sb);
            }
            finally
            {
                UpdatePrompt();
                gate.Release();
                SetState(EngineState.Idle);
                try { done?.Set(); } catch (ObjectDisposedException) { }
            }
        });
    }

    /// <summary>PowerShell-Instanz für den lokalen Runspace (in einer verschachtelten Eingabe als geschachtelte Pipeline).</summary>
    PowerShell NewLocal()
    {
        if (nestedLevel > 0 && IsEngineThread) return PowerShell.Create(RunspaceMode.CurrentRunspace);
        var ps = PowerShell.Create();
        ps.Runspace = rs;
        return ps;
    }

    void RunCore(string? script, bool history, ScriptBlock? sb)
    {
        var remote = pushed;
        if (remote != null && remote == winPs && script != null && IsLeaveCommand(script))
        {
            if (script.Trim().TrimEnd(';').Trim().Equals("exit", StringComparison.OrdinalIgnoreCase)) { RequestExit(0); return; }   // wie die ISE: Registerkarte schließen
            fe.Write("Diese Registerkarte läuft mit Windows PowerShell 5.1 – sie lässt sich nicht verlassen. Für PowerShell 7 eine neue Registerkarte öffnen (Strg+T), schließen mit Strg+W.\n", ConsoleColor.Yellow);
            return;
        }
        if (remote != null && script != null && TryRemotePsedit(script, remote, remote == winPs)) return;
        PowerShell ps;
        if (remote != null) { ps = PowerShell.Create(); ps.Runspace = remote; }
        else ps = NewLocal();
        using (ps)
        {
            current = ps;
            try
            {
                if (sb != null) ps.AddScript("& $args[0]").AddArgument(sb);
                else ps.AddScript(script!, false);
                ps.Commands.Commands[0].MergeMyResults(PipelineResultTypes.Error, PipelineResultTypes.Output);
                ps.AddCommand("Out-Default");
                ps.Invoke(null, new PSInvocationSettings { AddToHistory = history && sb == null });
            }
            catch (Exception ex) when (IsStopped(ex)) { }
            catch (Exception) when (remote != null && pushed != remote) { }   // Sitzung während des Befehls verlassen (Exit-PSSession)
            catch (Exception ex) when (remote != null && script != null && IsOutDefaultMissing(ex)) { RunRemoteFormatLocal(script, remote); }
            catch (Exception ex) when (ex.GetType().Name == "ExitNestedPromptException") { exitNested = true; }
            catch (Exception ex) { ReportException(ex); }
            finally { current = null; }
        }
    }

    static readonly System.Text.RegularExpressions.Regex LeaveCommand =
        new(@"^\s*(exit|Exit-PSSession)\s*;?\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static bool IsLeaveCommand(string script) => LeaveCommand.IsMatch(script);

    static bool IsStopped(Exception ex) => ex is PipelineStoppedException || ex.InnerException is PipelineStoppedException;

    static bool IsOutDefaultMissing(Exception ex) =>
        ex is RemoteException or CommandNotFoundException && ex.Message.Contains("Out-Default", StringComparison.OrdinalIgnoreCase);

    /// <summary>Eingeschränkte Endpunkte (JEA) ohne Out-Default: remote ausführen, lokal formatieren.</summary>
    void RunRemoteFormatLocal(string script, Runspace remote)
    {
        using var ps = PowerShell.Create();
        ps.Runspace = remote;
        current = ps;
        try
        {
            ps.AddScript(script, false);
            var results = ps.Invoke();
            using var local = NewLocal();
            local.AddCommand("Out-Default");
            var input = new List<object>(results);
            input.AddRange(ps.Streams.Error.Select(e => (object)new PSObject(e).Also(p => p.Properties.Add(new PSNoteProperty("writeErrorStream", true)))));
            local.Invoke(input);
        }
        catch (Exception ex) when (IsStopped(ex)) { }
        catch (Exception ex) { ReportException(ex); }
        finally { current = null; }
    }

    void ReportException(Exception ex)
    {
        if (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        if (ex is ParseException pe)
        {   // Syntaxfehler direkt ausgeben (die Fehleransicht liefert hier nichts)
            foreach (var e in pe.Errors ?? Array.Empty<ParseError>())
                fe.Write($"Syntaxfehler Zeile {e.Extent.StartLineNumber}, Spalte {e.Extent.StartColumnNumber}: {e.Message}\n    {e.Extent.StartScriptPosition.Line}\n", ConsoleColor.Red);
            if (pe.Errors == null || pe.Errors.Length == 0) fe.Write(pe.Message + "\n", ConsoleColor.Red);
            return;
        }
        var er = (ex as IContainsErrorRecord)?.ErrorRecord ?? new ErrorRecord(ex, "ISE7.Fehler", ErrorCategory.NotSpecified, null);
        try
        {
            var pso = new PSObject(er);
            pso.Properties.Add(new PSNoteProperty("writeErrorStream", true));
            using var ps = NewLocal();
            ps.AddScript("param($e) $global:Error.Insert(0, $e)").AddArgument(er).AddStatement();
            ps.AddCommand("Out-Default");
            ps.Invoke(new[] { pso });
        }
        catch { fe.Write(er + "\n", ConsoleColor.Red); }
    }

    void UpdatePrompt()
    {
        var remote = pushed;
        string r;
        try
        {
            PowerShell ps;
            if (remote != null) { ps = PowerShell.Create(); ps.Runspace = remote; }
            else ps = NewLocal();
            using (ps)
            {
                ps.AddCommand("prompt");
                r = string.Concat(ps.Invoke().Select(o => o?.ToString()));
            }
            if (string.IsNullOrWhiteSpace(r)) r = "PS> ";
        }
        catch { r = "PS> "; }
        if (remote != null && remote == winPs) r = System.Text.RegularExpressions.Regex.Replace(r, @"^\[[^\]]*\]:\s*", "");   // lokal: kein [Rechner]:-Präfix
        Prompt = remote != null && remote != winPs && !r.StartsWith("[") ? $"[{RemoteName}]: {r}" : r;
    }

    /// <summary>Konsolen-Eingabe: geht an Read-Host, an den Debugger, an die verschachtelte Eingabe oder wird ausgeführt.</summary>
    public void Submit(string text)
    {
        if (inputWait is { } iw) { iw.Add(text); return; }
        if (debugWait is { } dw) { dw.Add(new DebugItem(text, null)); return; }
        Execute(text, text);
    }

    /// <summary>Wird vom Host (Engine-Thread) aufgerufen; blockiert bis Submit.</summary>
    internal string? ReadInput(string prompt, bool secure)
    {
        var q = new BlockingCollection<string?>();
        var before = state;
        inputWait = q;
        SetState(EngineState.Input);
        if (prompt.Length > 0) fe.Write(prompt + ": ");
        fe.InputRequested(prompt, secure);
        var r = q.Take();
        inputWait = null;
        fe.Write((r == null ? "" : secure ? new string('*', r.Length) : r) + "\n");
        SetState(before == EngineState.Input ? EngineState.Busy : before);
        if (r == null) throw new PipelineStoppedException();
        return r;
    }

    /// <summary>Strg+Pause: laufenden Befehl abbrechen.</summary>
    public void Stop()
    {
        inputWait?.Add(null);
        debugWait?.Add(new DebugItem("q", null));
        var ps = current;
        if (ps != null) ThreadPool.QueueUserWorkItem(_ => { try { ps.Stop(); } catch { } });
    }

    // =====================================================================  exit / verschachtelte Eingabe

    internal void RequestExit(int code) => fe.ExitRequested(code);

    /// <summary>$Host.EnterNestedPrompt() bzw. Suspend im Debugger: eigene Eingabeschleife auf dem Engine-Thread.</summary>
    internal void NestedPrompt()
    {
        if (!IsEngineThread) throw new InvalidOperationException("EnterNestedPrompt geht nur im Pipeline-Thread.");
        var q = new BlockingCollection<(string? Script, string? Echo)>();
        var outerWait = nestedWait;
        var outerState = state;
        var outerPrompt = Prompt;
        var outerCurrent = current;
        nestedWait = q;
        nestedLevel++;
        exitNested = false;
        try
        {
            UpdatePrompt();
            SetState(EngineState.Idle);
            while (!exitNested)
            {
                var (script, echo) = q.Take();
                if (script == null) break;
                SetState(EngineState.Busy);
                if (echo != null) fe.Write(Prompt + echo + "\n");
                RunCore(script, true, null);
                if (exitNested) break;
                UpdatePrompt();
                SetState(EngineState.Idle);
            }
        }
        finally
        {
            nestedLevel--;
            nestedWait = outerWait;
            current = outerCurrent;
            Prompt = outerPrompt;
            exitNested = false;
            SetState(outerState);
        }
    }

    internal void ExitNestedPrompt()
    {
        exitNested = true;
        nestedWait?.Add((null, null));
    }

    // =====================================================================  Windows PowerShell 5.1

    volatile bool winPsStarting, disposed;

    /// <summary>
    /// powershell.exe (5.1) als Unterprozess starten und wie Enter-PSSession „hineingehen“. Alles, was danach eingegeben oder
    /// per F5/F8 ausgeführt wird, läuft in Windows PowerShell 5.1 (Module wie PnP.PowerShell 1.x, -UseWebLogin, WinForms …).
    /// Ergebnis false → bleibt PowerShell 7 (Meldung wurde ausgegeben).
    /// </summary>
    bool StartWinPs()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        // nur für Tests unter Linux: statt powershell.exe einen anderen lokalen PowerShell-Prozess verwenden
        var testCmd = Environment.GetEnvironmentVariable("ISE7_WINPS_TEST_CMD");
        if (testCmd != null) exe = Path.Combine(Path.GetTempPath(), "powershell.exe");
        if (testCmd == null && (!OperatingSystem.IsWindows() || !File.Exists(exe)))
        {
            fe.Write("Windows PowerShell 5.1 ist auf diesem Rechner nicht vorhanden – diese Registerkarte läuft mit PowerShell 7.\n", ConsoleColor.Yellow);
            return false;
        }
        Diagnostic?.Invoke("Windows PowerShell 5.1 wird gestartet …");
        winPsStarting = true;
        try
        {
            // derselbe Weg wie eine eingetippte Remotesitzung: Enter-PSSession ruft PushRunspace dieses Hosts auf
            RunCore(testCmd ?? "Enter-PSSession -Session (New-PSSession -UseWindowsPowerShell -Name 'WinPS51' -ErrorAction Stop)", false, null);
        }
        finally { winPsStarting = false; }
        if (winPs == null)
        {
            fe.Write("Windows PowerShell 5.1 konnte nicht gestartet werden – diese Registerkarte läuft mit PowerShell 7.\n", ConsoleColor.Yellow);
            return false;
        }
        Diagnostic?.Invoke("Windows PowerShell 5.1 läuft");

        var docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell");
        var pshome = Path.GetDirectoryName(exe)!;
        // Wie die ISE 5.1, aber ohne deren ISE-Profile (Microsoft.PowerShellISE_profile.ps1 erwartet das ISE-Objektmodell)
        var profiles = new[]
        {
            ("AllUsersAllHosts", Path.Combine(pshome, "profile.ps1")),
            ("AllUsersCurrentHost", Path.Combine(pshome, "Microsoft.PowerShellISE_profile.ps1")),
            ("CurrentUserAllHosts", Path.Combine(docs, "profile.ps1")),
            ("CurrentUserCurrentHost", Path.Combine(docs, "Microsoft.PowerShellISE_profile.ps1")),
        };
        try
        {
            using var ps = PowerShell.Create();
            ps.Runspace = winPs;
            ps.AddScript("""
                param($home2, $p)
                # wie in PowerShell 7 dieser ISE: lokale Skripte und Modul-Dateien erlauben (nur dieser Prozess, Gruppenrichtlinien haben Vorrang)
                if ((Get-ExecutionPolicy) -in 'Restricted', 'Undefined') { try { Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned -Force -ErrorAction Stop } catch { } }
                $global:PROFILE = [psobject]$p[3][1]
                foreach ($e in $p) { $global:PROFILE | Add-Member -NotePropertyName $e[0] -NotePropertyValue $e[1] -Force }
                Set-Location -LiteralPath $home2
                # Der Prozess wird versteckt gestartet; Windows wendet das auf das ERSTE Fenster an – das wäre sonst z. B. das
                # Anmeldefenster von Connect-PnPOnline -UseWebLogin. Ein unsichtbares Formular „verbraucht“ diese Vorgabe.
                if ($env:OS -eq 'Windows_NT') {
                    try {
                        Add-Type -AssemblyName System.Windows.Forms
                        $f = New-Object System.Windows.Forms.Form -Property @{ ShowInTaskbar = $false; Opacity = 0; StartPosition = 'Manual'; Location = New-Object System.Drawing.Point(-32000, -32000); Size = New-Object System.Drawing.Size(1, 1) }
                        $f.Show(); $f.Close(); $f.Dispose()
                    } catch { }
                }
                """).AddArgument(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).AddArgument(profiles.Select(p => new object[] { p.Item1, p.Item2 }).ToArray());
            ps.Invoke();
        }
        catch (Exception ex) { Diagnostic?.Invoke("WinPS-Einrichtung: " + ex.Message); }
        if (LoadProfiles)
            foreach (var (n, path) in profiles)
                if (n.EndsWith("AllHosts") && File.Exists(path)) { Diagnostic?.Invoke("WinPS-Profil wird geladen: " + path); RunCore(". " + Quote(path), false, null); }
        return true;
    }

    // =====================================================================  Remotesitzung

    internal void PushRunspace(Runspace r)
    {
        if (pushed != null) throw new InvalidOperationException("Es ist bereits eine Remotesitzung aktiv. Zuerst Exit-PSSession.");
        RemoteName = winPsStarting ? WinPsName : r.ConnectionInfo switch
        {
            NamedPipeConnectionInfo np => "Process:" + np.ProcessId,
            VMConnectionInfo vm => vm.ComputerName,
            { } ci => ci.ComputerName,
            _ => "Remote",
        };
        if (winPsStarting) winPs = r;
        pushed = r;
        r.StateChanged += OnRemoteStateChanged;
        try
        {
            r.Debugger.DebuggerStop += OnDebuggerStop;
            r.Debugger.BreakpointUpdated += OnBreakpointUpdated;
            r.Debugger.SetDebugMode(DebugModes.LocalScript | DebugModes.RemoteScript);
        }
        catch { }
        fe.RunspaceChanged(RemoteName);
    }

    public void PopRunspace()
    {
        var r = pushed;
        if (r == null) return;
        if (r == winPs && !disposed && r.RunspaceStateInfo.State == RunspaceState.Opened)
        {
            fe.Write("Diese Registerkarte läuft mit Windows PowerShell 5.1 – sie lässt sich nicht verlassen. Für PowerShell 7 eine neue Registerkarte öffnen (Strg+T).\n", ConsoleColor.Yellow);
            return;
        }
        if (r == winPs) winPs = null;
        pushed = null;
        RemoteName = null;
        r.StateChanged -= OnRemoteStateChanged;
        try
        {
            r.Debugger.DebuggerStop -= OnDebuggerStop;
            r.Debugger.BreakpointUpdated -= OnBreakpointUpdated;
        }
        catch { }
        bool close = false;
        try { close = r.GetType().GetProperty("ShouldCloseOnPop", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(r) is true; }
        catch { }
        fe.RunspaceChanged(null);
        // Aufräumen erst, wenn der laufende Befehl (z. B. Exit-PSSession) fertig ist
        work.Add(() =>
        {
            if (close) try { r.Dispose(); } catch { }
            if (state == EngineState.Idle) { UpdatePrompt(); SetState(EngineState.Idle); }
        });
    }

    void OnRemoteStateChanged(object? sender, RunspaceStateEventArgs e)
    {
        if (e.RunspaceStateInfo.State is RunspaceState.Broken or RunspaceState.Closed && sender == pushed)
        {
            if (sender == winPs)
                fe.Write($"Windows PowerShell 5.1 wurde beendet{(e.RunspaceStateInfo.Reason is { } y ? ": " + y.Message : ".")} Diese Registerkarte läuft jetzt mit PowerShell 7 – neu starten: Debuggen → PowerShell-Prozess neu starten.\n", ConsoleColor.Yellow);
            else
                fe.Write($"Die Remotesitzung mit {RemoteName} wurde beendet{(e.RunspaceStateInfo.Reason is { } x ? ": " + x.Message : ".")}\n", ConsoleColor.Yellow);
            PopRunspace();
        }
    }

    /// <summary>psedit in einer Remotesitzung: Dateien auf dem Remote-Rechner auflösen, lesen und im Editor öffnen.</summary>
    bool TryRemotePsedit(string script, Runspace remote, bool local)
    {
        var ast = Parser.ParseInput(script, out _, out var errs);
        if (errs.Length > 0 || ast.EndBlock == null || ast.EndBlock.Statements.Count != 1) return false;
        if (ast.EndBlock.Statements[0] is not PipelineAst { PipelineElements.Count: 1 } p || p.PipelineElements[0] is not CommandAst c) return false;
        var name = c.GetCommandName();
        if (!string.Equals(name, "psedit", StringComparison.OrdinalIgnoreCase) && !string.Equals(name, "ise", StringComparison.OrdinalIgnoreCase)) return false;
        var args = c.CommandElements.Skip(1).Where(a => a is not CommandParameterAst).ToList();
        if (args.Count == 0) { fe.Write("psedit: Bitte einen Dateinamen angeben.\n", ConsoleColor.Red); return true; }
        var argText = string.Join(", ", args.Select(a => a.Extent.Text));
        using var ps = PowerShell.Create();
        ps.Runspace = remote;
        current = ps;
        try
        {
            if (local)
            {   // Windows PowerShell 5.1 läuft auf demselben Rechner: Pfade dort auflösen, Dateien normal öffnen
                ps.AddScript("Resolve-Path -Path " + argText + " | Where-Object { Test-Path -LiteralPath $_.ProviderPath -PathType Leaf } | ForEach-Object ProviderPath");
                var paths = ps.Invoke().Select(o => o.ToString()).ToArray();
                foreach (var e in ps.Streams.Error) fe.Write(e + "\n", ConsoleColor.Red);
                if (paths.Length > 0)
                {
                    using var l = NewLocal();
                    l.AddScript("param($p) $psISE.OpenFiles([string[]]$p)").AddArgument(paths);
                    l.Invoke();
                }
                return true;
            }
            ps.AddScript("Resolve-Path -Path " + argText + " | ForEach-Object { $_.ProviderPath; [Convert]::ToBase64String([IO.File]::ReadAllBytes($_.ProviderPath)) }");
            var r = ps.Invoke();
            foreach (var e in ps.Streams.Error) fe.Write(e + "\n", ConsoleColor.Red);
            for (int i = 0; i + 1 < r.Count; i += 2)
                fe.OpenRemoteFile(RemoteName ?? "Remote", r[i].ToString(), Convert.FromBase64String(r[i + 1].ToString()));
        }
        catch (Exception ex) when (IsStopped(ex)) { }
        catch (Exception ex) { fe.Write("psedit: " + ex.Message + "\n", ConsoleColor.Red); }
        finally { current = null; }
        return true;
    }

    /// <summary>Remote-Datei speichern (im Hintergrund, Ergebnis = Fehlertext oder null).</summary>
    public void SaveRemoteFile(string path, byte[] data, Action<string?> done)
    {
        work.Add(() =>
        {
            gate.Wait();
            try
            {
                var remote = pushed;
                if (remote == null) { done("Die Remotesitzung ist beendet – die Datei kann nicht mehr gespeichert werden."); return; }
                using var ps = PowerShell.Create();
                ps.Runspace = remote;
                ps.AddScript("param($p, $b) [IO.File]::WriteAllBytes($p, [Convert]::FromBase64String($b))").AddArgument(path).AddArgument(Convert.ToBase64String(data));
                ps.Invoke();
                done(ps.HadErrors ? string.Join("\n", ps.Streams.Error) : null);
            }
            catch (Exception ex) { done(ex.Message); }
            finally { gate.Release(); }
        });
    }

    // =====================================================================  Debugger

    public bool IsDebugging => debugWait != null;

    /// <summary>Debugger-Befehl (c, s, v, o, q, k …) – nur wenn angehalten.</summary>
    public void DebugCommand(string cmd) => debugWait?.Add(new DebugItem(cmd, null));

    /// <summary>Ausdruck im angehaltenen Debugger auswerten (Variablen-Tooltip). Antwort null, wenn nicht angehalten.</summary>
    public void DebugEvaluate(string expression, Action<string?> reply)
    {
        if (debugWait is { } q) q.Add(new DebugItem(expression, reply));
        else reply(null);
    }

    void OnDebuggerStop(object? sender, DebuggerStopEventArgs e)
    {
        var debugger = sender as Debugger ?? rs.Debugger;
        var ii = e.InvocationInfo;
        var q = new BlockingCollection<DebugItem>();
        var outer = debugWait;
        debugWait = q;
        var before = state;
        SetState(EngineState.Debugging);
        foreach (var bp in e.Breakpoints)
            fe.Write(bp switch
            {
                LineBreakpoint lb => $"Haltepunkt erreicht: Zeile {lb.Line} in {Path.GetFileName(lb.Script)}\n",
                CommandBreakpoint cb => $"Haltepunkt bei Befehl „{cb.Command}“\n",
                VariableBreakpoint vb => $"Haltepunkt bei Variable ${vb.Variable} ({vb.AccessMode})\n",
                _ => bp + "\n"
            }, ConsoleColor.Yellow);
        if (ii != null)
        {
            var line = ii.ScriptLineNumber;
            fe.Write($"Bei {(string.IsNullOrEmpty(ii.ScriptName) ? "<Befehl>" : Path.GetFileName(ii.ScriptName))}:{line}  {ii.Line?.Trim()}\n", ConsoleColor.Yellow);
            byte[]? content = null;
            if (pushed != null && pushed != winPs && debugger == pushed.Debugger && !string.IsNullOrEmpty(ii.ScriptName))
                content = Evaluate(debugger, $"[Convert]::ToBase64String([IO.File]::ReadAllBytes({Quote(ii.ScriptName)}))") is { Length: > 0 } b64
                    ? TryBase64(b64) : null;
            fe.DebugStopped(ii.ScriptName, line, content);
        }
        try
        {
            while (true)
            {
                var item = q.Take();
                if (item.Reply != null) { item.Reply(Evaluate(debugger, item.Command)); continue; }
                var cmd = item.Command.Trim();
                var ra = cmd.ToLowerInvariant() switch
                {
                    "c" or "continue" => DebuggerResumeAction.Continue,
                    "s" or "stepinto" => DebuggerResumeAction.StepInto,
                    "v" or "stepover" => DebuggerResumeAction.StepOver,
                    "o" or "stepout" => DebuggerResumeAction.StepOut,
                    "q" or "quit" => DebuggerResumeAction.Stop,
                    _ => (DebuggerResumeAction?)null
                };
                if (ra != null) { e.ResumeAction = ra.Value; break; }
                if (cmd.Length == 0) continue;
                fe.Write("[DBG]: " + Prompt + cmd + "\n");
                var raw = cmd is "k" or "l" or "h" or "?" || cmd.StartsWith("l ");
                var pc = new PSCommand();
                pc.AddScript(cmd);
                if (!raw)
                {
                    pc.Commands[0].MergeMyResults(PipelineResultTypes.Error, PipelineResultTypes.Output);
                    pc.AddCommand("Out-String").AddParameter("Stream").AddParameter("Width", Math.Max(40, fe.ConsoleColumns));
                }
                var output = new PSDataCollection<PSObject>();
                try
                {
                    var res = debugger.ProcessCommand(pc, output);
                    foreach (var o in output) fe.Write(o + "\n");
                    if (res?.ResumeAction is { } r2) { e.ResumeAction = r2; break; }
                }
                catch (Exception ex) { fe.Write(ex.Message + "\n", ConsoleColor.Red); }
            }
        }
        finally
        {
            debugWait = outer;
            fe.DebugResumed();
            SetState(before == EngineState.Debugging ? EngineState.Busy : before);
        }
    }

    static byte[]? TryBase64(string s) { try { return Convert.FromBase64String(s); } catch { return null; } }

    /// <summary>Ausdruck im Kontext des angehaltenen Debuggers auswerten (ohne Echo).</summary>
    static string? Evaluate(Debugger debugger, string expression)
    {
        try
        {
            var pc = new PSCommand();
            pc.AddScript(expression);
            pc.AddCommand("Out-String").AddParameter("Width", 160);
            var output = new PSDataCollection<PSObject>();
            debugger.ProcessCommand(pc, output);
            var s = string.Concat(output.Select(o => o?.ToString())).Trim('\r', '\n');
            return s;
        }
        catch { return null; }
    }

    void OnBreakpointUpdated(object? sender, BreakpointUpdatedEventArgs e)
    {
        if (syncingBreakpoints) return;
        if (e.Breakpoint is LineBreakpoint lb && !string.IsNullOrEmpty(lb.Script))
            fe.BreakpointUpdated(lb.Script, lb.Line, lb.Enabled, e.UpdateType == BreakpointUpdateType.Removed);
    }

    /// <summary>Zeilen-Haltepunkte einer lokalen Skriptdatei neu setzen (vor dem Ausführen und beim Umschalten).</summary>
    public void SetLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines)
    {
        if (rs == null) return;
        syncingBreakpoints = true;
        try
        {
            foreach (var bp in rs.Debugger.GetBreakpoints().OfType<LineBreakpoint>()
                         .Where(b => string.Equals(b.Script, path, StringComparison.OrdinalIgnoreCase)).ToList())
                rs.Debugger.RemoveBreakpoint(bp);
            foreach (var (l, en) in lines.DistinctBy(x => x.Line))
            {
                var bp = rs.Debugger.SetLineBreakpoint(path, l, 0, null);
                if (!en) rs.Debugger.DisableBreakpoint(bp);
            }
        }
        finally { syncingBreakpoints = false; }
    }

    /// <summary>Haltepunkte einer Datei auf dem Remote-Rechner setzen (wenn die Sitzung frei ist).</summary>
    public void SetRemoteLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines)
    {
        var list = lines.DistinctBy(x => x.Line).ToList();
        work.Add(() =>
        {
            gate.Wait();
            syncingBreakpoints = true;
            try
            {
                if (pushed is not { } remote) return;
                using var ps = PowerShell.Create();
                ps.Runspace = remote;
                ps.AddScript("""
                    param($p, $l, $e)
                    Get-PSBreakpoint -Script $p -ErrorAction Ignore | Remove-PSBreakpoint
                    for ($i = 0; $i -lt $l.Count; $i++) { $b = Set-PSBreakpoint -Script $p -Line $l[$i]; if (-not $e[$i]) { $b | Disable-PSBreakpoint } }
                    """).AddArgument(path).AddArgument(list.Select(x => x.Line).ToArray()).AddArgument(list.Select(x => x.Enabled).ToArray());
                ps.Invoke();
            }
            catch { }
            finally { syncingBreakpoints = false; gate.Release(); }
        });
    }

    // =====================================================================  IntelliSense / Abfragen

    /// <summary>IntelliSense – nur wenn gerade nichts läuft (in einer Remotesitzung vom Remote-Rechner).</summary>
    public CommandCompletion? Complete(string input, int caret)
    {
        if (state != EngineState.Idle || nestedWait != null) return null;
        CommandCompletion? Core()
        {
            if (!gate.Wait(0)) { Diagnostic?.Invoke("Vervollständigung übersprungen: Runspace belegt"); return null; }
            try
            {
                using var ps = PowerShell.Create();
                ps.Runspace = CurrentRunspace;
                return CommandCompletion.CompleteInput(input, caret, null, ps);
            }
            catch (Exception ex) { LastCompletionError = ex.Message; Diagnostic?.Invoke("Vervollständigung fehlgeschlagen: " + ex); return null; }
            finally { gate.Release(); }
        }
        if (IsEngineThread) return Core();
        // auf dem Engine-Thread ausführen (der Runspace gehört diesem Thread) und kurz warten
        CommandCompletion? result = null;
        using var done = new ManualResetEventSlim();
        try { work.Add(() => { try { result = Core(); } finally { try { done.Set(); } catch (ObjectDisposedException) { } } }); }
        catch (InvalidOperationException) { return null; }
        if (done.Wait(60000)) return result;
        Diagnostic?.Invoke("Vervollständigung: Zeitüberschreitung (60 s)");
        return null;
    }

    /// <summary>Diagnosemeldungen (landen in %APPDATA%\ISE7\ise7.log).</summary>
    public event Action<string>? Diagnostic;

    public string? LastCompletionError { get; private set; }

    /// <summary>Kurzes internes Skript (z. B. Befehlsliste), Ergebnis per Rückruf auf dem Engine-Thread. local = immer lokal statt Remote.</summary>
    public void Query(string script, Action<IList<PSObject>> callback, bool local = false, params object[] args)
    {
        work.Add(() =>
        {
            gate.Wait();
            try
            {
                using var ps = PowerShell.Create();
                ps.Runspace = local ? rs : CurrentRunspace;
                ps.AddScript(script);
                foreach (var a in args) ps.AddArgument(a);
                IList<PSObject> r;
                try { r = ps.Invoke(); } catch { r = Array.Empty<PSObject>(); }
                callback(r);
            }
            finally { gate.Release(); }
        });
    }

    public void Dispose()
    {
        disposed = true;
        work.CompleteAdding();
        Stop();
        try { pushed?.Dispose(); } catch { }
        try { rs?.Dispose(); } catch { }
    }
}

static class ObjectExtensions
{
    public static T Also<T>(this T o, Action<T> a) { a(o); return o; }
}
