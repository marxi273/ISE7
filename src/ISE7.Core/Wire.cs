// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Collections;
using System.Collections.Concurrent;
using System.Management.Automation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ise7.Core;

/// <summary>
/// Nachrichtenkanal zwischen ISE7-Oberfläche und PowerShell-Prozess über eine Named Pipe.
/// Rahmen: 4 Byte Länge + UTF-8-JSON {"k":"evt|req|res","id":n,"m":"methode","a":[…],"r":…,"e":"fehler"}.
/// Ereignisse werden in Reihenfolge auf dem Lesethread verarbeitet, Anfragen parallel im Threadpool.
/// </summary>
public sealed class Channel : IDisposable
{
    readonly Stream stream;
    readonly object writeLock = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> pending = new();
    int nextId;
    volatile bool closed;

    /// <summary>Ereignis (keine Antwort).</summary>
    public Action<string, JsonArray>? OnEvent;
    /// <summary>Anfrage → Antwort (läuft im Threadpool).</summary>
    public Func<string, JsonArray, JsonNode?>? OnRequest;
    public event Action? Closed;
    public bool IsClosed => closed;

    public Channel(Stream stream) => this.stream = stream;

    public void Start()
    {
        var t = new Thread(ReadLoop) { IsBackground = true, Name = "ISE7-Kanal" };
        t.Start();
    }

    void ReadLoop()
    {
        var len = new byte[4];
        try
        {
            while (true)
            {
                if (!ReadExact(len, 4)) break;
                int n = BitConverter.ToInt32(len, 0);
                if (n <= 0 || n > 512 * 1024 * 1024) break;
                var buf = new byte[n];
                if (!ReadExact(buf, n)) break;
                var msg = JsonNode.Parse(buf)!.AsObject();
                var kind = (string?)msg["k"];
                switch (kind)
                {
                    case "evt":
                        try { OnEvent?.Invoke((string)msg["m"]!, (msg["a"] as JsonArray) ?? new JsonArray()); } catch { }
                        break;
                    case "req":
                        var id = (int)msg["id"]!;
                        var m = (string)msg["m"]!;
                        var a = (msg["a"] as JsonArray) ?? new JsonArray();
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            JsonObject res;
                            try { res = new JsonObject { ["k"] = "res", ["id"] = id, ["r"] = OnRequest?.Invoke(m, a) }; }
                            catch (Exception ex) { res = new JsonObject { ["k"] = "res", ["id"] = id, ["e"] = (ex.InnerException ?? ex).Message }; }
                            Write(res);
                        });
                        break;
                    case "res":
                        if (pending.TryRemove((int)msg["id"]!, out var tcs))
                        {
                            if (msg["e"] is { } e) tcs.TrySetException(new InvalidOperationException((string?)e));
                            else tcs.TrySetResult(msg["r"]?.DeepClone());
                        }
                        break;
                }
            }
        }
        catch { }
        finally
        {
            closed = true;
            foreach (var p in pending.Values) p.TrySetException(new IOException("Die Verbindung zum PowerShell-Prozess ist beendet."));
            Closed?.Invoke();
        }
    }

    bool ReadExact(byte[] b, int n)
    {
        int off = 0;
        while (off < n)
        {
            int r = stream.Read(b, off, n - off);
            if (r <= 0) return false;
            off += r;
        }
        return true;
    }

    void Write(JsonObject o)
    {
        if (closed) return;
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString());
        lock (writeLock)
        {
            try
            {
                stream.Write(BitConverter.GetBytes(bytes.Length));
                stream.Write(bytes);
                stream.Flush();
            }
            catch { closed = true; }
        }
    }

    public void Send(string method, params JsonNode?[] args) =>
        Write(new JsonObject { ["k"] = "evt", ["m"] = method, ["a"] = new JsonArray(args.Select(a => a?.DeepClone()).ToArray()) });

    public JsonNode? Request(string method, int timeoutMs, params JsonNode?[] args)
    {
        var t = RequestAsync(method, args);
        if (timeoutMs <= 0) return t.GetAwaiter().GetResult();
        if (!t.Wait(timeoutMs)) throw new TimeoutException($"Keine Antwort auf „{method}“ innerhalb von {timeoutMs} ms.");
        return t.GetAwaiter().GetResult();
    }

    public Task<JsonNode?> RequestAsync(string method, params JsonNode?[] args)
    {
        var id = Interlocked.Increment(ref nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (closed) { tcs.SetException(new IOException("Die Verbindung zum PowerShell-Prozess ist beendet.")); return tcs.Task; }
        pending[id] = tcs;
        Write(new JsonObject { ["k"] = "req", ["id"] = id, ["m"] = method, ["a"] = new JsonArray(args.Select(a => a?.DeepClone()).ToArray()) });
        if (closed && pending.TryRemove(id, out _)) tcs.TrySetException(new IOException("Die Verbindung zum PowerShell-Prozess ist beendet."));
        return tcs.Task;
    }

    public void Dispose()
    {
        closed = true;
        try { stream.Dispose(); } catch { }
    }
}

/// <summary>Werte ↔ JSON. Komplexe Objekte über Rückrufe (Handles, Skriptblöcke).</summary>
public static class Wire
{
    public static JsonNode? S(string? s) => s == null ? null : JsonValue.Create(s);
    public static JsonNode I(int i) => JsonValue.Create(i);
    public static JsonNode B(bool b) => JsonValue.Create(b);

    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString();
    public static int Int(JsonNode? n, int def = 0) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : n is JsonValue v2 && v2.TryGetValue<double>(out var d) ? (int)d : def;
    public static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Allgemeine Kodierung. complex = Rückruf für Objekte, die nicht als Wert übertragbar sind (null → ToString).</summary>
    public static JsonNode? Encode(object? o, Func<object, JsonNode?>? complex = null, int depth = 0)
    {
        if (o is PSObject p)
        {
            if (p.BaseObject is PSCustomObject) return EncodeProps(p, complex, depth);
            o = p.BaseObject;
        }
        switch (o)
        {
            case null: return null;
            case string s: return JsonValue.Create(s);
            case bool b: return JsonValue.Create(b);
            case char c: return JsonValue.Create(c.ToString());
            case byte or sbyte or short or ushort or int or uint or long:
                return new JsonObject { ["$i"] = Convert.ToInt64(o) };
            case ulong or float or double or decimal:
                return new JsonObject { ["$d"] = Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture) };
            case DateTime dt: return new JsonObject { ["$dt"] = dt.ToString("o") };
            case TimeSpan ts: return new JsonObject { ["$ts"] = ts.Ticks };
            case Enum e: return JsonValue.Create(e.ToString());
            case byte[] bytes: return new JsonObject { ["$b"] = Convert.ToBase64String(bytes) };
            case Guid g: return JsonValue.Create(g.ToString());
        }
        if (complex?.Invoke(o) is { } special) return special;
        if (depth < 4)
        {
            if (o is IDictionary dict)
            {
                var jo = new JsonObject();
                foreach (DictionaryEntry de in dict) jo[de.Key?.ToString() ?? ""] = Encode(de.Value, complex, depth + 1);
                return new JsonObject { ["$o"] = jo };
            }
            if (o is IEnumerable en)
            {
                var arr = new JsonArray();
                int n = 0;
                foreach (var x in en) { if (n++ > 100000) break; arr.Add(Encode(x, complex, depth + 1)); }
                return arr;
            }
        }
        return JsonValue.Create(o.ToString());
    }

    static JsonNode EncodeProps(PSObject p, Func<object, JsonNode?>? complex, int depth)
    {
        var jo = new JsonObject();
        if (depth < 4)
            foreach (var prop in p.Properties)
            {
                object? v;
                try { v = prop.Value; } catch { v = null; }
                jo[prop.Name] = Encode(v, complex, depth + 1);
            }
        return new JsonObject { ["$o"] = jo };
    }

    /// <summary>Dekodieren. special = Rückruf für Handles/Skriptblöcke ($h, $sb).</summary>
    public static object? Decode(JsonNode? n, Func<JsonObject, object?>? special = null)
    {
        switch (n)
        {
            case null: return null;
            case JsonValue v:
                if (v.TryGetValue<string>(out var s)) return s;
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<long>(out var l)) return l is >= int.MinValue and <= int.MaxValue ? (int)l : l;
                if (v.TryGetValue<double>(out var d)) return d;
                return v.ToJsonString();
            case JsonArray a:
                return a.Select(x => Decode(x, special)).ToArray();
            case JsonObject o:
                if (o["$i"] is { } i) { var x = (long)i; return x is >= int.MinValue and <= int.MaxValue ? (int)x : x; }
                if (o["$d"] is { } dd) return (double)dd;
                if (o["$dt"] is { } dt) return DateTime.Parse((string)dt!, null, System.Globalization.DateTimeStyles.RoundtripKind);
                if (o["$ts"] is { } ts) return TimeSpan.FromTicks((long)ts);
                if (o["$b"] is { } bb) return Convert.FromBase64String((string)bb!);
                if (o["$o"] is JsonObject props)
                {
                    var p = new PSObject();
                    foreach (var kv in props) p.Properties.Add(new PSNoteProperty(kv.Key, Decode(kv.Value, special)));
                    return p;
                }
                if (special?.Invoke(o) is { } sp) return sp;
                return o.ToJsonString();
        }
        return null;
    }
}
