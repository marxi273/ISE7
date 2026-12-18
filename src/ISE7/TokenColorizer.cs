// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Ise7;

/// <summary>Färbt PowerShell-Code nach PSParser-Token-Typen – genau wie die ISE ($psISE.Options.TokenColors).</summary>
sealed class TokenColorizer : DocumentColorizingTransformer
{
    sealed class Tok : TextSegment { public PSTokenType Type; }

    readonly TextSegmentCollection<Tok> toks;
    readonly bool console;

    public TokenColorizer(TextDocument doc, bool console)
    {
        toks = new TextSegmentCollection<Tok>(doc);
        this.console = console;
    }

    public void Update(IEnumerable<PSToken> tokens, int docLength)
    {
        toks.Clear();
        foreach (var t in tokens)
        {
            if (t.Type is PSTokenType.NewLine or PSTokenType.Position || t.Length <= 0 || t.Start + t.Length > docLength) continue;
            toks.Add(new Tok { StartOffset = t.Start, Length = t.Length, Type = t.Type });
        }
    }

    public void Clear() => toks.Clear();

    /// <summary>Token an einer Stelle (für Variablen-Tooltips).</summary>
    public (PSTokenType Type, int Start, int Length)? TokenAt(int offset)
    {
        foreach (var t in toks.FindSegmentsContaining(offset)) return (t.Type, t.StartOffset, t.Length);
        return null;
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var map = console ? Theme.ConsoleTokenBrushes : Theme.TokenBrushes;
        foreach (var t in toks.FindOverlappingSegments(line.Offset, line.Length))
        {
            int a = Math.Max(t.StartOffset, line.Offset), b = Math.Min(t.EndOffset, line.EndOffset);
            if (b <= a || !map.TryGetValue(t.Type, out Brush? br)) continue;
            ChangeLinePart(a, b, el => el.TextRunProperties.SetForegroundBrush(br));
        }
    }
}
