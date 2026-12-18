// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

namespace Ise7.Core;

/// <summary>Zerlegt Text mit ANSI-Farbsequenzen (ESC[..m) in farbige Stücke; andere Sequenzen werden entfernt.</summary>
public static class Ansi
{
    static readonly ConsoleColor[] Normal = { ConsoleColor.Black, ConsoleColor.DarkRed, ConsoleColor.DarkGreen, ConsoleColor.DarkYellow,
        ConsoleColor.DarkBlue, ConsoleColor.DarkMagenta, ConsoleColor.DarkCyan, ConsoleColor.Gray };
    static readonly ConsoleColor[] Bright = { ConsoleColor.DarkGray, ConsoleColor.Red, ConsoleColor.Green, ConsoleColor.Yellow,
        ConsoleColor.Blue, ConsoleColor.Magenta, ConsoleColor.Cyan, ConsoleColor.White };

    public static void Write(IFrontend fe, string text, ConsoleColor? fg, ConsoleColor? bg)
    {
        if (text.IndexOf('\x1b') < 0) { fe.Write(text, fg, bg); return; }
        ConsoleColor? f = fg, b = bg;
        int i = 0, start = 0;
        while (i < text.Length)
        {
            if (text[i] != '\x1b') { i++; continue; }
            if (i > start) fe.Write(text[start..i], f, b);
            int j = i + 1;
            if (j < text.Length && text[j] == '[')
            {
                j++;
                int ps = j;
                while (j < text.Length && (char.IsDigit(text[j]) || text[j] == ';' || text[j] == '?')) j++;
                if (j < text.Length)
                {
                    if (text[j] == 'm') Apply(text[ps..j], ref f, ref b, fg, bg);
                    else if (text[j] == 'J' && text[ps..j] is "2" or "3") fe.ClearOutput();   // Clear-Host per Escape-Sequenz
                    j++;
                }
            }
            else if (j < text.Length && text[j] == ']')
            {   // OSC (z. B. Hyperlinks) bis BEL oder ESC\ überspringen
                while (j < text.Length && text[j] != '\a' && !(text[j] == '\x1b' && j + 1 < text.Length && text[j + 1] == '\\')) j++;
                j += j < text.Length && text[j] == '\a' ? 1 : 2;
            }
            else j++;
            i = start = Math.Min(j, text.Length);
        }
        if (start < text.Length) fe.Write(text[start..], f, b);
    }

    static void Apply(string p, ref ConsoleColor? f, ref ConsoleColor? b, ConsoleColor? df, ConsoleColor? db)
    {
        var parts = p.Length == 0 ? new[] { "0" } : p.Split(';');
        bool bold = false;
        for (int k = 0; k < parts.Length; k++)
        {
            if (!int.TryParse(parts[k], out int c)) continue;
            if (c == 0) { f = df; b = db; }
            else if (c == 1) bold = true;
            else if (c >= 30 && c <= 37) f = Normal[c - 30];
            else if (c >= 90 && c <= 97) f = Bright[c - 90];
            else if (c == 39) f = df;
            else if (c >= 40 && c <= 47) b = Normal[c - 40];
            else if (c >= 100 && c <= 107) b = Bright[c - 100];
            else if (c == 49) b = db;
            else if ((c == 38 || c == 48) && k + 1 < parts.Length)
            {   // 256/RGB-Farben: überspringen, ungefähr abbilden ist den Aufwand nicht wert
                k += parts[k + 1] == "5" ? 2 : parts[k + 1] == "2" ? 4 : 1;
            }
        }
        // fett + normale Farbe = helle Farbe (so färbt pwsh z. B. Tabellenköpfe grün)
        if (bold && f is { } ff && Array.IndexOf(Normal, ff) is var n and > 0) f = Bright[n];
    }
}
