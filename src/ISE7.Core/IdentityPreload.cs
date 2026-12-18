// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Diagnostics;
using System.Reflection;

namespace Ise7.Core;

/// <summary>
/// Lädt beim Start die neueste Microsoft-Anmeldebibliothek (MSAL), die in den Modulordnern liegt.
/// Hintergrund: In einem Prozess kann nur eine Version von Microsoft.Identity.Client geladen sein. Exchange Online,
/// Microsoft Graph, Az, Teams, PnP … bringen unterschiedliche Versionen mit – wer zuerst lädt, gewinnt, und ein Modul,
/// das eine neuere Version braucht, scheitert mit „Method not found …“. Mit der neuesten Version vorab funktionieren alle.
/// </summary>
public static class IdentityPreload
{
    static int done;

    static readonly string[] Modules =
    {
        "Microsoft.Graph.Authentication", "ExchangeOnlineManagement", "Az.Accounts", "MicrosoftTeams", "PnP.PowerShell",
        "Microsoft.Online.SharePoint.PowerShell", "MSAL.PS", "Microsoft.PowerShell.PSResourceGet", "AzureAD", "AzureADPreview",
        "Microsoft.Entra.Authentication", "Microsoft.Graph.Entra", "MSIdentityTools", "Maester",
    };

    static readonly string[] Dlls =
    {
        "Microsoft.IdentityModel.Abstractions.dll", "Microsoft.Identity.Client.dll", "Microsoft.Identity.Client.Extensions.Msal.dll",
        "Microsoft.Identity.Client.Broker.dll", "Microsoft.Identity.Client.NativeInterop.dll",
    };

    /// <summary>Jede später geladene Anmelde-DLL protokollieren (Fehlersuche bei Modulkonflikten).</summary>
    public static void Watch(Action<string> log)
    {
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
        {
            var n = e.LoadedAssembly.GetName();
            if (n.Name != null && (n.Name.StartsWith("Microsoft.Identity") || n.Name.StartsWith("Azure.Identity") || n.Name.StartsWith("Microsoft.Graph.Authentication") || n.Name.StartsWith("Microsoft.Exchange")))
                try { log($"geladen: {n.Name} {n.Version} aus {e.LoadedAssembly.Location}"); } catch { }
        };
    }

    public static void Run(Action<string> log)
    {
        if (Interlocked.Exchange(ref done, 1) == 1) return;
        try
        {
            var sw = Stopwatch.StartNew();
            var ps7 = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Modules"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "Modules"),
                Path.Combine(AppContext.BaseDirectory, "Modules"),
            };
            var roots = ps7.Concat((Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var found = new List<(string Name, Version Ver, string Path)>();
            foreach (var root in roots)
                foreach (var m in Modules)
                {
                    var dir = Path.Combine(root, m);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in SafeFiles(dir))
                    {
                        var name = Path.GetFileName(f);
                        if (!Dlls.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                        // .NET-Framework-Varianten (net45/net461/net472/Desktop) auslassen
                        var rel = f.Substring(dir.Length).ToLowerInvariant();
                        if (rel.Contains("net4") || rel.Contains("desktop") || rel.Contains("netfx") || rel.Contains("netframework") || rel.Contains("framework")) continue;
                        try
                        {
                            var an = AssemblyName.GetAssemblyName(f);
                            var fv = FileVersionInfo.GetVersionInfo(f);
                            var v = Version.TryParse(fv.FileVersion?.Split(' ')[0], out var x) ? x : an.Version ?? new Version(0, 0);
                            found.Add((name, Max(an.Version ?? new Version(0, 0), v), f));
                        }
                        catch { }
                    }
                }
            if (found.Count == 0) { log($"MSAL-Vorabladen: keine Anmeldebibliothek in den Modulordnern gefunden ({sw.ElapsedMilliseconds} ms)"); return; }
            // Den kompletten Satz aus EINEM Ordner nehmen: dem mit der neuesten MSAL. Nur was dort fehlt, kommt aus anderen Modulen.
            var msal = found.Where(f => f.Name.Equals("Microsoft.Identity.Client.dll", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Ver).FirstOrDefault();
            if (msal.Path == null) { log("MSAL-Vorabladen: keine MSAL gefunden"); return; }
            var setDir = Path.GetDirectoryName(msal.Path)!;
            log($"MSAL-Vorabladen: Satz aus {setDir} (MSAL {msal.Ver})");
            foreach (var name in Dlls)
            {
                var same = Path.Combine(setDir, name);
                string? path = File.Exists(same) ? same : null;
                if (path == null && name is "Microsoft.Identity.Client.Broker.dll" or "Microsoft.Identity.Client.NativeInterop.dll") continue;   // Broker nur passend zur MSAL
                path ??= found.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Ver).FirstOrDefault().Path;
                if (path == null) continue;
                var simple = Path.GetFileNameWithoutExtension(name);
                var already = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => string.Equals(x.GetName().Name, simple, StringComparison.OrdinalIgnoreCase));
                if (already != null) { log($"MSAL-Vorabladen: {simple} war schon geladen ({already.GetName().Version})"); continue; }
                try
                {
                    var asm = Assembly.LoadFrom(path);
                    log($"MSAL-Vorabladen: {simple} {asm.GetName().Version} aus {path}");
                }
                catch (Exception ex) { log($"MSAL-Vorabladen: {simple} konnte nicht geladen werden: {ex.Message}"); }
            }
            log($"MSAL-Vorabladen fertig in {sw.ElapsedMilliseconds} ms ({found.Count} Kandidaten)");
        }
        catch (Exception ex) { log("MSAL-Vorabladen: " + ex.Message); }
    }

    static Version Max(Version a, Version b) => a >= b ? a : b;

    static IEnumerable<string> SafeFiles(string dir)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((dir, 0));
        while (stack.Count > 0)
        {
            var (d, depth) = stack.Pop();
            string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
            try { files = Directory.GetFiles(d, "*.dll"); } catch { }
            try { if (depth < 6) subs = Directory.GetDirectories(d); } catch { }
            foreach (var f in files) yield return f;
            foreach (var s in subs) stack.Push((s, depth + 1));
        }
    }
}
