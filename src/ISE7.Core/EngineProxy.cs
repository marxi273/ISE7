// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Management.Automation;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Ise7.Core;

/// <summary>
/// PowerShell-Sitzung in einem eigenen Prozess. Die Oberfläche spricht nur mit diesem Stellvertreter;
/// Ausgaben, Rückfragen und $psISE-Zugriffe kommen über den Kanal zurück.
/// </summary>
public sealed class EngineProxy : IEngine
{
    readonly IFrontend fe;
    readonly ObjectBroker broker;
    readonly string exe;
    readonly string[] exeArgs;
    readonly bool loadProfiles, preloadIdentity;
    readonly string cmdMetaScript;
    /// <summary>Fensterhandle der Oberfläche (Bezugsfenster für Windows-Anmeldedialoge); vor Start setzen.</summary>
    public IntPtr Owner { get; set; }
    readonly List<Action<Channel>> queued = new();
    Channel? ch;
    Process? proc;
    volatile bool disposing;
    int lastColumns;

    public EngineState State { get; private set; } = EngineState.Starting;
    public string Prompt { get; private set; } = "PS> ";
    public bool IsDebugging { get; private set; }
    public bool IsRemote => RemoteName != null;
    public string? RemoteName { get; private set; }
    public bool IsWinPs => RemoteName == Engine.WinPsName;
    /// <summary>Sitzung mit Windows PowerShell 5.1 starten (vor Start setzen).</summary>
    public bool WindowsPowerShell { get; set; }
    public bool InNestedPrompt { get; private set; }
    public string? LastCompletionError { get; private set; }
    public string ProfileName { get; }
    public int ProcessId => proc?.Id ?? 0;
    /// <summary>Unsichtbares Bezugsfenster des Prozesses für Windows-Anmeldedialoge.</summary>
    public IntPtr LoginParent { get; private set; }
    public event Action? Ready;
    public event Action<string>? Diagnostic;
    /// <summary>Der PowerShell-Prozess ist unerwartet beendet (Absturz, Prozess beendet).</summary>
    public event Action<string>? Exited;
    /// <summary>Der Prozess hat sich nicht verbunden → Oberfläche kann auf den Betrieb im eigenen Prozess ausweichen.</summary>
    public event Action<string>? StartFailed;

    /// <param name="exe">Programm für den PowerShell-Prozess; exeArgs davor (z. B. Pfad zur dll), dann „--engine pipe hwnd“.</param>
    public EngineProxy(IFrontend fe, ObjectBroker broker, string exe, string[] exeArgs, bool loadProfiles, string profileName, string cmdMetaScript, IntPtr owner, bool preloadIdentity)
    {
        this.fe = fe; this.broker = broker; this.exe = exe; this.exeArgs = exeArgs;
        this.loadProfiles = loadProfiles; ProfileName = profileName; this.cmdMetaScript = cmdMetaScript; Owner = owner; this.preloadIdentity = preloadIdentity;
    }

    public void Start()
    {
        var pipeName = "ise7-" + Guid.NewGuid().ToString("N");
        NamedPipeServerStream server;
        if (OperatingSystem.IsWindows())
        {   // nur der eigene Benutzer darf sich verbinden
            var sec = new PipeSecurity();
            sec.AddAccessRule(new PipeAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            server = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
        }
        else server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in exeArgs) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--engine");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add(Owner.ToInt64().ToString());
        proc = Process.Start(psi);
        Diagnostic?.Invoke($"PowerShell-Prozess gestartet: PID {proc?.Id}");

        var t = new Thread(() =>
        {
            try
            {
                using var cts = new CancellationTokenSource(20000);
                server.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                var info = "";
                try { info = proc == null ? " (Prozess nicht gestartet)" : proc.HasExited ? $" (Prozess beendet, Exitcode {proc.ExitCode})" : " (Prozess läuft, meldet sich aber nicht)"; } catch { }
                Diagnostic?.Invoke("PowerShell-Prozess hat sich nicht verbunden: " + ex.Message + info);
                disposing = true;
                try { proc?.Kill(true); } catch { }
                StartFailed?.Invoke(ex.Message + info);
                return;
            }
            Diagnostic?.Invoke("PowerShell-Prozess verbunden");
            var c = new Channel(server);
            c.OnEvent = OnEvent;
            c.OnRequest = OnRequest;
            c.Closed += () =>
            {
                State = EngineState.Starting;
                if (disposing) return;
                var code = "";
                try { if (proc != null && proc.WaitForExit(2000)) code = " (Exitcode " + proc.ExitCode + ")"; } catch { }
                Diagnostic?.Invoke("PowerShell-Prozess beendet" + code);
                Exited?.Invoke("beendet" + code);
            };
            c.Start();
            lastColumns = Math.Max(40, fe.ConsoleColumns);
            c.Send("init", Wire.B(loadProfiles), Wire.S(ProfileName), Wire.I(lastColumns), Wire.S(cmdMetaScript), Wire.B(preloadIdentity), Wire.B(WindowsPowerShell));
            lock (queued)
            {
                ch = c;
                foreach (var a in queued) a(c);
                queued.Clear();
            }
        }) { IsBackground = true, Name = "ISE7-Verbinden" };
        t.Start();
    }

    void Do(Action<Channel> a)
    {
        lock (queued)
        {
            if (ch != null) { a(ch); return; }
            queued.Add(a);
        }
    }

    int Cols()
    {
        var c = Math.Max(40, fe.ConsoleColumns);
        lastColumns = c;
        return c;
    }

    // ------------------------------------------------------------------ Oberfläche → PowerShell
    public void Execute(string script, string? echo) { var c = Cols(); Do(ch => ch.Send("exec", Wire.S(script), Wire.S(echo), Wire.I(c))); }

    public void ExecuteScriptBlock(ScriptBlock sb)
    {
        if (broker.ScriptBlockId(sb) is int id) Do(ch => ch.Send("runsb", Wire.I(id)));
        else Execute(sb.ToString(), null);
    }

    public bool ExecuteAndWait(string script, string? echo, int timeoutMs)
    {
        if (ch == null) return false;
        try { return Wire.Bool(ch.Request("execwait", timeoutMs <= 0 ? 0 : timeoutMs + 3000, Wire.S(script), Wire.S(echo), Wire.I(timeoutMs))); }
        catch (TimeoutException) { return false; }
    }

    public void Submit(string text) { var c = Cols(); Do(ch => ch.Send("submit", Wire.S(text), Wire.I(c))); }
    public void Stop() => ch?.Send("stop");
    public void DebugCommand(string cmd) => ch?.Send("dbg", Wire.S(cmd));

    public void DebugEvaluate(string expression, Action<string?> reply)
    {
        if (ch == null || !IsDebugging) { reply(null); return; }
        ch.RequestAsync("dbgeval", Wire.S(expression)).ContinueWith(t => reply(t.IsCompletedSuccessfully ? Wire.Str(t.Result) : null));
    }

    static JsonArray LinesJson(IEnumerable<(int Line, bool Enabled)> lines) =>
        new(lines.Select(l => (JsonNode)new JsonArray(Wire.I(l.Line), Wire.B(l.Enabled))).ToArray());

    public void SetLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines) { var j = LinesJson(lines); Do(ch => ch.Send("bp", Wire.S(path), j)); }
    public void SetRemoteLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines) { var j = LinesJson(lines); Do(ch => ch.Send("rbp", Wire.S(path), j)); }

    public void SaveRemoteFile(string path, byte[] data, Action<string?> done)
    {
        if (ch == null) { done("Der PowerShell-Prozess ist nicht verbunden."); return; }
        ch.RequestAsync("saveremote", Wire.S(path), Wire.S(Convert.ToBase64String(data)))
          .ContinueWith(t => done(t.IsCompletedSuccessfully ? Wire.Str(t.Result) : t.Exception?.InnerException?.Message));
    }

    public CommandCompletion? Complete(string input, int caret)
    {
        if (ch == null || State != EngineState.Idle || InNestedPrompt) return null;
        try
        {
            if (lastColumns != Math.Max(40, fe.ConsoleColumns)) ch.Send("cols", Wire.I(Cols()));
            var r = ch.Request("complete", 65000, Wire.S(input), Wire.I(caret)) as JsonObject;
            if (r == null || r["m"] is not JsonArray m) { LastCompletionError = r?["err"] is { } e ? Wire.Str(e) : null; return null; }
            var list = new Collection<CompletionResult>();
            foreach (var x in m.OfType<JsonArray>())
            {
                var text = Wire.Str(x[0]) ?? "";
                if (text.Length == 0) continue;
                var listText = Wire.Str(x[1]);
                var tip = Wire.Str(x[3]);
                Enum.TryParse<CompletionResultType>(Wire.Str(x[2]), out var type);
                list.Add(new CompletionResult(text, string.IsNullOrEmpty(listText) ? text : listText, type, string.IsNullOrEmpty(tip) ? text : tip));
            }
            return new CommandCompletion(list, -1, Wire.Int(r["i"]), Wire.Int(r["l"]));
        }
        catch (Exception ex) { LastCompletionError = ex.Message; Diagnostic?.Invoke("Vervollständigung: " + ex.Message); return null; }
    }

    public void Query(string script, Action<IList<PSObject>> callback, bool local = false, params object[] args)
    {
        var a = new JsonArray(args.Select(x => Wire.Encode(x)).ToArray());
        Do(ch => ch.RequestAsync("query", Wire.S(script), Wire.B(local), a).ContinueWith(t =>
        {
            IList<PSObject> r = Array.Empty<PSObject>();
            if (t.IsCompletedSuccessfully && t.Result is JsonArray arr)
                r = arr.Select(x => Wire.Decode(x) is { } v ? v as PSObject ?? new PSObject(v) : new PSObject()).ToList();
            try { callback(r); } catch { }
        }));
    }

    public ConsoleColor GetStreamColor(string name, ConsoleColor def)
    {
        try { return Enum.Parse<ConsoleColor>(Wire.Str(ch?.Request("getcolor", 3000, Wire.S(name), Wire.S(def.ToString()))) ?? def.ToString()); }
        catch { return def; }
    }
    public void SetStreamColor(string name, ConsoleColor c) => Do(ch => ch.Send("setcolor", Wire.S(name), Wire.S(c.ToString())));
    public void ResetStreamColors() => Do(ch => ch.Send("resetcolors"));

    /// <summary>Prozess hart beenden (hängender Befehl). Danach meldet sich Exited.</summary>
    public void Kill()
    {
        try { proc?.Kill(true); } catch { }
    }

    public void Dispose()
    {
        disposing = true;
        try { ch?.Send("dispose"); } catch { }
        var p = proc;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { if (p != null && !p.WaitForExit(3000)) p.Kill(true); } catch { }
            try { ch?.Dispose(); } catch { }
        });
    }

    // ------------------------------------------------------------------ PowerShell → Oberfläche
    void OnEvent(string m, JsonArray a)
    {
        switch (m)
        {
            case "w":
                foreach (var x in a[0] as JsonArray ?? new JsonArray())
                    if (x is JsonArray w)
                        fe.Write(Wire.Str(w[0]) ?? "", w[1] == null ? null : (ConsoleColor)Wire.Int(w[1]), w[2] == null ? null : (ConsoleColor)Wire.Int(w[2]));
                break;
            case "clear": fe.ClearOutput(); break;
            case "state":
                State = Enum.Parse<EngineState>(Wire.Str(a[0])!);
                Prompt = Wire.Str(a[1]) ?? "PS> ";
                InNestedPrompt = Wire.Bool(a[2]);
                IsDebugging = Wire.Bool(a[3]) || State == EngineState.Debugging;
                if (State == EngineState.Debugging && Prompt.StartsWith("[DBG]: ")) { }
                fe.StateChanged(State, Prompt);
                break;
            case "input": fe.InputRequested(Wire.Str(a[0]) ?? "", Wire.Bool(a[1])); break;
            case "progress":
                var rec = new ProgressRecord(Wire.Int(a[1]), string.IsNullOrEmpty(Wire.Str(a[2])) ? " " : Wire.Str(a[2])!, string.IsNullOrEmpty(Wire.Str(a[3])) ? " " : Wire.Str(a[3])!)
                {
                    PercentComplete = Math.Clamp(Wire.Int(a[4], -1), -1, 100),
                    RecordType = Enum.TryParse<ProgressRecordType>(Wire.Str(a[5]), out var rt) ? rt : ProgressRecordType.Processing,
                    CurrentOperation = Wire.Str(a[6]),
                };
                fe.Progress(Wire.Int(a[0]), rec);
                break;
            case "dbgresume": fe.DebugResumed(); break;
            case "title": fe.SetTitle(Wire.Str(a[0]) ?? "ISE7"); break;
            case "bp": fe.BreakpointUpdated(Wire.Str(a[0])!, Wire.Int(a[1]), Wire.Bool(a[2]), Wire.Bool(a[3])); break;
            case "rs": RemoteName = Wire.Str(a[0]); fe.RunspaceChanged(RemoteName); break;
            case "rfile": fe.OpenRemoteFile(Wire.Str(a[0])!, Wire.Str(a[1])!, Convert.FromBase64String(Wire.Str(a[2])!)); break;
            case "exit": fe.ExitRequested(Wire.Int(a[0])); break;
            case "ready": Ready?.Invoke(); break;
            case "diag": Diagnostic?.Invoke(Wire.Str(a[0]) ?? ""); break;
            case "hello": LoginParent = a.Count > 1 && a[1] is JsonValue lp && lp.TryGetValue<long>(out var l) ? new IntPtr(l) : IntPtr.Zero; break;
        }
    }

    JsonNode? OnRequest(string m, JsonArray a)
    {
        switch (m)
        {
            case "cred":
                var c = fe.PromptCredential(Wire.Str(a[0]) ?? "", Wire.Str(a[1]) ?? "", Wire.Str(a[2]), Wire.Str(a[3]));
                return c == null ? null : new JsonObject { ["u"] = c.UserName, ["p"] = new NetworkCredential("", c.Password).Password };
            case "choice":
                var choices = (a[2] as JsonArray ?? new JsonArray()).OfType<JsonArray>().Select(x => (Wire.Str(x[0]) ?? "", Wire.Str(x[1]) ?? "")).ToList();
                try { return Wire.I(fe.PromptChoice(Wire.Str(a[0]) ?? "", Wire.Str(a[1]) ?? "", choices, Wire.Int(a[3], -1))); }
                catch (PipelineStoppedException) { return Wire.I(-1); }
            case "dbgstop":
                var content = Wire.Str(a[2]);
                fe.DebugStopped(Wire.Str(a[0]), Wire.Int(a[1]), content == null ? null : Convert.FromBase64String(content));
                return null;
        }
        if (m.StartsWith("psise.")) return broker.Handle(m, a);
        throw new InvalidOperationException("Unbekannte Anfrage " + m);
    }
}

/// <summary>
/// Gibt der PowerShell im eigenen Prozess Zugriff auf das $psISE-Objektmodell der Oberfläche:
/// Objekte bekommen Nummern (Handles), Eigenschaften und Methoden werden per Reflection ausgeführt.
/// </summary>
public sealed class ObjectBroker
{
    readonly Dictionary<int, object> byId = new();
    readonly Dictionary<object, int> ids = new(ReferenceEqualityComparer.Instance);
    readonly ConditionalWeakTable<ScriptBlock, StrongBox<int>> sbIds = new();
    int next = 1;

    /// <summary>Zusätzliche Umwandlung (z. B. Text → Color/KeyGesture). null = nicht zuständig.</summary>
    public Func<object?, Type, object?>? Convert;
    /// <summary>Zusätzliche Kodierung (z. B. Color → „#RRGGBB“). null = nicht zuständig.</summary>
    public Func<object, JsonNode?>? EncodeExtra;

    public ObjectBroker(object root) { byId[0] = root; ids[root] = 0; }

    public int? ScriptBlockId(ScriptBlock sb) => sbIds.TryGetValue(sb, out var b) ? b.Value : null;

    object Obj(JsonNode? n)
    {
        lock (byId) return byId.TryGetValue(Wire.Int(n, -1), out var o) ? o : throw new InvalidOperationException("Objekt nicht mehr vorhanden.");
    }

    JsonNode Ref(object o)
    {
        int id;
        lock (byId)
        {
            if (!ids.TryGetValue(o, out id)) { id = next++; ids[o] = id; byId[id] = o; }
        }
        return new JsonObject { ["$h"] = id, ["t"] = o.GetType().Name, ["e"] = o is IEnumerable && o is not string };
    }

    JsonNode? Enc(object? v) => Wire.Encode(v, o =>
    {
        if (EncodeExtra?.Invoke(o) is { } x) return x;
        if (o is System.Text.Encoding e) return JsonValue.Create(e.WebName);
        if (o is ScriptBlock sb) return JsonValue.Create(sb.ToString());
        var asm = o.GetType().Assembly.GetName().Name ?? "";
        if (asm.StartsWith("System") || asm == "mscorlib" || o.GetType().IsArray) return null;
        return Ref(o);
    });

    object? Dec(JsonNode? n) => Wire.Decode(n, o =>
    {
        if (o["$h"] is { } h) return Obj(h);
        if (o["$sb"] is { } sbId)
        {
            var sb = ScriptBlock.Create(Wire.Str(o["text"]) ?? "");
            sbIds.Add(sb, new StrongBox<int>(Wire.Int(sbId)));
            return sb;
        }
        return null;
    });

    object? To(object? v, Type t)
    {
        if (v == null) return t.IsValueType && Nullable.GetUnderlyingType(t) == null ? Activator.CreateInstance(t) : null;
        if (t.IsInstanceOfType(v)) return v;
        if (Convert?.Invoke(v, t) is { } c) return c;
        return LanguagePrimitives.ConvertTo(v, t, System.Globalization.CultureInfo.InvariantCulture);
    }

    public JsonNode? Handle(string m, JsonArray a)
    {
        var target = Obj(a[0]);
        var type = target.GetType();
        switch (m)
        {
            case "psise.get":
                {
                    var name = Wire.Str(a[1])!;
                    var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
                            ?? throw new MissingMemberException($"{type.Name} hat keine Eigenschaft „{name}“.");
                    return Enc(Unwrap(() => p.GetValue(target)));
                }
            case "psise.set":
                {
                    var name = Wire.Str(a[1])!;
                    var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                    if (p == null || !p.CanWrite) throw new MissingMemberException($"{type.Name}.{name} kann nicht gesetzt werden.");
                    var v = To(Dec(a[2]), p.PropertyType);
                    Unwrap(() => { p.SetValue(target, v); return null; });
                    return null;
                }
            case "psise.call":
                {
                    var name = Wire.Str(a[1])!;
                    var args = (a[2] as JsonArray ?? new JsonArray()).Select(Dec).ToArray();
                    Exception? last = null;
                    foreach (var mi in type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                 .Where(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.GetParameters().Length))
                    {
                        var ps = mi.GetParameters();
                        int required = ps.Count(p => !p.HasDefaultValue);
                        if (args.Length < required || args.Length > ps.Length) continue;
                        object?[] conv;
                        try { conv = ps.Select((p, i) => i < args.Length ? To(args[i], p.ParameterType) : p.DefaultValue).ToArray(); }
                        catch (Exception ex) { last = ex; continue; }
                        return Enc(Unwrap(() => mi.Invoke(target, conv)));
                    }
                    throw last ?? new MissingMethodException($"{type.Name} hat keine Methode „{name}“ mit {args.Length} Argument(en).");
                }
            case "psise.index":
            case "psise.setindex":
                {
                    var idx = Dec(a[1]);
                    var p = type.GetProperties().FirstOrDefault(x => x.GetIndexParameters().Length == 1 && x.Name == "Item")
                            ?? throw new MissingMemberException($"{type.Name} hat keinen Index.");
                    var key = To(idx, p.GetIndexParameters()[0].ParameterType);
                    if (m == "psise.index") return Enc(Unwrap(() => p.GetValue(target, new[] { key })));
                    var v = To(Dec(a[2]), p.PropertyType);
                    Unwrap(() => { p.SetValue(target, v, new[] { key }); return null; });
                    return null;
                }
            case "psise.enum":
                return target is IEnumerable en ? new JsonArray(en.Cast<object?>().Select(Enc).ToArray()) : new JsonArray();
            case "psise.str":
                return JsonValue.Create(target.ToString());
            case "psise.members":
                return new JsonArray(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).Select(p => p.Name)
                    .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(x => !x.IsSpecialName).Select(x => x.Name))
                    .Distinct().Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
        }
        throw new InvalidOperationException("Unbekannt: " + m);
    }

    static object? Unwrap(Func<object?> f)
    {
        try { return f(); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
