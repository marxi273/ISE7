// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Linq;
using System.Management.Automation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using Ise7.Core;

namespace Ise7;

/// <summary>IntelliSense-Liste im Editor über PowerShells eigene Vervollständigung (TabExpansion2).</summary>
static class Completion
{
    static CompletionWindow? open;
    public static bool IsOpen => open != null;

    public static void Attach(TextEditor ed, Func<IEngine> engine, Func<bool> enabled)
    {
        ed.TextArea.TextEntered += (_, e) =>
        {
            if (open != null || e.Text.Length != 1 || !enabled()) return;
            var c = e.Text[0];
            var off = ed.CaretOffset;
            char prev = off >= 2 ? ed.Document.GetCharAt(off - 2) : ' ';
            bool trigger = c switch
            {
                '-' => char.IsWhiteSpace(prev) || char.IsLetter(prev),
                '.' => char.IsLetterOrDigit(prev) && !char.IsDigit(prev) || prev is ')' or ']' or '_',
                '$' => true,
                ':' => prev == ':',
                '\\' or '/' => char.IsLetterOrDigit(prev) || prev is ':' or '.',
                _ => false
            };
            if (trigger) Show(ed, engine(), false);
        };
    }

    public static void Show(TextEditor ed, IEngine engine, bool manual)
    {
        if (!ed.Dispatcher.CheckAccess()) { ed.Dispatcher.BeginInvoke(() => Show(ed, engine, manual)); return; }
        var text = ed.Text;
        var caret = ed.CaretOffset;
        Task.Run(() => { try { return engine.Complete(text, caret); } catch { return null; } })
            .ContinueWith(t => ed.Dispatcher.BeginInvoke(() =>
            {
                try { ShowResult(ed, t.Result, text, caret, manual); }
                catch (Exception ex) { Log.Write("IntelliSense-Anzeige: " + ex.Message); }
            }));
    }

    static void ShowResult(TextEditor ed, CommandCompletion? cc, string text, int caret, bool manual)
    {
        if (cc == null || cc.CompletionMatches.Count == 0 || ed.CaretOffset != caret || ed.Text.Length != text.Length) return;
        if (manual && cc.CompletionMatches.Count == 1)
        {
            ed.Document.Replace(cc.ReplacementIndex, cc.ReplacementLength, cc.CompletionMatches[0].CompletionText);
            return;
        }
        open?.Close();
        var w = new CompletionWindow(ed.TextArea)
        {
            StartOffset = cc.ReplacementIndex,
            EndOffset = Math.Min(cc.ReplacementIndex + cc.ReplacementLength, ed.Document.TextLength),
            CloseWhenCaretAtBeginning = !manual,
            MinWidth = 260,
        };
        w.ResizeMode = ResizeMode.NoResize;
        foreach (var m in cc.CompletionMatches.Take(1000)) w.CompletionList.CompletionData.Add(new Item(m));
        open = w;
        w.Closed += (_, _) => { if (open == w) open = null; };
        w.Show();
        var typed = ed.Document.GetText(w.StartOffset, Math.Max(0, ed.CaretOffset - w.StartOffset));
        if (typed.Length > 0) w.CompletionList.SelectItem(typed);
    }

    sealed class Item : ICompletionData
    {
        readonly CompletionResult r;
        public Item(CompletionResult r) => this.r = r;
        public ImageSource? Image => null;
        public string Text => r.CompletionText;
        public object Content => new TextBlock { Text = (Symbol(r.ResultType) + " " + r.ListItemText) };
        public object Description => r.ToolTip;
        public double Priority => 0;
        public void Complete(TextArea textArea, ISegment seg, EventArgs e) => textArea.Document.Replace(seg, r.CompletionText);

        static string Symbol(CompletionResultType t) => t switch
        {
            CompletionResultType.Command => "▶",
            CompletionResultType.ParameterName => "–",
            CompletionResultType.ParameterValue => "=",
            CompletionResultType.Variable => "$",
            CompletionResultType.Property => "◆",
            CompletionResultType.Method => "ƒ",
            CompletionResultType.ProviderContainer => "📁",
            CompletionResultType.ProviderItem => "📄",
            CompletionResultType.Type => "T",
            CompletionResultType.Keyword => "k",
            _ => "·"
        };
    }
}
