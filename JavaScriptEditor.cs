using System.Text.RegularExpressions;
using ScintillaNET;

namespace WhatsBrowser;

internal sealed class JavaScriptEditor : Scintilla
{
    private const string Keywords = "async await break case catch class const continue debugger default delete do else export extends false finally for function if import in instanceof let new null of return static super switch this throw true try typeof undefined var void while with yield";
    private const string Globals = "Array Boolean Date Error Infinity JSON Math NaN Number Object RegExp Set Map String console fields flow input menu message Message munu options parseFloat parseInt send setvar sleep variables";
    private static readonly string[] TopLevel = (Keywords + " " + Globals).Split(' ');
    private static readonly Regex Declarations = new(@"\b(?:const|let|var|function)\s+([a-zA-Z_$][\w$]*)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Dictionary<string, string[]> Members = new(StringComparer.Ordinal)
    {
        ["console"] = ["error", "info", "log", "warn"],
        ["Message"] = ["includes", "length", "match", "normalize", "replace", "slice", "split", "startsWith", "toLowerCase", "trim"],
        ["options"] = ["at", "filter", "find", "forEach", "length", "map", "some"],
        ["Object"] = ["entries", "fromEntries", "keys", "values"],
        ["JSON"] = ["parse", "stringify"],
    };

    internal JavaScriptEditor(string source)
    {
        Dock = DockStyle.Fill;
        AccessibleName = "Código JavaScript";
        StyleResetDefault();
        Styles[Style.Default].Font = "Consolas";
        Styles[Style.Default].Size = 11;
        Styles[Style.Default].ForeColor = Ui.Ink;
        Styles[Style.Default].BackColor = Color.FromArgb(252, 253, 252);
        StyleClearAll();
        LexerName = "cpp";
        SetProperty("lexer.cpp.backquoted.strings", "1");
        SetKeywords(0, Keywords);
        SetKeywords(1, Globals);
        ColorTokens(Color.FromArgb(101, 53, 159), Style.Cpp.Word);
        ColorTokens(Color.FromArgb(0, 99, 136), Style.Cpp.Word2);
        ColorTokens(Color.FromArgb(157, 62, 35), Style.Cpp.String, Style.Cpp.Character, Style.Cpp.StringEol,
            Style.Cpp.Verbatim, Style.Cpp.StringRaw);
        ColorTokens(Color.FromArgb(46, 105, 72), Style.Cpp.Comment, Style.Cpp.CommentLine,
            Style.Cpp.CommentDoc, Style.Cpp.CommentLineDoc);
        ColorTokens(Color.FromArgb(161, 75, 4), Style.Cpp.Number);
        ColorTokens(Color.FromArgb(133, 52, 99), Style.Cpp.Regex);
        Styles[Style.LineNumber].BackColor = Color.FromArgb(237, 245, 240);
        Styles[Style.LineNumber].ForeColor = Ui.Muted;
        Margins[0].Type = MarginType.Number;
        Margins[0].Width = 48;
        Margins[1].Width = 0;
        CaretLineBackColor = Color.FromArgb(237, 247, 242);
        TabWidth = 2;
        IndentWidth = 2;
        UseTabs = false;
        ScrollWidth = 1;
        ScrollWidthTracking = true;
        EolMode = Eol.Lf;
        AutoCMaxHeight = 9;
        AutoCChooseSingle = false;
        AutoCDropRestOfWord = true;
        AutoCIgnoreCase = true;
        AutoCSeparator = ' ';
        Text = source.ReplaceLineEndings("\n");
        EmptyUndoBuffer();
        CharAdded += (_, args) =>
        {
            if (char.IsLetterOrDigit((char)args.Char) || args.Char is '_' or '$' or '.')
                Suggest(explicitRequest: false);
        };
    }

    private void ColorTokens(Color color, params int[] styles)
    {
        foreach (var style in styles) Styles[style].ForeColor = color;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Space))
        {
            Suggest(explicitRequest: true);
            return true;
        }
        if (keyData == Keys.Escape && AutoCActive)
        {
            AutoCCancel();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal void Suggest(bool explicitRequest)
    {
        var caret = CurrentPosition;
        var start = WordStartPosition(caret, onlyWordCharacters: true);
        if (caret > 0 && GetStyleAt(caret - 1) is Style.Cpp.Comment or Style.Cpp.CommentLine or Style.Cpp.CommentDoc or
            Style.Cpp.CommentLineDoc or Style.Cpp.String or Style.Cpp.Character or Style.Cpp.StringEol or Style.Cpp.StringRaw) return;

        IEnumerable<string> names;
        if (start > 0 && GetCharAt(start - 1) == '.')
        {
            var receiverStart = WordStartPosition(start - 1, onlyWordCharacters: true);
            var receiver = GetTextRange(receiverStart, start - 1 - receiverStart);
            if (!Members.TryGetValue(receiver, out var entries)) return;
            names = entries;
        }
        else
        {
            if (!explicitRequest && caret - start < 2) return;
            names = TopLevel.Concat(Declarations.Matches(Text).Select(item => item.Groups[1].Value));
        }

        var prefix = GetTextRange(start, caret - start);
        var matches = names.Distinct(StringComparer.Ordinal)
            .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name != prefix)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (matches.Length == 0) AutoCCancel();
        else AutoCShow(prefix.Length, string.Join(' ', matches));
    }
}
