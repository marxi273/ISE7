// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.AvalonEdit.Utils;

namespace Ise7;

/// <summary>Ein Skript-Reiter: Editor, Datei (lokal oder remote), Haltepunkte, Färbung, Faltung, Syntaxfehler, Klammern.</summary>
public sealed class ScriptTab
{
    static int untitled;

    public sealed class Bp
    {
        public required TextAnchor Anchor;
        public bool Enabled = true;
        public int Line => Anchor.Line;
    }

    public TextEditor Editor { get; }
    public TabItem Item { get; }
    /// <summary>$psISE-Objekt dieser Datei.</summary>
    public ISEFile Obj { get; set; } = null!;
    /// <summary>Kennung für die automatische Sicherung.</summary>
    public Guid AutoSaveId { get; } = Guid.NewGuid();
    public string? FilePath { get; private set; }
    /// <summary>Datei liegt auf dem Remote-Rechner (psedit in Enter-PSSession).</summary>
    public string? RemoteComputer { get; private set; }
    public bool IsRemote => RemoteComputer != null;
    public bool IsUntitled => FilePath == null;
    public Encoding FileEncoding { get; set; } = new UTF8Encoding(true);
    public bool Dirty { get; private set; }
    public bool IsRecovered { get; set; }
    public string Title { get; private set; }
    public readonly List<Bp> Breakpoints = new();
    public int? DebugLine { get; private set; }
    public event Action<ScriptTab>? CloseRequested;
    public event Action? Changed;
    /// <summary>Haltepunkt per Mausklick geändert → mit der Engine abgleichen.</summary>
    public event Action<ScriptTab>? BreakpointsEdited;
    /// <summary>Variablenwert beim Debuggen: (Ausdruck, Antwort) – false = gerade nicht angehalten.</summary>
    public Func<string, Action<string?>, bool>? HoverEvaluate;
    public Func<string, int, CommandCompletion?>? CompleteFunc;
    public TabCompleter TabCompletion { get; }
    public SearchPanel Search { get; }

    readonly TextBlock header = new();
    readonly FoldingManager folding;
    readonly DispatcherTimer parseTimer;
    readonly TokenColorizer colorizer;
    ParseError[] errors = Array.Empty<ParseError>();
    readonly TextSegmentCollection<TextSegment> executed;
    Dictionary<int, int> braces = new();
    int braceA = -1, braceB = -1, version;
    bool showOutlining = true;
    readonly ToolTip tip = new() { MaxWidth = 700 };

    public ScriptTab(Settings s)
    {
        Title = $"Unbenannt{++untitled}.ps1";
        Editor = new TextEditor
        {
            FontFamily = new FontFamily(s.FontFamily),
            FontSize = s.EditorSize,
            ShowLineNumbers = s.ShowLineNumbers,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = s.HighlightCurrentLine;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.EnableRectangularSelection = true;
        Editor.Options.AllowToggleOverstrikeMode = true;
        Search = SearchPanel.Install(Editor.TextArea);
        ConsoleView.CaretHomeAfterCopy(Editor);
        Editor.TextArea.LeftMargins.Insert(0, new BreakpointMargin(this));
        Editor.TextArea.TextView.BackgroundRenderers.Add(new LineMarker(this));
        Editor.TextArea.TextView.BackgroundRenderers.Add(new ErrorMarker(this));
        colorizer = new TokenColorizer(Editor.Document, false);
        executed = new TextSegmentCollection<TextSegment>(Editor.Document);
        Editor.TextArea.TextView.LineTransformers.Add(colorizer);
        folding = FoldingManager.Install(Editor.TextArea);
        Editor.TextArea.IndentationStrategy = new ICSharpCode.AvalonEdit.Indentation.DefaultIndentationStrategy();
        TabCompletion = new TabCompleter(Editor, (t, c) => CompleteFunc?.Invoke(t, c));
        ApplySettings(s);

        parseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        parseTimer.Tick += (_, _) => { parseTimer.Stop(); Reparse(); };
        Editor.Document.TextChanged += (_, _) =>
        {
            if (!Dirty) { Dirty = true; UpdateHeader(); }
            if (executed.Count > 0) ClearExecuted();
            braces = new();
            SetBraces(-1, -1);
            parseTimer.Stop(); parseTimer.Start();
            Changed?.Invoke();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateBraces();
        Editor.TextArea.TextView.MouseHover += OnHover;
        Editor.TextArea.TextView.MouseHoverStopped += (_, _) => tip.IsOpen = false;
        Editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            // Tab-Vervollständigung im Skriptbereich (wie ISE): nur direkt hinter einem Wort, sonst normales Einrücken
            if (e.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && Editor.SelectionLength == 0 && TabCompletion.Enabled && !Completion.IsOpen)
            {
                var off = Editor.CaretOffset;
                if (TabCompletion.IsCycling || (off > 0 && !char.IsWhiteSpace(Editor.Document.GetCharAt(off - 1))))
                    if (TabCompletion.Complete(Keyboard.Modifiers == ModifierKeys.Shift)) e.Handled = true;
            }
        };

        var close = new Button
        {
            Content = "✕", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(6, 0, 0, 0), FontSize = 10,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Schließen (Strg+F4)",
            VerticalAlignment = VerticalAlignment.Center,
        };
        close.Click += (_, _) => CloseRequested?.Invoke(this);
        header.FontFamily = new FontFamily("Segoe UI");
        header.FontSize = 12;
        var hp = new StackPanel { Orientation = Orientation.Horizontal };
        hp.Children.Add(header);
        hp.Children.Add(close);
        Item = new TabItem { Header = hp, Content = Editor, Tag = this };
        Item.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(this); };
        UpdateHeader();
    }

    public void ApplySettings(Settings s)
    {
        Editor.FontFamily = new FontFamily(s.FontFamily);
        Editor.FontSize = s.EditorSize;
        Editor.ShowLineNumbers = s.ShowLineNumbers;
        Editor.Options.HighlightCurrentLine = s.HighlightCurrentLine;
        Editor.Background = Theme.ScriptBack;
        Editor.Foreground = Theme.ScriptFore;
        Editor.LineNumbersForeground = Theme.ScriptIsDark ? new SolidColorBrush(Color.FromRgb(0x85, 0x85, 0x85)) : new SolidColorBrush(Color.FromRgb(0x2B, 0x91, 0xAF));
        Editor.TextArea.Caret.CaretBrush = Theme.ScriptFore;
        Editor.TextArea.TextView.CurrentLineBackground = Theme.ScriptIsDark
            ? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) : new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x60, 0xC0));
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Theme.ScriptIsDark
            ? new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) : new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x60, 0xC0)), 1);
        TabCompletion.Enabled = s.TabCompletionInScript;
        if (showOutlining != s.ShowOutlining)
        {
            showOutlining = s.ShowOutlining;
            foreach (var m in Editor.TextArea.LeftMargins.OfType<FoldingMargin>()) m.Visibility = showOutlining ? Visibility.Visible : Visibility.Collapsed;
            if (!showOutlining) folding.Clear(); else Reparse();
        }
        Editor.TextArea.TextView.Redraw();
    }

    void UpdateHeader()
    {
        header.Text = (IsRemote ? $"[{RemoteComputer}] " : "") + Title + (Dirty ? " *" : "");
        Item.ToolTip = IsRemote ? $"{RemoteComputer}: {FilePath}" : FilePath ?? Title;
    }

    // ---------- Datei ----------
    public void Load(string path) => LoadBytes(File.ReadAllBytes(path), path, null);

    public void LoadBytes(byte[] bytes, string path, string? remoteComputer)
    {
        FileEncoding = Detect(bytes, out int skip);
        Editor.Document.Text = FileEncoding.GetString(bytes, skip, bytes.Length - skip);
        Editor.Document.UndoStack.ClearAll();
        RemoteComputer = remoteComputer;
        SetPath(path);
        Dirty = false;
        UpdateHeader();
        Reparse();
    }

    /// <summary>Wiederhergestellte Datei (automatische Sicherung): Inhalt + ursprünglicher Pfad, ungespeichert.</summary>
    public void Recover(string text, string? path, string title)
    {
        Editor.Document.Text = text;
        Editor.Document.UndoStack.ClearAll();
        if (path != null) SetPath(path); else Title = title;
        IsRecovered = true;
        Dirty = true;
        UpdateHeader();
        Reparse();
    }

    public static Encoding Detect(byte[] b, out int skip)
    {
        skip = 0;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { skip = 3; return new UTF8Encoding(true); }
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { skip = 2; return new UnicodeEncoding(false, true); }
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { skip = 2; return new UnicodeEncoding(true, true); }
        try { new UTF8Encoding(false, true).GetString(b); return new UTF8Encoding(false); }
        catch { return Encoding.GetEncoding(1252); }
    }

    public byte[] GetBytes()
    {
        var pre = FileEncoding.GetPreamble();
        var body = FileEncoding.GetBytes(Editor.Document.Text);
        var all = new byte[pre.Length + body.Length];
        pre.CopyTo(all, 0); body.CopyTo(all, pre.Length);
        return all;
    }

    public void Save(string? path = null)
    {
        if (IsRemote && path == null) throw new InvalidOperationException("Remote-Dateien werden über die Sitzung gespeichert.");
        path ??= FilePath ?? throw new InvalidOperationException("Kein Pfad");
        File.WriteAllBytes(path, GetBytes());
        RemoteComputer = null;
        SetPath(path);
        MarkSaved();
    }

    public void MarkSaved()
    {
        Dirty = false;
        IsRecovered = false;
        UpdateHeader();
    }

    void SetPath(string path)
    {
        FilePath = IsRemote ? path : Path.GetFullPath(path);
        Title = IsRemote ? path.Split('\\', '/').Last() : Path.GetFileName(path);
        UpdateHeader();
    }

    public void Print()
    {
        var pd = new PrintDialog();
        if (pd.ShowDialog() != true) return;
        var hl = new DocumentHighlighter(Editor.Document, HighlightingManager.Instance.GetDefinition("PowerShell"));
        var block = DocumentPrinter.ConvertTextDocumentToBlock(Editor.Document, hl);
        var fd = new FlowDocument(block)
        {
            FontFamily = Editor.FontFamily, FontSize = 10, PagePadding = new Thickness(60),
            PageHeight = pd.PrintableAreaHeight, PageWidth = pd.PrintableAreaWidth, ColumnGap = 0, ColumnWidth = pd.PrintableAreaWidth,
        };
        pd.PrintDocument(((IDocumentPaginatorSource)fd).DocumentPaginator, Title);
    }

    // ---------- Haltepunkte ----------
    public Bp? BreakpointAt(int line) => Breakpoints.FirstOrDefault(a => !a.Anchor.IsDeleted && a.Line == line);
    public bool HasBreakpoint(int line) => BreakpointAt(line) != null;

    public void ToggleBreakpoint(int line)
    {
        Breakpoints.RemoveAll(a => a.Anchor.IsDeleted);
        var hit = Breakpoints.Where(a => a.Line == line).ToList();
        if (hit.Count > 0) foreach (var a in hit) Breakpoints.Remove(a);
        else AddBreakpoint(line, true);
        Redraw();
    }

    void AddBreakpoint(int line, bool enabled)
    {
        if (line < 1 || line > Editor.Document.LineCount) return;
        var a = Editor.Document.CreateAnchor(Editor.Document.GetLineByNumber(line).Offset);
        a.MovementType = AnchorMovementType.BeforeInsertion;
        Breakpoints.Add(new Bp { Anchor = a, Enabled = enabled });
    }

    /// <summary>Änderung aus der Konsole (Set-/Remove-/Enable-/Disable-PSBreakpoint) übernehmen.</summary>
    public void ApplyEngineBreakpoint(int line, bool enabled, bool removed)
    {
        Breakpoints.RemoveAll(a => a.Anchor.IsDeleted);
        var bp = BreakpointAt(line);
        if (removed) { if (bp != null) Breakpoints.Remove(bp); }
        else if (bp != null) bp.Enabled = enabled;
        else AddBreakpoint(line, enabled);
        Redraw();
    }

    /// <summary>F8: ausgeführten Code markieren (bleibt bis zur nächsten Ausführung bzw. Änderung).</summary>
    public void MarkExecuted(int start, int length)
    {
        executed.Clear();
        if (length > 0) executed.Add(new TextSegment { StartOffset = start, Length = length });
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    public void ClearExecuted()
    {
        if (executed.Count == 0) return;
        executed.Clear();
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    internal IEnumerable<TextSegment> ExecutedSegments => executed;

    public void ClearBreakpoints() { Breakpoints.Clear(); Redraw(); }

    public void SetAllBreakpointsEnabled(bool on) { foreach (var b in Breakpoints) b.Enabled = on; Redraw(); }

    public IEnumerable<(int Line, bool Enabled)> BreakpointLines =>
        Breakpoints.Where(a => !a.Anchor.IsDeleted).GroupBy(a => a.Line).Select(g => (g.Key, g.First().Enabled));

    public void SetDebugLine(int? line)
    {
        DebugLine = line;
        if (line is int l && l >= 1 && l <= Editor.Document.LineCount)
        {
            Editor.ScrollToLine(l);
            Editor.TextArea.Caret.Line = l;
        }
        Redraw();
    }

    void Redraw()
    {
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        foreach (var m in Editor.TextArea.LeftMargins.OfType<BreakpointMargin>()) m.InvalidateVisual();
    }

    // ---------- Parser: Färbung, Faltung, Fehler, Klammern ----------
    /// <summary>Syntax im Hintergrund prüfen, Ergebnis immer auf dem Oberflächen-Thread übernehmen (egal, von wo aus aufgerufen).</summary>
    public void Reparse()
    {
        var d = Editor.Dispatcher;
        if (!d.CheckAccess()) { d.BeginInvoke(Reparse); return; }
        var my = ++version;
        var text = Editor.Document.Text;
        Task.Run(() =>
        {
            try
            {
                Parser.ParseInput(text, out Token[] tokens, out ParseError[] errs);
                var ps = PSParser.Tokenize(text, out _);
                d.BeginInvoke(() =>
                {
                    try
                    {
                        if (my != version) return;
                        errors = errs;
                        colorizer.Update(ps, Editor.Document.TextLength);
                        BuildFoldsAndBraces(tokens);
                        UpdateBraces();
                        Editor.TextArea.TextView.Redraw();
                    }
                    catch (Exception ex) { Log.Write("Syntaxprüfung (Anzeige): " + ex.Message); }
                });
            }
            catch (Exception ex) { Log.Write("Syntaxprüfung: " + ex.Message); }
        });
    }

    void BuildFoldsAndBraces(Token[] tokens)
    {
        var folds = new List<NewFolding>();
        var stack = new Stack<Token>();
        var regions = new Stack<Token>();
        var open = new Stack<Token>();
        var map = new Dictionary<int, int>();
        foreach (var t in tokens)
        {
            switch (t.Kind)
            {
                case TokenKind.LParen or TokenKind.AtParen or TokenKind.DollarParen or TokenKind.LCurly or TokenKind.AtCurly or TokenKind.LBracket:
                    open.Push(t); break;
                case TokenKind.RParen or TokenKind.RCurly or TokenKind.RBracket when open.Count > 0:
                    var o = open.Pop();
                    int oc = o.Extent.EndOffset - 1, cc = t.Extent.StartOffset;
                    map[oc] = cc; map[cc] = oc;
                    break;
            }
            switch (t.Kind)
            {
                case TokenKind.LCurly or TokenKind.AtCurly:
                    stack.Push(t); break;
                case TokenKind.RCurly when stack.Count > 0:
                    var s = stack.Pop();
                    if (t.Extent.StartLineNumber > s.Extent.StartLineNumber)
                        folds.Add(new NewFolding(s.Extent.StartOffset, t.Extent.EndOffset) { Name = s.Text + "…}" });
                    break;
                case TokenKind.Comment when t.Text.StartsWith("#region", StringComparison.OrdinalIgnoreCase):
                    regions.Push(t); break;
                case TokenKind.Comment when t.Text.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) && regions.Count > 0:
                    var r = regions.Pop();
                    folds.Add(new NewFolding(r.Extent.StartOffset, t.Extent.EndOffset) { Name = r.Text.Trim(), DefaultClosed = false });
                    break;
                case TokenKind.Comment when t.Text.StartsWith("<#") && t.Extent.EndLineNumber > t.Extent.StartLineNumber:
                    folds.Add(new NewFolding(t.Extent.StartOffset, t.Extent.EndOffset) { Name = "<#…#>" }); break;
                case TokenKind.HereStringExpandable or TokenKind.HereStringLiteral:
                    folds.Add(new NewFolding(t.Extent.StartOffset, t.Extent.EndOffset) { Name = "@\"…\"@" }); break;
            }
        }
        braces = map;
        var len = Editor.Document.TextLength;
        if (showOutlining) folding.UpdateFoldings(folds.Where(f => f.EndOffset <= len).OrderBy(f => f.StartOffset), -1);
    }

    public IReadOnlyList<ParseError> Errors => errors;

    void UpdateBraces()
    {
        var off = Editor.CaretOffset;
        if (braces.TryGetValue(off, out var m)) SetBraces(off, m);
        else if (off > 0 && braces.TryGetValue(off - 1, out m)) SetBraces(off - 1, m);
        else SetBraces(-1, -1);
    }

    void SetBraces(int a, int b)
    {
        if (a == braceA && b == braceB) return;
        braceA = a; braceB = b;
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    /// <summary>Strg+] – zur passenden Klammer springen.</summary>
    public void GoToMatch()
    {
        if (braceA < 0 || braceB < 0) return;
        var target = Editor.CaretOffset == braceA || Editor.CaretOffset == braceA + 1 ? braceB : braceA;
        Editor.CaretOffset = Math.Min(target + (target > braceA ? 1 : 0), Editor.Document.TextLength);
        Editor.TextArea.Caret.BringCaretToView();
    }

    public void ToggleAllFolds()
    {
        bool anyOpen = folding.AllFoldings.Any(f => !f.IsFolded);
        foreach (var f in folding.AllFoldings) f.IsFolded = anyOpen;
    }

    /// <summary>$psISE.CurrentFile.Editor.ToggleOutliningExpansion()</summary>
    public void ToggleFoldAtCaret()
    {
        var f = folding.GetFoldingsContaining(Editor.CaretOffset).LastOrDefault();
        if (f != null) f.IsFolded = !f.IsFolded;
    }

    /// <summary>Snippet einfügen (Strg+J): Code an der Cursorposition, danach Cursor an caretOffset im Snippet.</summary>
    public void InsertSnippet(string code, int caretOffset)
    {
        var doc = Editor.Document;
        var start = Editor.SelectionLength > 0 ? Editor.SelectionStart : Editor.CaretOffset;
        var line = doc.GetLineByOffset(start);
        var lineText = doc.GetText(line.Offset, start - line.Offset);
        var indent = lineText.Length - lineText.TrimStart().Length == lineText.Length ? lineText : "";
        code = code.Replace("\r\n", "\n");
        int caret = Math.Clamp(caretOffset, 0, code.Length);
        if (indent.Length > 0)
        {   // Folgezeilen so weit einrücken wie die aktuelle Zeile
            var before = code[..caret].Replace("\n", "\n" + indent);
            var after = code[caret..].Replace("\n", "\n" + indent);
            code = before + after; caret = before.Length;
        }
        caret += code[..caret].Count(c => c == '\n') * (Environment.NewLine.Length - 1);
        code = code.Replace("\n", Environment.NewLine);
        doc.BeginUpdate();
        if (Editor.SelectionLength > 0) doc.Remove(Editor.SelectionStart, Editor.SelectionLength);
        doc.Insert(start, code);
        doc.EndUpdate();
        Editor.CaretOffset = Math.Min(start + Math.Min(caret, code.Length), doc.TextLength);
        Editor.TextArea.Focus();
    }

    void OnHover(object sender, MouseEventArgs e)
    {
        var tv = Editor.TextArea.TextView;
        var pos = tv.GetPositionFloor(e.GetPosition(tv) + tv.ScrollOffset);
        if (pos == null) return;
        var off = Editor.Document.GetOffset(pos.Value.Location);
        // Variablenwert im Debugger
        if (HoverEvaluate != null && colorizer.TokenAt(off) is { Type: PSTokenType.Variable } tok)
        {
            var expr = Editor.Document.GetText(tok.Start, tok.Length);
            if (!expr.StartsWith("$")) expr = "$" + expr;
            var ok = HoverEvaluate(expr, v => Editor.Dispatcher.BeginInvoke(() =>
            {
                if (v == null) return;
                if (v.Length > 1500) v = v[..1500] + " …";
                tip.PlacementTarget = tv;
                tip.Content = new TextBlock { Text = $"{expr} = {(v.Length == 0 ? "$null" : v)}", FontFamily = Editor.FontFamily, TextWrapping = TextWrapping.Wrap };
                tip.IsOpen = true;
            }));
            if (ok) { e.Handled = true; return; }
        }
        var err = errors.FirstOrDefault(x => off >= x.Extent.StartOffset && off <= Math.Max(x.Extent.EndOffset, x.Extent.StartOffset + 1));
        if (err == null) return;
        tip.PlacementTarget = tv;
        tip.Content = err.Message;
        tip.IsOpen = true;
        e.Handled = true;
    }

    // ---------- Renderer ----------
    sealed class BreakpointMargin : AbstractMargin
    {
        readonly ScriptTab tab;
        public BreakpointMargin(ScriptTab tab) { this.tab = tab; Cursor = Cursors.Hand; ToolTip = "Klicken: Haltepunkt (F9)"; }
        protected override Size MeasureOverride(Size availableSize) => new(18, 0);

        protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
        {
            if (oldTextView != null) oldTextView.VisualLinesChanged -= Changed;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView != null) newTextView.VisualLinesChanged += Changed;
            InvalidateVisual();
        }
        void Changed(object? s, EventArgs e) => InvalidateVisual();

        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

        protected override void OnRender(DrawingContext dc)
        {
            var back = Theme.ScriptBack;   // wie ISE: kein abgesetzter Rand
            dc.DrawRectangle(back, null, new Rect(0, 0, RenderSize.Width, RenderSize.Height));
            var tv = TextView;
            if (tv == null || !tv.VisualLinesValid) return;
            foreach (var vl in tv.VisualLines)
            {
                int line = vl.FirstDocumentLine.LineNumber;
                var y = vl.GetTextLineVisualYPosition(vl.TextLines[0], VisualYPosition.LineMiddle) - tv.VerticalOffset;
                if (tab.BreakpointAt(line) is { } bp)
                {
                    if (bp.Enabled) dc.DrawEllipse(Theme.BreakpointDot, null, new Point(9, y), 6, 6);
                    else dc.DrawEllipse(null, new Pen(Theme.BreakpointDot, 1.6), new Point(9, y), 5.2, 5.2);
                }
                if (tab.DebugLine == line)
                {
                    var g = new StreamGeometry();
                    using (var c = g.Open()) { c.BeginFigure(new Point(3, y - 5), true, true); c.LineTo(new Point(14, y), true, false); c.LineTo(new Point(3, y + 5), true, false); }
                    dc.DrawGeometry(Brushes.Gold, new Pen(Brushes.DarkGoldenrod, 1), g);
                }
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var tv = TextView;
            if (tv == null) return;
            var pos = tv.GetPositionFloor(new Point(0, e.GetPosition(tv).Y) + tv.ScrollOffset);
            if (pos != null) { tab.ToggleBreakpoint(pos.Value.Line); tab.BreakpointsEdited?.Invoke(tab); }
            e.Handled = true;
        }
    }

    sealed class LineMarker : IBackgroundRenderer
    {
        readonly ScriptTab tab;
        public LineMarker(ScriptTab tab) => this.tab = tab;
        public KnownLayer Layer => KnownLayer.Background;
        public void Draw(TextView tv, DrawingContext dc)
        {
            if (!tv.VisualLinesValid) return;
            foreach (var seg in tab.ExecutedSegments)
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(tv, seg, true))
                    dc.DrawRectangle(Theme.ExecutedBack, null, new Rect(r.X, r.Y, Math.Max(r.Width, 6), r.Height));
            foreach (var vl in tv.VisualLines)
            {
                int line = vl.FirstDocumentLine.LineNumber;
                Brush? b = tab.DebugLine == line ? Theme.DebugLineBack : tab.BreakpointAt(line) is { Enabled: true } ? Theme.BreakpointBack : null;
                if (b == null) continue;
                var y = vl.VisualTop - tv.VerticalOffset;
                dc.DrawRectangle(b, null, new Rect(0, y, tv.ActualWidth + tv.HorizontalOffset, vl.Height));
            }
        }
    }

    sealed class ErrorMarker : IBackgroundRenderer
    {
        readonly ScriptTab tab;
        public ErrorMarker(ScriptTab tab) => this.tab = tab;
        public KnownLayer Layer => KnownLayer.Selection;
        public void Draw(TextView tv, DrawingContext dc)
        {
            if (!tv.VisualLinesValid) return;
            var len = tab.Editor.Document.TextLength;
            foreach (var bo in new[] { tab.braceA, tab.braceB })
            {
                if (bo < 0 || bo >= len) continue;
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(tv, new TextSegment { StartOffset = bo, Length = 1 }))
                    dc.DrawRectangle(Theme.BraceBack, null, r);
            }
            foreach (var err in tab.errors)
            {
                int s = Math.Min(err.Extent.StartOffset, len), e = Math.Min(Math.Max(err.Extent.EndOffset, s + 1), len);
                if (e <= s) { if (s == 0) continue; s--; e = s + 1; }
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(tv, new TextSegment { StartOffset = s, EndOffset = e }))
                {
                    var g = new StreamGeometry();
                    using (var c = g.Open())
                    {
                        double y = r.Bottom - 1, x = r.Left;
                        c.BeginFigure(new Point(x, y), false, false);
                        bool up = true;
                        while (x < r.Right) { x += 2; c.LineTo(new Point(x, up ? y - 2 : y), true, false); up = !up; }
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, Theme.ErrorPen, g);
                }
            }
        }
    }
}

/// <summary>Tab-Vervollständigung (Konsole und Skriptbereich): erster Tab holt die Liste, weitere Tabs blättern.</summary>
public sealed class TabCompleter
{
    readonly TextEditor ed;
    readonly Func<string, int, CommandCompletion?> complete;
    (int Index, int CurLen, List<string> Matches, int Pos)? st;
    bool cycling;
    public bool Enabled { get; set; } = true;
    public bool IsCycling => st != null;

    public TabCompleter(TextEditor ed, Func<string, int, CommandCompletion?> complete)
    {
        this.ed = ed;
        this.complete = complete;
        ed.Document.Changed += (_, _) => { if (!cycling) st = null; };
        ed.TextArea.Caret.PositionChanged += (_, _) => { if (!cycling) st = null; };
    }

    public void Reset() => st = null;

    /// <summary>Wird gestartet/geblättert. Rückgabe immer true (Tab gilt als verarbeitet).</summary>
    public bool Complete(bool back)
    {
        if (st != null) { Apply(back); return true; }
        if (busy) return true;
        var text = ed.Text; var caret = ed.CaretOffset;
        busy = true;
        Status?.Invoke("Vervollständigung wird ermittelt …");
        System.Threading.Tasks.Task.Run(() => { try { return complete(text, caret); } catch { return null; } }).ContinueWith(task => ed.Dispatcher.BeginInvoke(() =>
        {
            busy = false;
            var r = task.Result;
            if (ed.Text != text || ed.CaretOffset != caret) { Status?.Invoke(""); return; }
            if (r == null || r.CompletionMatches.Count == 0) { Status?.Invoke(r == null ? "Keine Vervollständigung (PowerShell ist beschäftigt oder Fehler – siehe %APPDATA%\\ISE7\\ise7.log)" : "Keine Treffer"); return; }
            Status?.Invoke("");
            var list = r.CompletionMatches.Select(m => m.CompletionText).ToList();
            st = (r.ReplacementIndex, r.ReplacementLength, list, back ? list.Count - 1 : 0);
            Apply(null);
        }));
        return true;
    }

    bool busy;
    public Action<string>? Status;

    void Apply(bool? back)
    {
        var s0 = st!.Value;
        if (back != null) s0.Pos = (s0.Pos + (back.Value ? -1 : 1) + s0.Matches.Count) % s0.Matches.Count;
        st = s0;
        var v = st.Value;
        var m = v.Matches[v.Pos];
        cycling = true;
        try
        {
            ed.Document.Replace(v.Index, Math.Min(v.CurLen, ed.Document.TextLength - v.Index), m);
            ed.CaretOffset = v.Index + m.Length;
            st = (v.Index, m.Length, v.Matches, v.Pos);
        }
        finally { cycling = false; }
    }
}
