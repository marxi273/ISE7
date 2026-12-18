// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.IO;

namespace Ise7;

/// <summary>Diagnoseprotokoll %APPDATA%\ISE7\ise7.log (für Fehlersuche, max. ~1 MB).</summary>
static class Log
{
    static readonly object gate = new();
    public static string FilePath => Path.Combine(Settings.Dir, "ise7.log");

    public static void Write(string msg)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Settings.Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(FilePath, FilePath + ".alt", true);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {msg}{Environment.NewLine}";
                for (int i = 0; i < 5; i++)
                {   // mehrere ISE7-Prozesse schreiben in dieselbe Datei
                    try { File.AppendAllText(FilePath, line); break; }
                    catch (IOException) { System.Threading.Thread.Sleep(20); }
                }
            }
        }
        catch { }
    }
}
