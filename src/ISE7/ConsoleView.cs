// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;

namespace Ise7;

/// <summary>Konsolenbereich: farbige Ausgabe (AvalonEdit, schreibgeschützt) + Eingabezeile mit Verlauf und Tab-Vervollständigung.</summary>
public sealed class ConsoleView : DockPanel
{
    public TextEditor Output { get; }
    public TextEditor Input { get; }
    readonly PasswordBox password = new();
    readonly TextBlock promptText = new();
    readonly ConcurrentQueue<(string? Text, ConsoleColor? Fg, ConsoleColor? Bg)> pending = new();
    readonly TextSegmentCollection<ColorSegment> colors;
    readonly DispatcherTimer flush;
    readonly List<string> history = new();
    int historyPos;
    DockPanel? inputRow;
    Border? sep;
    public IReadOnlyList<string> History => history;
    volatile int columns = 120;
    bool secureMode;

    /// <summary>Enter in der Eingabe (Text).</summary>
    public event Action<string>? Submitted;
    /// <summary>Tab-Vervollständigung: (Text, Cursor) → Ergebnis der PowerShell-Vervollständigung.</summary>
    public Func<string, int, System.Management.Automation.CommandCompletion?>? CompleteFunc;
    public event Action? StopRequested;
    readonly TabCompleter tab;
    public Action<string>? TabStatus { set => tab.Status = value; }
    readonly TokenColorizer inputColors;
    readonly DispatcherTimer inputParse;

    public int Columns => columns;

    /// <summary>Nach dem Kopieren (Strg+C/Kontextmenü) Cursor an den Anfang der (ersten) kopierten Zeile setzen
    /// und dorthin scrollen – nicht am Zeilenende stehen bleiben. Die Markierung wird dabei aufgehoben.</summary>
    public static void CaretHomeAfterCopy(TextEditor ed)
    {
        DataObject.AddCopyingHandler(ed.TextArea, (_, e) =>
        {
            if (e.IsDragDrop) return;
            var ta = ed.TextArea;
            int start = ta.Selection.IsEmpty ? ta.Caret.Offset : ta.Selection.SurroundingSegment.Offset;
            ta.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                var line = ed.Document.GetLineByOffset(Math.Min(start, ed.Document.TextLength));
                ta.ClearSelection();
                ta.Caret.Offset = line.Offset;
                ed.ScrollToHorizontalOffset(0);
                ta.Caret.BringCaretToView();
            });
        });
    }

    public ConsoleView(Settings s) : this(s.FontFamily, s.ConsoleSize) { ApplySettings(s); }

    public ConsoleView(string fontFamily, double fontSize)
    {
        Background = Theme.ConsoleBack;
        var ff = new FontFamily(fontFamily);
        Output = new TextEditor
        {
            IsReadOnly = true, FontFamily = ff, FontSize = fontSize, Background = Theme.ConsoleBack, Foreground = Theme.ConsoleFore,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            Padding = new Thickness(4, 2, 0, 0), WordWrap = true,
        };
        Output.Options.EnableHyperlinks = true;
        Output.Options.EnableEmailHyperlinks = false;
        Output.TextArea.Caret.CaretBrush = Brushes.Transparent;
        CaretHomeAfterCopy(Output);
        Output.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x5A, 0x8C, 0xFF));
        Output.TextArea.SelectionForeground = Brushes.White;
        colors = new TextSegmentCollection<ColorSegment>(Output.Document);
        Output.TextArea.TextView.LineTransformers.Add(new Colorizer(colors));
        Output.SizeChanged += (_, _) => UpdateColumns();

        Input = new TextEditor
        {
            FontFamily = ff, FontSize = fontSize, Background = Theme.ConsoleBack, Foreground = Theme.ConsoleFore,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 140, MinHeight = 22, WordWrap = true,
        };
        Input.TextArea.Caret.CaretBrush = Brushes.White;
        Input.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x5A, 0x8C, 0xFF));
        Input.Options.ConvertTabsToSpaces = true;
        Input.Options.EnableHyperlinks = false;
        Input.PreviewKeyDown += InputKey;
        tab = new TabCompleter(Input, (t, c) => CompleteFunc?.Invoke(t, c));
        inputColors = new TokenColorizer(Input.Document, true);
        Input.TextArea.TextView.LineTransformers.Add(inputColors);
        inputParse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        inputParse.Tick += (_, _) =>
        {
            inputParse.Stop();
            inputColors.Update(System.Management.Automation.PSParser.Tokenize(Input.Text, out _), Input.Document.TextLength);
            Input.TextArea.TextView.Redraw();
        };
        Input.TextChanged += (_, _) => { inputParse.Stop(); inputParse.Start(); };

        password.Background = Theme.ConsoleBack;
        password.Foreground = Theme.ConsoleFore;
        password.CaretBrush = Brushes.White;
        password.BorderThickness = new Thickness(0);
        password.FontFamily = ff;
        password.FontSize = fontSize;
        password.Visibility = Visibility.Collapsed;
        password.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { var p = password.Password; password.Clear(); SetSecure(false); Submitted?.Invoke(p); e.Handled = true; }
            else if (e.Key == Key.Escape || (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)) { password.Clear(); SetSecure(false); StopRequested?.Invoke(); e.Handled = true; }
        };

        promptText.Foreground = Theme.ConsoleFore;
        promptText.FontFamily = ff;
        promptText.FontSize = fontSize;
        promptText.Margin = new Thickness(5, 2, 4, 0);
        promptText.VerticalAlignment = VerticalAlignment.Top;

        inputRow = new DockPanel { Background = Theme.ConsoleBack };
        sep = new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)) };
        DockPanel.SetDock(sep, Dock.Top);
        inputRow.Children.Add(sep);
        DockPanel.SetDock(promptText, Dock.Left);
        inputRow.Children.Add(promptText);
        var grid = new Grid();
        grid.Children.Add(Input);
        grid.Children.Add(password);
        inputRow.Children.Add(grid);
        DockPanel.SetDock(inputRow, Dock.Bottom);
        Children.Add(inputRow);
        Children.Add(Output);

        flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        flush.Tick += (_, _) => Flush();
        flush.Start();
        Output.TextArea.PreviewMouseDown += (_, _) => { };
    }

    public void SetFont(double size)
    {
        Output.FontSize = Input.FontSize = promptText.FontSize = password.FontSize = size;
        UpdateColumns();
    }

    /// <summary>Schrift, Farben aus den Optionen übernehmen.</summary>
    /// <summary>Bei neuer Ausgabe immer ans Ende springen.</summary>
    public bool AlwaysScroll { get; set; } = true;

    public void ApplySettings(Settings s)
    {
        Output.WordWrap = s.ConsoleWordWrap;
        Output.HorizontalScrollBarVisibility = s.ConsoleWordWrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        AlwaysScroll = s.ConsoleAutoScroll;
        var ff = new FontFamily(s.FontFamily);
        Output.FontFamily = Input.FontFamily = promptText.FontFamily = password.FontFamily = ff;
        Background = Output.Background = Input.Background = password.Background = Theme.ConsoleBack;
        if (inputRow != null) inputRow.Background = Theme.ConsoleBack;
        Output.Foreground = Input.Foreground = promptText.Foreground = password.Foreground = Theme.ConsoleFore;
        Input.TextArea.Caret.CaretBrush = password.CaretBrush = Theme.ConsoleFore;
        if (sep != null) sep.Background = Brushes.Transparent;
        SetFont(s.ConsoleSize);
        Output.TextArea.TextView.Redraw();
        Input.TextArea.TextView.Redraw();
    }

    /// <summary>Gesamter Konsolentext ($psISE.CurrentPowerShellTab.ConsolePane.Text).</summary>
    public string Text { get { Flush(); return Output.Text; } }

    void UpdateColumns()
    {
        var tf = new Typeface(Output.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, Output.FontSize, Brushes.White, 1.0);
        var w = Output.ActualWidth - 30;
        if (w > 0) columns = Math.Max(40, (int)(w / (ft.WidthIncludingTrailingWhitespace / 10)));
    }

    string promptValue = "PS> ";
    string? busyText;
    public void SetPrompt(string prompt) { promptValue = prompt.TrimEnd() + " "; if (busyText == null) promptText.Text = promptValue; }

    /// <summary>Während ein Befehl läuft: Laufanzeige statt Prompt (null = wieder Prompt).</summary>
    public void SetBusy(string? text)
    {
        if (text == busyText) return;
        busyText = text;
        promptText.Text = text ?? promptValue;
        promptText.Opacity = text == null ? 1 : 0.85;
        promptText.FontStyle = text == null ? FontStyles.Normal : FontStyles.Italic;
    }

    public void SetSecure(bool on)
    {
        secureMode = on;
        password.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Input.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) password.Focus(); else Input.Focus();
    }

    public void FocusInput() { if (secureMode) password.Focus(); else Input.TextArea.Focus(); }

    // ---------- Ausgabe ----------
    public void Write(string text, ConsoleColor? fg, ConsoleColor? bg) => pending.Enqueue((text, fg, bg));
    public void Clear() => pending.Enqueue((null, null, null));

    void Flush()
    {
        if (pending.IsEmpty) return;
        var doc = Output.Document;
        var atEnd = Output.VerticalOffset + Output.ViewportHeight >= Output.ExtentHeight - 4;
        doc.BeginUpdate();
        try
        {
            var sb = new StringBuilder();
            ConsoleColor? cf = null, cb = null;
            void Emit()
            {
                if (sb.Length == 0) return;
                var start = doc.TextLength;
                doc.Insert(start, sb.ToString());
                if (cf != null || cb != null)
                    colors.Add(new ColorSegment { StartOffset = start, Length = sb.Length, Fg = cf is { } f ? Theme.For(f) : null, Bg = cb is { } b ? Theme.For(b) : null });
                sb.Clear();
            }
            int n = 0;
            while (n++ < 5000 && pending.TryDequeue(out var it))
            {
                if (it.Text == null) { sb.Clear(); doc.Text = ""; colors.Clear(); continue; }
                if (it.Fg != cf || it.Bg != cb) { Emit(); cf = it.Fg; cb = it.Bg; }
                foreach (var ch in it.Text)
                {
                    if (ch == '\r') continue;
                    if (ch == '\b') { if (sb.Length > 0) sb.Length--; continue; }
                    if (ch == '\a') continue;
                    sb.Append(ch);
                }
            }
            Emit();
            if (doc.LineCount > 60000)
            {
                var cut = doc.GetLineByNumber(doc.LineCount - 50000).Offset;
                doc.Remove(0, cut);
            }
        }
        finally { doc.EndUpdate(); }
        // Während der Nutzer in der Ausgabe etwas markiert (z. B. eine Zeile kopieren will), nicht wegspringen
        bool holding = !Output.TextArea.Selection.IsEmpty || (Output.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed);
        if (!holding && (atEnd || AlwaysScroll)) { Output.ScrollToEnd(); Output.ScrollToHorizontalOffset(0); }
    }

    // ---------- Eingabe ----------
    void InputKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var caret = Input.CaretOffset;
        var doc = Input.Document;
        switch (e.Key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                var text = Input.Text;
                Input.Text = "";
                if (text.Trim().Length > 0 && (history.Count == 0 || history[^1] != text)) history.Add(text);
                historyPos = history.Count;
                Submitted?.Invoke(text);
                e.Handled = true;
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                Input.Document.Insert(caret, Environment.NewLine);
                e.Handled = true;
                break;
            case Key.Up when mods == ModifierKeys.None && doc.GetLineByOffset(caret).LineNumber == 1:
                if (history.Count > 0 && historyPos > 0) { historyPos--; SetInput(history[historyPos]); }
                e.Handled = true;
                break;
            case Key.Down when mods == ModifierKeys.None && doc.GetLineByOffset(caret).LineNumber == doc.LineCount:
                if (historyPos < history.Count - 1) { historyPos++; SetInput(history[historyPos]); }
                else { historyPos = history.Count; SetInput(""); }
                e.Handled = true;
                break;
            case Key.Escape:
                Input.Text = "";
                e.Handled = true;
                break;
            case Key.Tab when (mods is ModifierKeys.None or ModifierKeys.Shift) && !Completion.IsOpen:
                tab.Complete(mods == ModifierKeys.Shift);
                e.Handled = true;
                break;
            case Key.C when mods == ModifierKeys.Control && Input.SelectionLength == 0:
                StopRequested?.Invoke();
                e.Handled = true;
                break;
        }
    }

    void SetInput(string t) { Input.Text = t; Input.CaretOffset = t.Length; }

    // ---------- Farben ----------
    sealed class ColorSegment : TextSegment
    {
        public Brush? Fg, Bg;
    }

    sealed class Colorizer : DocumentColorizingTransformer
    {
        readonly TextSegmentCollection<ColorSegment> segs;
        public Colorizer(TextSegmentCollection<ColorSegment> s) => segs = s;
        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var s in segs.FindOverlappingSegments(line.Offset, line.Length))
            {
                int a = Math.Max(s.StartOffset, line.Offset), b = Math.Min(s.EndOffset, line.EndOffset);
                if (b <= a) continue;
                var fg = s.Fg; var bg = s.Bg;
                ChangeLinePart(a, b, el =>
                {
                    if (fg != null) el.TextRunProperties.SetForegroundBrush(fg);
                    if (bg != null) el.BackgroundBrush = bg;
                });
            }
        }
    }
}
