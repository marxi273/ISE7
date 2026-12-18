// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Collections;
using System.Collections.Concurrent;
using System.Dynamic;
using System.IO.Pipes;
using System.Management.Automation;
using System.Text;
using System.Text.Json.Nodes;

namespace Ise7.Core;

/// <summary>
/// Der PowerShell-Prozess einer Registerkarte („ISE7.exe --engine &lt;pipe&gt;“): eine Engine, die über den Kanal
/// mit der Oberfläche spricht. $psISE ist hier ein Stellvertreter, der jeden Zugriff an die Oberfläche weiterreicht.
/// </summary>
public static class EngineServer
{
    /// <summary>Bezugsfenster für Windows-Anmeldedialoge (wird an die Oberfläche gemeldet).</summary>
    public static IntPtr LoginParent;

    public static int Run(string pipeName, Action<string>? log = null)
    {
        log ??= _ => { };
        log("Hintergrundprozess: verbinde mit " + pipeName);
        // Asynchron öffnen: bei synchronen Handles serialisiert Windows Lesen und Schreiben – das Senden würde hängen,
        // solange der Lesethread auf Nachrichten wartet.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { pipe.Connect(30000); }
        catch (Exception ex) { log("Hintergrundprozess: Verbindung fehlgeschlagen: " + ex.Message); return 2; }
        log("Hintergrundprozess: verbunden");
        var ch = new Channel(pipe);
        var fe = new RemoteFrontend(ch);
        var engine = new Engine(fe) { StartupScript = IseFunctions.Script };
        fe.Engine = engine;
        IseProxy.BeforeRequest = fe.Flush;
        var sbs = new ConcurrentDictionary<int, ScriptBlock>();
        int sbNext = 0;
        Func<object, JsonNode?> complex = o => o switch
        {
            IseProxy p => new JsonObject { ["$h"] = p.Handle },
            ScriptBlock sb => Reg(sb),
            _ => null
        };
        JsonNode Reg(ScriptBlock sb)
        {
            var id = Interlocked.Increment(ref sbNext);
            sbs[id] = sb;
            return new JsonObject { ["$sb"] = id, ["text"] = sb.ToString() };
        }
        var root = new IseProxy(ch, 0, "ISEObjectModel", complex);
        engine.Variables["psISE"] = root;
        engine.Variables[IseFunctions.CmdMetaVariable] = "";
        engine.Ready += () => { log("Hintergrundprozess: PowerShell bereit"); ch.Send("ready"); };
        engine.Diagnostic += m => { log("Hintergrundprozess: " + m); };
        var exit = new ManualResetEventSlim();
        ch.Closed += () => { log("Hintergrundprozess: Verbindung getrennt"); exit.Set(); };

        ch.OnEvent = (m, a) =>
        {
            switch (m)
            {
                case "init":
                    engine.LoadProfiles = Wire.Bool(a[0]);
                    engine.ProfileName = Wire.Str(a[1]) ?? engine.ProfileName;
                    fe.Columns = Wire.Int(a[2], 120);
                    engine.Variables[IseFunctions.CmdMetaVariable] = Wire.Str(a[3]) ?? "";
                    engine.PreloadIdentity = Wire.Bool(a[4]);
                    engine.WindowsPowerShell = a.Count > 5 && Wire.Bool(a[5]);
                    log("Hintergrundprozess: Start der PowerShell (Profile " + (engine.LoadProfiles ? "an" : "aus") + ")");
                    engine.Start();
                    break;
                case "exec": fe.Columns = Wire.Int(a[2], fe.Columns); engine.Execute(Wire.Str(a[0])!, Wire.Str(a[1])); break;
                case "submit": fe.Columns = Wire.Int(a[1], fe.Columns); engine.Submit(Wire.Str(a[0])!); break;
                case "runsb": if (sbs.TryGetValue(Wire.Int(a[0]), out var sb)) engine.ExecuteScriptBlock(sb); break;
                case "stop": engine.Stop(); break;
                case "dbg": engine.DebugCommand(Wire.Str(a[0])!); break;
                case "cols": fe.Columns = Wire.Int(a[0], fe.Columns); break;
                case "bp": engine.SetLineBreakpoints(Wire.Str(a[0])!, Lines(a[1])); break;
                case "rbp": engine.SetRemoteLineBreakpoints(Wire.Str(a[0])!, Lines(a[1])); break;
                case "setcolor": engine.SetStreamColor(Wire.Str(a[0])!, Enum.Parse<ConsoleColor>(Wire.Str(a[1])!)); break;
                case "resetcolors": engine.ResetStreamColors(); break;
                case "dispose": exit.Set(); break;
            }
        };
        ch.OnRequest = (m, a) =>
        {
            switch (m)
            {
                case "complete":
                    var cc = engine.Complete(Wire.Str(a[0]) ?? "", Wire.Int(a[1]));
                    if (cc == null) return new JsonObject { ["err"] = engine.LastCompletionError };
                    var arr = new JsonArray();
                    foreach (var r in cc.CompletionMatches.Take(2000))
                        arr.Add(new JsonArray(Wire.S(r.CompletionText), Wire.S(r.ListItemText), Wire.S(r.ResultType.ToString()), Wire.S(r.ToolTip)));
                    return new JsonObject { ["i"] = cc.ReplacementIndex, ["l"] = cc.ReplacementLength, ["m"] = arr };
                case "query":
                    {
                        var tcs = new TaskCompletionSource<IList<PSObject>>();
                        var args = a[2] is JsonArray qa ? qa.Select(x => Wire.Decode(x)).ToArray() : Array.Empty<object?>();
                        engine.Query(Wire.Str(a[0])!, r => tcs.TrySetResult(r), Wire.Bool(a[1]), args!);
                        if (!tcs.Task.Wait(300000)) throw new TimeoutException("Abfrage dauert zu lange.");
                        return new JsonArray(tcs.Task.Result.Select(o => Wire.Encode(o)).ToArray());
                    }
                case "dbgeval":
                    {
                        var tcs = new TaskCompletionSource<string?>();
                        engine.DebugEvaluate(Wire.Str(a[0])!, v => tcs.TrySetResult(v));
                        return tcs.Task.Wait(15000) ? Wire.S(tcs.Task.Result) : null;
                    }
                case "saveremote":
                    {
                        var tcs = new TaskCompletionSource<string?>();
                        engine.SaveRemoteFile(Wire.Str(a[0])!, Convert.FromBase64String(Wire.Str(a[1])!), e => tcs.TrySetResult(e));
                        return tcs.Task.Wait(300000) ? Wire.S(tcs.Task.Result) : Wire.S("Zeitüberschreitung beim Speichern.");
                    }
                case "execwait":
                    return Wire.B(engine.ExecuteAndWait(Wire.Str(a[0])!, Wire.Str(a[1]), Wire.Int(a[2])));
                case "getcolor":
                    return Wire.S(engine.GetStreamColor(Wire.Str(a[0])!, Enum.Parse<ConsoleColor>(Wire.Str(a[1])!)).ToString());
                case "ping":
                    return Wire.S("pong");
            }
            throw new InvalidOperationException("Unbekannte Anfrage " + m);
        };
        ch.Start();
        ch.Send("hello", Wire.I(Environment.ProcessId), JsonValue.Create(LoginParent.ToInt64()));
        exit.Wait();
        try { engine.Stop(); } catch { }
        ch.Dispose();
        return 0;
    }

    static IEnumerable<(int, bool)> Lines(JsonNode? n) =>
        n is JsonArray a ? a.OfType<JsonArray>().Select(x => (Wire.Int(x[0]), Wire.Bool(x[1]))).ToList() : new List<(int, bool)>();
}

/// <summary>IFrontend im PowerShell-Prozess: alles geht als Nachricht an die Oberfläche. Ausgaben werden kurz gesammelt.</summary>
sealed class RemoteFrontend : IFrontend
{
    readonly Channel ch;
    readonly object wl = new();
    readonly List<(string Text, ConsoleColor? Fg, ConsoleColor? Bg)> buf = new();
    int bufLen;
    readonly Timer timer;
    public Engine? Engine;
    public volatile int Columns = 120;

    public RemoteFrontend(Channel ch)
    {
        this.ch = ch;
        timer = new Timer(_ => Flush(), null, 30, 30);
    }

    public void Flush()
    {
        JsonArray? arr = null;
        lock (wl)
        {
            if (buf.Count == 0) return;
            arr = new JsonArray(buf.Select(x => (JsonNode)new JsonArray(Wire.S(x.Text), x.Fg is { } f ? Wire.I((int)f) : null, x.Bg is { } b ? Wire.I((int)b) : null)).ToArray());
            buf.Clear(); bufLen = 0;
            ch.Send("w", arr);   // unter der Sperre senden → Reihenfolge bleibt erhalten
        }
    }

    void Ev(string m, params JsonNode?[] a) { Flush(); ch.Send(m, a); }

    public void Write(string text, ConsoleColor? fg = null, ConsoleColor? bg = null)
    {
        bool full;
        lock (wl)
        {
            if (buf.Count > 0 && buf[^1].Fg == fg && buf[^1].Bg == bg) buf[^1] = (buf[^1].Text + text, fg, bg);
            else buf.Add((text, fg, bg));
            bufLen += text.Length;
            full = bufLen > 64 * 1024;
        }
        if (full) Flush();
    }

    public void ClearOutput() { lock (wl) { buf.Clear(); bufLen = 0; } Ev("clear"); }
    public void StateChanged(EngineState state, string prompt) =>
        Ev("state", Wire.S(state.ToString()), Wire.S(prompt), Wire.B(Engine?.InNestedPrompt ?? false), Wire.B(Engine?.IsDebugging ?? false));
    public void InputRequested(string prompt, bool secure) => Ev("input", Wire.S(prompt), Wire.B(secure));

    public PSCredential? PromptCredential(string caption, string message, string? userName, string? targetName)
    {
        Flush();
        var r = ch.Request("cred", 0, Wire.S(caption), Wire.S(message), Wire.S(userName), Wire.S(targetName)) as JsonObject;
        if (r == null) return null;
        var ss = new System.Security.SecureString();
        foreach (var c in Wire.Str(r["p"]) ?? "") ss.AppendChar(c);
        ss.MakeReadOnly();
        return new PSCredential(Wire.Str(r["u"])!, ss);
    }

    public int PromptChoice(string caption, string message, IReadOnlyList<(string Label, string Help)> choices, int defaultChoice)
    {
        Flush();
        var arr = new JsonArray(choices.Select(c => (JsonNode)new JsonArray(Wire.S(c.Label), Wire.S(c.Help))).ToArray());
        var r = Wire.Int(ch.Request("choice", 0, Wire.S(caption), Wire.S(message), arr, Wire.I(defaultChoice)), -1);
        if (r < 0) throw new PipelineStoppedException();
        return r;
    }

    public void Progress(long sourceId, ProgressRecord r) =>
        Ev("progress", JsonValue.Create(sourceId), Wire.I(r.ActivityId), Wire.S(r.Activity), Wire.S(r.StatusDescription), Wire.I(r.PercentComplete), Wire.S(r.RecordType.ToString()), Wire.S(r.CurrentOperation));

    public void DebugStopped(string? scriptPath, int line, byte[]? remoteContent)
    {
        Flush();
        try { ch.Request("dbgstop", 60000, Wire.S(scriptPath), Wire.I(line), remoteContent == null ? null : Wire.S(Convert.ToBase64String(remoteContent))); }
        catch { }
    }

    public void DebugResumed() => Ev("dbgresume");
    public void SetTitle(string title) => Ev("title", Wire.S(title));
    public int ConsoleColumns => Columns;
    public void BreakpointUpdated(string script, int line, bool enabled, bool removed) => Ev("bp", Wire.S(script), Wire.I(line), Wire.B(enabled), Wire.B(removed));
    public void RunspaceChanged(string? remoteName) => Ev("rs", Wire.S(remoteName));
    public void OpenRemoteFile(string remoteName, string path, byte[] content) => Ev("rfile", Wire.S(remoteName), Wire.S(path), Wire.S(Convert.ToBase64String(content)));
    public void ExitRequested(int exitCode) => Ev("exit", Wire.I(exitCode));
}

/// <summary>$psISE im PowerShell-Prozess: jeder Eigenschafts-/Methodenzugriff wird in der Oberfläche ausgeführt.</summary>
public class IseProxy : DynamicObject
{
    readonly Channel ch;
    readonly Func<object, JsonNode?> complex;
    public int Handle { get; }
    public string TypeName { get; }
    string[]? members;

    internal IseProxy(Channel ch, int handle, string typeName, Func<object, JsonNode?> complex)
    { this.ch = ch; Handle = handle; TypeName = typeName; this.complex = complex; }

    /// <summary>Vor jedem Zugriff gesammelte Ausgaben senden (Reihenfolge in der Konsole).</summary>
    internal static Action? BeforeRequest;

    protected JsonNode? Req(string m, params JsonNode?[] a) { BeforeRequest?.Invoke(); return ReqCore(m, a); }
    JsonNode? ReqCore(string m, JsonNode?[] a) => ch.Request(m, 0, new[] { (JsonNode?)Wire.I(Handle) }.Concat(a).ToArray());

    protected object? Dec(JsonNode? n) => Wire.Decode(n, o => o["$h"] is { } h
        ? (Wire.Bool(o["e"]) ? new IseProxyCollection(ch, Wire.Int(h), Wire.Str(o["t"]) ?? "", complex) : new IseProxy(ch, Wire.Int(h), Wire.Str(o["t"]) ?? "", complex))
        : null);

    JsonNode? Enc(object? v) => Wire.Encode(v, complex);

    public override bool TryGetMember(GetMemberBinder binder, out object? result) { result = Dec(Req("psise.get", Wire.S(binder.Name))); return true; }
    public override bool TrySetMember(SetMemberBinder binder, object? value) { Req("psise.set", Wire.S(binder.Name), Enc(value)); return true; }
    public override bool TryInvokeMember(InvokeMemberBinder binder, object?[]? args, out object? result)
    {
        result = Dec(Req("psise.call", Wire.S(binder.Name), new JsonArray((args ?? Array.Empty<object?>()).Select(Enc).ToArray())));
        return true;
    }
    public override bool TryGetIndex(GetIndexBinder binder, object[] indexes, out object? result)
    { result = Dec(Req("psise.index", Enc(indexes.FirstOrDefault()))); return true; }
    public override bool TrySetIndex(SetIndexBinder binder, object[] indexes, object? value)
    { Req("psise.setindex", Enc(indexes.FirstOrDefault()), Enc(value)); return true; }
    public override IEnumerable<string> GetDynamicMemberNames()
    {
        if (members == null)
            try { members = (Dec(Req("psise.members")) as object[])?.Select(x => x?.ToString() ?? "").ToArray() ?? Array.Empty<string>(); }
            catch { members = Array.Empty<string>(); }
        return members;
    }
    public override string ToString() { try { return Wire.Str(Req("psise.str")) ?? TypeName; } catch { return TypeName; } }
}

/// <summary>Stellvertreter für Sammlungen ($psISE.PowerShellTabs, Files, Submenus …) – in PowerShell durchlaufbar.</summary>
public sealed class IseProxyCollection : IseProxy, IEnumerable
{
    internal IseProxyCollection(Channel ch, int handle, string typeName, Func<object, JsonNode?> complex) : base(ch, handle, typeName, complex) { }
    public IEnumerator GetEnumerator() => ((Dec(Req("psise.enum")) as object[]) ?? Array.Empty<object>()).GetEnumerator();
}
