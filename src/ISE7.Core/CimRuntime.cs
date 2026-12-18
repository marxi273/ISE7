// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace Ise7.Core;

/// <summary>
/// CIM-Laufzeit (Get-CimInstance, CimCmdlets, viele Windows-Module) aus dem NuGet-Paket
/// Microsoft.Management.Infrastructure.Runtime.Win. Dessen Microsoft-Lizenz erlaubt keine Weitergabe –
/// deshalb liegt es NICHT in der ISE7-ZIP, sondern wird beim ersten Start direkt von nuget.org (Microsoft)
/// geladen, per SHA-512 geprüft und nach %LOCALAPPDATA%\ISE7\Komponenten entpackt. Ein Resolver lädt die
/// Dateien von dort, sobald PowerShell sie braucht.
/// </summary>
public static class CimRuntime
{
    public const string Package = "Microsoft.Management.Infrastructure.Runtime.Win";
    public const string Version = "3.0.0";
    // SHA-512 der signierten .nupkg von nuget.org (identisch mit dem NuGet-Cache-Eintrag *.nupkg.sha512)
    const string Sha512 = "4WS+AgnBwuUOhAkI2ZwBNfpDtN7clmXpaCchXHLOGHxNaIURue5+vn2qsVSvQiDupnk2UaVrmkjr44Hlv7AfkQ==";
    static readonly string Url = $"https://www.nuget.org/api/v2/package/{Package}/{Version}";
    const string NativeName = "microsoft.management.infrastructure.native.unmanaged.dll";
    static readonly (string Entry, string File)[] Files =
    {
        ("runtimes/win-x64/lib/netstandard1.6/microsoft.management.infrastructure.dll", "microsoft.management.infrastructure.dll"),
        ("runtimes/win-x64/lib/netstandard1.6/microsoft.management.infrastructure.native.dll", "microsoft.management.infrastructure.native.dll"),
        ("runtimes/win-x64/native/" + NativeName, NativeName),
    };

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ISE7", "Komponenten", Package + "." + Version);

    public static bool Present => Files.All(f => File.Exists(Path.Combine(Dir, f.File)));

    static int installed;

    /// <summary>Früh in jedem Prozess aufrufen (Oberfläche, PowerShell-Hintergrundprozess, pwsh.exe).</summary>
    public static void InstallResolver()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref installed, 1) == 1) return;
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            if (name.Name == null || !name.Name.StartsWith("Microsoft.Management.Infrastructure", StringComparison.OrdinalIgnoreCase)) return null;
            var p = Path.Combine(Dir, name.Name.ToLowerInvariant() + ".dll");
            return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
        };
        // Die native Hilfs-DLL gezielt aus dem Komponentenordner laden (unabhängig von DllImport-Suchpfaden)
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
        {
            var asm = e.LoadedAssembly;
            if (!string.Equals(asm.GetName().Name, "Microsoft.Management.Infrastructure.Native", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                NativeLibrary.SetDllImportResolver(asm, (lib, _, _) =>
                {
                    if (!lib.StartsWith("microsoft.management.infrastructure.native.unmanaged", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
                    var p = Path.Combine(Dir, NativeName);
                    return File.Exists(p) && NativeLibrary.TryLoad(p, out var h) ? h : IntPtr.Zero;
                });
            }
            catch (InvalidOperationException) { }   // schon gesetzt
        };
    }

    /// <summary>Lädt die Komponente, falls sie fehlt. Rückgabe: null = vorhanden/geladen, sonst Fehlermeldung.</summary>
    public static async Task<string?> EnsureAsync(Action<string>? log = null)
    {
        if (!OperatingSystem.IsWindows() || Present) return null;
        try
        {
            log?.Invoke($"CIM-Komponente fehlt – lade {Package} {Version} von nuget.org");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ISE7/" + (typeof(CimRuntime).Assembly.GetName().Version?.ToString(3) ?? "0"));
            var data = await http.GetByteArrayAsync(Url).ConfigureAwait(false);
            if (Convert.ToBase64String(SHA512.HashData(data)) != Sha512)
                return "Prüfsumme des Microsoft-Pakets stimmt nicht – nichts installiert.";
            var tmp = Dir + ".tmp-" + Environment.ProcessId;
            Directory.CreateDirectory(tmp);
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            {
                foreach (var (entry, file) in Files)
                {
                    var e = zip.Entries.FirstOrDefault(x => string.Equals(x.FullName, entry, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidDataException("Datei fehlt im Paket: " + entry);
                    e.ExtractToFile(Path.Combine(tmp, file), true);
                }
                var lic = zip.Entries.FirstOrDefault(x => x.FullName.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase));
                lic?.ExtractToFile(Path.Combine(tmp, "LICENSE.txt"), true);
            }
            if (Present) { Directory.Delete(tmp, true); return null; }   // parallel von einem anderen Prozess geladen
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
            Directory.Move(tmp, Dir);
            log?.Invoke("CIM-Komponente installiert: " + Dir);
            return null;
        }
        catch (Exception ex)
        {
            log?.Invoke("CIM-Komponente: Download fehlgeschlagen – " + ex.Message);
            return ex.Message;
        }
    }
}
