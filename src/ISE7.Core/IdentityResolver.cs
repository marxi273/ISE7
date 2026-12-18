// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Runtime.Loader;

namespace Ise7.Core;

/// <summary>
/// Löst fehlende Anmelde-Bibliotheken (Microsoft.IdentityModel.*, Microsoft.Identity.*) auf.
/// Hintergrund: Skripte laden MSAL gern per Add-Type -Path direkt aus einem Modulordner (z. B. Graph\Dependencies\Core).
/// Deren Abhängigkeiten liegen dort oft in einem anderen Ordner (Graph\Dependencies) oder sind nur im isolierten
/// Ladekontext des Moduls geladen → „Could not load file or assembly Microsoft.IdentityModel.Abstractions 8.x“.
/// Windows PowerShell 5.1 kam damit zurecht, PowerShell 7 ohne Hilfe nicht.
/// Reihenfolge: bereits geladene passende Version (beliebiger Ladekontext) → Suche in den Modulordnern (höchste Version).
/// </summary>
public static class IdentityResolver
{
    static int registered;
    static readonly object sync = new();
    static readonly Dictionary<string, string?> cache = new(StringComparer.OrdinalIgnoreCase);

    static bool Handles(string? n) => n != null &&
        (n.StartsWith("Microsoft.IdentityModel.", StringComparison.OrdinalIgnoreCase) ||
         n.StartsWith("Microsoft.Identity.", StringComparison.OrdinalIgnoreCase) ||
         n.StartsWith("System.IdentityModel.", StringComparison.OrdinalIgnoreCase));

    static readonly string[] ModuleNames =
    {
        "Microsoft.Graph.Authentication", "ExchangeOnlineManagement", "Az.Accounts", "MicrosoftTeams", "PnP.PowerShell",
        "Microsoft.Online.SharePoint.PowerShell", "MSAL.PS",
    };

    public static void Register(Action<string>? log)
    {
        if (Interlocked.Exchange(ref registered, 1) == 1) return;
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            if (!Handles(name.Name)) return null;
            try
            {
                var a = Resolve(ctx, name);
                if (a != null) log?.Invoke($"Anmelde-Bibliothek aufgelöst: {name.Name} {name.Version} → {a.GetName().Version} ({a.Location})");
                else log?.Invoke($"Anmelde-Bibliothek nicht gefunden: {name.FullName}");
                return a;
            }
            catch (Exception ex) { log?.Invoke($"Anmelde-Bibliothek {name.Name}: {ex.Message}"); return null; }
        };
    }

    static Assembly? Resolve(AssemblyLoadContext ctx, AssemblyName req)
    {
        // 1) schon geladen? Höchste Version ≥ angefordert, bevorzugt im Standard-Ladekontext
        Assembly? best = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var n = a.GetName();
            if (!string.Equals(n.Name, req.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (req.Version != null && n.Version != null && n.Version < req.Version) continue;
            bool def = AssemblyLoadContext.GetLoadContext(a) == AssemblyLoadContext.Default;
            if (best == null || (def && AssemblyLoadContext.GetLoadContext(best) != AssemblyLoadContext.Default) || n.Version > best.GetName().Version)
                best = a;
        }
        if (best != null) return best;

        // 2) in den Modulordnern suchen
        string key = req.Name + "|" + req.Version;
        string? path;
        lock (sync)
        {
            if (!cache.TryGetValue(key, out path))
            {
                path = FindFile(req);
                cache[key] = path;
            }
        }
        return path == null ? null : ctx.LoadFromAssemblyPath(path);
    }

    static IEnumerable<string> SearchDirs()
    {
        var dirs = new List<string>();
        void Add(string? d) { if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && !dirs.Contains(d, StringComparer.OrdinalIgnoreCase)) dirs.Add(d); }
        // Ordner bereits geladener Anmelde-/Graph-DLLs zuerst (das passt am besten zusammen)
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            string loc;
            try { loc = a.Location; } catch { continue; }
            var n = a.GetName().Name ?? "";
            if (string.IsNullOrEmpty(loc) || !(Handles(n) || n.StartsWith("Microsoft.Graph", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Azure.", StringComparison.OrdinalIgnoreCase))) continue;
            var d = Path.GetDirectoryName(loc);
            Add(d);
            Add(Path.GetDirectoryName(d));
        }
        // dann die Modulordner der bekannten Module
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Modules"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "Modules"),
        }.Concat((Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        foreach (var r in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var m in ModuleNames)
                Add(Path.Combine(r, m));
        return dirs;
    }

    static bool IsFramework(string p)
    {
        p = p.Replace('/', '\\').ToLowerInvariant();
        return p.Contains("\\desktop\\") || p.Contains("\\netfx") || p.Contains("\\netframework") || p.Contains("\\net4") || p.Contains("\\net35");
    }

    static string? FindFile(AssemblyName req)
    {
        string? bestOk = null, bestAny = null;
        Version? verOk = null, verAny = null;
        foreach (var d in SearchDirs())
        {
            string[] files;
            try { files = Directory.GetFiles(d, req.Name + ".dll", SearchOption.AllDirectories); } catch { continue; }
            foreach (var f in files)
            {
                if (IsFramework(f)) continue;
                Version? v;
                try { v = AssemblyName.GetAssemblyName(f).Version; } catch { continue; }
                if (v == null) continue;
                if (req.Version == null || v >= req.Version) { if (verOk == null || v > verOk) { verOk = v; bestOk = f; } }
                if (verAny == null || v > verAny) { verAny = v; bestAny = f; }
            }
            if (bestOk != null) break;   // im ersten passenden Ordner(-baum) bleiben
        }
        return bestOk ?? bestAny;
    }
}
