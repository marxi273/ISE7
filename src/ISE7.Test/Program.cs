// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Management.Automation;
using Ise7.Core;

if (args.Length >= 2 && args[0] == "--engine") return EngineServer.Run(args[1], m => Console.Error.WriteLine("  [kind] " + m));

if (args.Length >= 1 && args[0] == "--idle")
{   // Zielprozess für den WinPS-Test (Enter-PSHostProcess): PowerShell laden und warten
    using var irs = System.Management.Automation.Runspaces.RunspaceFactory.CreateRunspace(); irs.Open();
    Console.WriteLine("IDLE bereit"); Thread.Sleep(120000); return 0;
}
if (args.Length >= 1 && args[0] == "--winps") return WinPsTest.Run();
if (args.Length >= 1 && args[0] == "--reason") { foreach (var f in args.Skip(1)) Console.WriteLine(Path.GetFileName(f) + ": " + (ReasonTest.WindowsPowerShellReason(File.ReadAllText(f)) ?? "-")); return 0; }

var fe = new TestFe();
var root = new FakeRoot();
var broker = new ObjectBroker(root);
var en = new EngineProxy(fe, broker, Environment.ProcessPath!, Array.Empty<string>(), false, "x.ps1", File.ReadAllText("/tmp/cmdmeta.ps1"), IntPtr.Zero, true);
fe.Engine = en;
var ready = new ManualResetEventSlim();
en.Ready += () => ready.Set();
en.Diagnostic += m => Console.WriteLine("  [diag] " + m);
en.Exited += m => Console.WriteLine("  [EXITED] " + m);
en.Start();
if (!ready.Wait(60000)) { Console.WriteLine("TIMEOUT start"); return 1; }
Thread.Sleep(300);
void Run(string s) { fe.Idle.Reset(); en.Execute(s, s); fe.Idle.Wait(60000); Thread.Sleep(250); }
Console.WriteLine("UI-PID " + Environment.ProcessId + " Engine-PID " + en.ProcessId);
Run("'PID im Prozess: ' + $PID; Get-Date -Year 2000 -Month 1 -Day 1 -Format yyyy");
Run("Write-Warning 'warn'; Write-Error 'err'; Write-Host 'gruen' -ForegroundColor Green; 1..3 | % { Write-Progress -Activity A -PercentComplete ($_*30) }");
var cc = en.Complete("get-mod", 7); Console.WriteLine("COMPLETE: " + (cc == null ? "null " + en.LastCompletionError : string.Join(",", cc.CompletionMatches.Take(3).Select(m => m.CompletionText))));
Run("$psISE.CurrentPowerShellTab.DisplayName; $psISE.CurrentPowerShellTab.DisplayName = 'Neu'; $psISE.CurrentPowerShellTab.DisplayName");
Run("foreach ($f in $psISE.CurrentPowerShellTab.Files) { 'Datei: ' + $f.DisplayName }; $psISE.CurrentPowerShellTab.Files.Count");
Run("$psISE.CurrentPowerShellTab.Files.Add('/tmp/bp.ps1').FullPath; $psISE.CurrentFile.Editor.Text = 'neuer Text'; $psISE.CurrentFile.Editor.Text");
Run("$m = $psISE.CurrentPowerShellTab.AddOnsMenu.Submenus.Add('Test', { 'aus dem Menue: ' + $PID }, $null); $m.DisplayName");
fe.Idle.Reset(); en.ExecuteScriptBlock(root.CurrentPowerShellTab.AddOnsMenu.Submenus.Items[0].Action!); fe.Idle.Wait(10000); Thread.Sleep(300);
Run("$psISE.Options.TokenColors['Command']; $psISE.Options.TokenColors['Command'] = 'Red'; $psISE.Options.TokenColors['Command']");
Run("Get-Process -Id $PID | Out-GridView -PassThru | % Id");
Run("Show-Command Get-ChildItem -PassThru");
Run("psedit /tmp/bp.ps1");
fe.Answers.Enqueue("antwort");
Run("$x = Read-Host 'Frage'; 'gelesen ' + $x");
Run("$host.UI.PromptForChoice('t','m',[System.Management.Automation.Host.ChoiceDescription[]]@('&Ja','&Nein'),1)");
File.WriteAllText("/tmp/bp.ps1", "$a = 1\n$a += 1\n'z3 ' + $a\n");
en.SetLineBreakpoints("/tmp/bp.ps1", new[] { (2, true) });
fe.DebugScript.Enqueue("$a"); fe.DebugScript.Enqueue("c");
Run(". /tmp/bp.ps1");
var tq = new ManualResetEventSlim(); en.Query("Get-Command Get-ChildItem | % Name; [pscustomobject]@{A=1;B=@(1,2)}", r => { Console.WriteLine("QUERY: " + string.Join(" | ", r.Select(o => o.ToString()))); tq.Set(); }); tq.Wait(20000);
Console.WriteLine("Farbe: " + en.GetStreamColor("WarningForegroundColor", ConsoleColor.Yellow));
fe.Idle.Reset(); en.Execute("Start-Sleep 100", "Start-Sleep 100"); Thread.Sleep(1500); Console.WriteLine("State: " + en.State); en.Kill(); Thread.Sleep(3000);
Console.WriteLine("ENDE");
return 0;

class TestFe : IFrontend
{
    public IEngine? Engine;
    public ManualResetEventSlim Idle = new();
    public Queue<string> Answers = new(), DebugScript = new();
    public void Write(string text, ConsoleColor? fg = null, ConsoleColor? bg = null) => Console.Write(fg == null ? text : $"<{fg}>{text}</>");
    public void ClearOutput() => Console.WriteLine("<<CLEAR>>");
    public void StateChanged(EngineState s, string prompt) { Console.WriteLine($"  [state {s}]"); if (s == EngineState.Idle) Idle.Set(); }
    public void InputRequested(string prompt, bool secure) => ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(50); Engine!.Submit(Answers.Dequeue()); });
    public PSCredential? PromptCredential(string c, string m, string? u, string? t) => null;
    public int PromptChoice(string c, string m, IReadOnlyList<(string Label, string Help)> ch, int d) => d;
    public void Progress(long id, ProgressRecord r) => Console.WriteLine($"  [progress {r.PercentComplete}]");
    public void BreakpointUpdated(string s, int l, bool en, bool rem) => Console.WriteLine($"  [bp {Path.GetFileName(s)}:{l} en={en} removed={rem}]");
    public void RunspaceChanged(string? n) => Console.WriteLine($"  [runspace {n ?? "lokal"}]");
    public void OpenRemoteFile(string n, string p, byte[] c) => Console.WriteLine($"  [remote file {n} {p} {c.Length} bytes]");
    public void ExitRequested(int c) => Console.WriteLine($"  [exit {c}]");
    public void DebugStopped(string? p, int line, byte[]? content)
    {
        Console.WriteLine($"  [debug stop {Path.GetFileName(p)}:{line}]");
        ThreadPool.QueueUserWorkItem(_ => { while (DebugScript.Count > 0 && Engine!.IsDebugging) { Thread.Sleep(100); Engine.DebugCommand(DebugScript.Dequeue()); if (DebugScript.Count == 0 || "cvsoq".Contains(DebugScript.Peek()[0]) && false) { } } });
    }
    public void DebugResumed() => Console.WriteLine("  [debug resumed]");
    public void SetTitle(string t) { }
    public int ConsoleColumns => 100;
}

public class FakeRoot
{
    public FakeTab CurrentPowerShellTab { get; } = new();
    public FakeFile? CurrentFile => CurrentPowerShellTab.Files.Items.LastOrDefault();
    public FakeOptions Options { get; } = new();
    public int[]? ShowGridView(string[] headers, object?[] rows, string title, string mode, bool wait)
    {
        Console.WriteLine($"  [GRID '{title}' mode={mode} headers={string.Join("|", headers)} rows={rows.Length} erste={string.Join(";", ((object[])rows[0]!).Select(x => x?.ToString()))}]");
        return mode == "None" ? null : new[] { 0 };
    }
    public string? ShowCommand(object?[] meta, double w, double h, bool nc, bool pt) { Console.WriteLine($"  [SHOWCMD sets={meta.Length} erster={((PSObject)meta[0]!).Properties["Set"].Value}]"); return "Get-ChildItem -Path x"; }
    public void OpenFiles(string[] p) => Console.WriteLine("  [OPEN " + string.Join(",", p) + "]");
}
public class FakeTab { public string DisplayName { get; set; } = "PowerShell 1"; public FakeFiles Files { get; } = new(); public FakeMenu AddOnsMenu { get; } = new(); }
public class FakeFiles : System.Collections.IEnumerable
{
    public List<FakeFile> Items = new() { new FakeFile { DisplayName = "Unbenannt1.ps1" } };
    public int Count => Items.Count;
    public FakeFile Add(string path) { var f = new FakeFile { DisplayName = Path.GetFileName(path), FullPath = path }; Items.Add(f); return f; }
    public System.Collections.IEnumerator GetEnumerator() => Items.GetEnumerator();
}
public class FakeFile { public string DisplayName { get; set; } = ""; public string FullPath { get; set; } = ""; public FakeEditor Editor { get; } = new(); }
public class FakeEditor { public string Text { get; set; } = ""; }
public class FakeMenu { public FakeSubmenus Submenus { get; } = new(); }
public class FakeSubmenus : System.Collections.IEnumerable
{
    public List<FakeItem> Items = new();
    public FakeItem Add(string name, ScriptBlock action, object? shortcut) { var i = new FakeItem { DisplayName = name, Action = action }; Items.Add(i); return i; }
    public System.Collections.IEnumerator GetEnumerator() => Items.GetEnumerator();
}
public class FakeItem { public string DisplayName { get; set; } = ""; public ScriptBlock? Action { get; set; } }
public class FakeOptions { public FakeColors TokenColors { get; } = new(); }
public class FakeColors { readonly Dictionary<PSTokenType, string> d = new() { [PSTokenType.Command] = "#0000FF" }; public string this[PSTokenType t] { get => d.TryGetValue(t, out var v) ? v : "#000000"; set => d[t] = value; } }

static class WinPsTest
{
    public static int Run()
    {
        var idle = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--idle") { RedirectStandardOutput = true })!;
        idle.StandardOutput.ReadLine();
        Environment.SetEnvironmentVariable("ISE7_WINPS_TEST_CMD", $"Enter-PSHostProcess -Id {idle.Id}");
        var fe = new TestFe();
        var en = new EngineProxy(fe, new ObjectBroker(new FakeRoot()), Environment.ProcessPath!, Array.Empty<string>(), true, "x.ps1", "", IntPtr.Zero, false) { WindowsPowerShell = true };
        fe.Engine = en;
        var ready = new ManualResetEventSlim();
        en.Ready += () => ready.Set();
        en.Diagnostic += m => Console.WriteLine("  [diag] " + m);
        en.Start();
        if (!ready.Wait(60000)) { Console.WriteLine("TIMEOUT start"); return 1; }
        Thread.Sleep(300);
        void Run(string s) { fe.Idle.Reset(); en.Execute(s, s); fe.Idle.Wait(60000); Thread.Sleep(300); }
        Console.WriteLine($"IsRemote={en.IsRemote} IsWinPs={en.IsWinPs} RemoteName={en.RemoteName} Prompt='{en.Prompt}' Idle-PID={idle.Id}");
        Run("'PID drin: ' + $PID; $PROFILE.CurrentUserAllHosts; (Get-Location).Path");
        File.WriteAllText("/tmp/wp.ps1", "$a = 1\n$a += 1\n'z3 ' + $a + ' root=' + $PSScriptRoot + ' pid=' + $PID\n");
        en.SetRemoteLineBreakpoints("/tmp/wp.ps1", new[] { (2, true) });
        Thread.Sleep(500);
        fe.DebugScript.Enqueue("$a"); fe.DebugScript.Enqueue("c");
        Run(". '/tmp/wp.ps1'");
        Run("psedit /tmp/wp.ps1");
        fe.Answers.Enqueue("antwort51");
        Run("$x = Read-Host 'Frage'; 'gelesen ' + $x");
        Run("Exit-PSSession");
        Console.WriteLine($"nach Exit-PSSession: IsWinPs={en.IsWinPs}");
        Run("exit");
        Console.WriteLine($"nach exit: IsWinPs={en.IsWinPs}");
        var cc = en.Complete("Get-Chi", 7); Console.WriteLine("COMPLETE: " + (cc == null ? "null " + en.LastCompletionError : string.Join(",", cc.CompletionMatches.Take(3).Select(m => m.CompletionText))));
        idle.Kill(); Thread.Sleep(3000);
        Console.WriteLine($"nach Kill des Zielprozesses: IsWinPs={en.IsWinPs} RemoteName={en.RemoteName ?? "-"}");
        Run("'wieder lokal: ' + $PID");
        en.Dispose();
        Console.WriteLine("ENDE");
        return 0;
    }
}

static class ReasonTest
{
    public static string? WindowsPowerShellReason(string text)
    {
        System.Management.Automation.Language.ScriptBlockAst ast;
        try { ast = System.Management.Automation.Language.Parser.ParseInput(text, out _, out _); }
        catch { return null; }
        if (ast.ScriptRequirements?.RequiredPSEditions?.Any(e => string.Equals(e, "Desktop", StringComparison.OrdinalIgnoreCase)) == true)
            return "#Requires -PSEdition Desktop";
        var webLogin = ast.Find(a => a is System.Management.Automation.Language.CommandAst c
            && string.Equals(c.GetCommandName(), "Connect-PnPOnline", StringComparison.OrdinalIgnoreCase)
            && c.CommandElements.OfType<System.Management.Automation.Language.CommandParameterAst>().Any(p => string.Equals(p.ParameterName, "UseWebLogin", StringComparison.OrdinalIgnoreCase)), true);
        if (webLogin != null) return "Connect-PnPOnline -UseWebLogin gibt es nur in PnP.PowerShell 1.x unter Windows PowerShell 5.1";
        return null;
    }
}
