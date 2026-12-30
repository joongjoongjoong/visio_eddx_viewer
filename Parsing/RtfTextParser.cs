using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    internal static class RtfTextParser
    {
        private static readonly HashSet<string> RtfIgnoredDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "stylesheet", "info", "pict", "object", "header", "headerl", "headerr", "headerf",
            "footer", "footerl", "footerr", "footerf", "listtable", "listoverridetable",
            "revtbl", "rsidtbl", "generator", "xmlnstbl", "mmathPr", "latentstyles",
            "datastore", "themedata", "colorschememapping", "fldinst", "bkmkstart", "bkmkend",
            "xe", "tc", "rxe", "atnid", "atnauthor", "annotation", "footnote", "pnseclvl",
            "pntext", "listtext", "nonshppict", "shppict", "datafield", "objdata", "objclass",
            "filetbl", "pgdsctbl", "falt", "fname", "panose", "fontemb", "fontfile"
        };

        internal static EddxText ParseLegacyRtfText(XElement tEl, EddxTheme theme)
        {
            if (tEl == null)
                return null;

            string rtf = EddxParser.Attr(tEl, "Rtf");
            string fallbackField = EddxParser.ElemV(tEl, "TxtField");
            if (string.IsNullOrWhiteSpace(rtf) && string.IsNullOrWhiteSpace(fallbackField))
                return null;

            var tfEl = tEl.Element("TextFormat");
            string defFamily = EddxParser.ElemV(tfEl, "FontFamily") ?? theme?.DefaultFontFamily ?? "Arial";
            double defSize = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "FontHeight"), theme?.DefaultFontSize ?? 10.0);
            if (defSize <= 0)
                defSize = 10.0;
            string defColor = ThemeParser.ReadColor(tfEl?.Element("Color"), theme) ?? theme?.DefaultTextColor ?? "#ff000000";

            CharStyleFlags defStyleFlags = CharStyleFlags.None;
            if (EddxParser.ParseInt(EddxParser.ElemV(tfEl, "FontWeight"), 400) >= 600)
                defStyleFlags |= CharStyleFlags.Bold;
            if (EddxParser.ParseBool(EddxParser.ElemV(tfEl, "FontItalic"), false))
                defStyleFlags |= CharStyleFlags.Italic;
            if (EddxParser.ParseBool(EddxParser.ElemV(tfEl, "FontUnderline"), false))
                defStyleFlags |= CharStyleFlags.Underline;
            if (EddxParser.ParseBool(EddxParser.ElemV(tfEl, "FontStrikeout"), false))
                defStyleFlags |= CharStyleFlags.Strikethrough;

            string rawVAlign = EddxParser.ElemV(tfEl, "AlignVertical") ?? "Center";
            TextVAlignKind vAlignKind = rawVAlign.Equals("Top", StringComparison.OrdinalIgnoreCase)
                ? TextVAlignKind.Top
                : (rawVAlign.Equals("Bottom", StringComparison.OrdinalIgnoreCase) ? TextVAlignKind.Bottom : TextVAlignKind.Center);

            string rawHAlign = EddxParser.ElemV(tfEl, "AlignHorizontal") ?? "Center";
            ParaAlignKind defAlignKind = rawHAlign.Equals("Left", StringComparison.OrdinalIgnoreCase)
                ? ParaAlignKind.Left
                : (rawHAlign.Equals("Right", StringComparison.OrdinalIgnoreCase)
                    ? ParaAlignKind.Right
                    : (rawHAlign.Equals("Justify", StringComparison.OrdinalIgnoreCase) ? ParaAlignKind.Justify : ParaAlignKind.Center));

            // Legacy <TextFormat> StartIndent/RightIndent/SpaceBefore/SpaceAfter are stored in twips (1/15 px)
            double defIndLeft = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "StartIndent"), 0) / 15.0;
            double defIndRight = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "RightIndent"), 0) / 15.0;
            double defIndFirst = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "LeftOffset"), 0) / 15.0;
            double defSpaceBefore = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "SpaceBefore"), 0) / 15.0;
            double defSpaceAfter = EddxParser.ParseDouble(EddxParser.ElemV(tfEl, "SpaceAfter"), 0) / 15.0;

            var result = new EddxText
            {
                VAlignKind = vAlignKind,
                DefaultColor = defColor,
                MarginLeft = 2,
                MarginRight = 2,
                MarginTop = 2,
                MarginBottom = 2
            };

            if (string.IsNullOrWhiteSpace(rtf))
            {
                SeedDefaultStyles(result, defFamily, defSize, defColor, defStyleFlags, defAlignKind, defIndLeft, defIndRight, defIndFirst, defSpaceBefore, defSpaceAfter);
                var para = new EddxTextParagraph { ParaStyleIndex = 0, DefaultCharStyleIndex = 0 };
                para.Runs.Add(EddxTextRun.Create(0, fallbackField));
                result.Paragraphs.Add(para);
                return result;
            }

            // If Rtf does not look like RTF, treat as plain text and normalize line separators consistently (MAINT-03)
            string trimmedRtf = rtf.TrimStart();
            if (!trimmedRtf.StartsWith("{", StringComparison.Ordinal) ||
                trimmedRtf.IndexOf("\\rtf", StringComparison.OrdinalIgnoreCase) < 0)
            {
                SeedDefaultStyles(result, defFamily, defSize, defColor, defStyleFlags, defAlignKind, defIndLeft, defIndRight, defIndFirst, defSpaceBefore, defSpaceAfter);
                string crNormalized = rtf.Replace("\r\n", "\n").Replace('\r', '\n');
                foreach (string line in crNormalized.Split('\n'))
                {
                    var para = new EddxTextParagraph { ParaStyleIndex = 0, DefaultCharStyleIndex = 0 };
                    para.Runs.Add(EddxTextRun.Create(0, line));
                    result.Paragraphs.Add(para);
                }
                return result;
            }

            var defaults = new RtfDefaults(
                defFamily,
                defSize,
                defColor,
                defStyleFlags,
                defAlignKind,
                defIndLeft,
                defIndRight,
                defIndFirst,
                defSpaceBefore,
                defSpaceAfter);

            var interpreter = new RtfInterpreter(result, defaults);
            interpreter.Execute(rtf);

            return result.Paragraphs.Count > 0 ? result : null;
        }

        private static void SeedDefaultStyles(
            EddxText target,
            string defFamily,
            double defSize,
            string defColor,
            CharStyleFlags defStyleFlags,
            ParaAlignKind defAlignKind,
            double defIndLeft,
            double defIndRight,
            double defIndFirst,
            double defSpaceBefore,
            double defSpaceAfter)
        {
            target.CharStyles[0] = new EddxCharStyle
            {
                Index = 0,
                Family = defFamily,
                Size = defSize,
                Color = defColor,
                StyleFlags = defStyleFlags
            };
            target.ParaStyles[0] = new EddxParaStyle
            {
                Index = 0,
                AlignKind = defAlignKind,
                SpLine = 100.0,
                IndLeft = defIndLeft,
                IndRight = defIndRight,
                IndFirst = defIndFirst,
                SpaceBefore = defSpaceBefore,
                SpaceAfter = defSpaceAfter
            };
        }

        private readonly struct RtfDefaults
        {
            public readonly string Family;
            public readonly double Size;
            public readonly string Color;
            public readonly CharStyleFlags StyleFlags;
            public readonly ParaAlignKind AlignKind;
            public readonly double IndLeft;
            public readonly double IndRight;
            public readonly double IndFirst;
            public readonly double SpaceBefore;
            public readonly double SpaceAfter;

            public RtfDefaults(
                string family,
                double size,
                string color,
                CharStyleFlags styleFlags,
                ParaAlignKind alignKind,
                double indLeft,
                double indRight,
                double indFirst,
                double spaceBefore,
                double spaceAfter)
            {
                Family = family;
                Size = size;
                Color = color;
                StyleFlags = styleFlags;
                AlignKind = alignKind;
                IndLeft = indLeft;
                IndRight = indRight;
                IndFirst = indFirst;
                SpaceBefore = spaceBefore;
                SpaceAfter = spaceAfter;
            }
        }

        private sealed class RtfState
        {
            public bool Bold;
            public bool Italic;
            public bool Underline;
            public bool Strike;
            public CharPosKind Pos;
            public int FontIndex;
            public double FontSizePt;
            public int ColorIndex;
            public int BgColorIndex;
            public ParaAlignKind AlignKind;
            public double IndLeft;
            public double IndRight;
            public double IndFirst;
            public double SpaceBefore;
            public double SpaceAfter;
            public int SlRaw;
            public int SlMult;
            public int UcSkip = 1;
            public bool SkipGroup;
            public bool InFontTbl;
            public bool InColorTbl;

            public RtfState Clone() => (RtfState)MemberwiseClone();
        }

        private sealed class RtfInterpreter
        {
            private readonly EddxText _result;
            private readonly RtfDefaults _defaults;
            private readonly Dictionary<int, string> _fontTable = new Dictionary<int, string>();
            private readonly Dictionary<int, int> _fontCharsets = new Dictionary<int, int>();
            private readonly List<string> _colorTable = new List<string>();
            private readonly Dictionary<string, int> _charStyleMap = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _paraStyleMap = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Stack<RtfState> _stack = new Stack<RtfState>();
            private readonly StringBuilder _curFontName = new StringBuilder();
            private readonly StringBuilder _currentRunBuf = new StringBuilder();
            private readonly List<byte> _hexByteBuf = new List<byte>();

            private RtfState _state;
            private int _defaultFontIdx;
            private int _docCodePage = 1252;
            private int _curFontEntryIdx = -1;
            private int _curFontCharset = -1;
            private int _curR = -1;
            private int _curG = -1;
            private int _curB = -1;
            private EddxTextParagraph _currentPara;
            private int _currentRunStyleIdx = -1;
            private bool _paraHasExplicitContent;
            private int _skipFallbackChars;

            public RtfInterpreter(EddxText result, RtfDefaults defaults)
            {
                _result = result;
                _defaults = defaults;
                _state = new RtfState
                {
                    Bold = (defaults.StyleFlags & CharStyleFlags.Bold) != 0,
                    Italic = (defaults.StyleFlags & CharStyleFlags.Italic) != 0,
                    Underline = (defaults.StyleFlags & CharStyleFlags.Underline) != 0,
                    Strike = (defaults.StyleFlags & CharStyleFlags.Strikethrough) != 0,
                    FontSizePt = defaults.Size,
                    AlignKind = defaults.AlignKind,
                    IndLeft = defaults.IndLeft,
                    IndRight = defaults.IndRight,
                    IndFirst = defaults.IndFirst,
                    SpaceBefore = defaults.SpaceBefore,
                    SpaceAfter = defaults.SpaceAfter
                };
            }

            public void Execute(string rtf)
            {
                int len = rtf.Length;
                int i = 0;
                while (i < len)
                {
                    char c = rtf[i];
                    if (c == '{')
                    {
                        HandleOpenBrace();
                        i++;
                    }
                    else if (c == '}')
                    {
                        HandleCloseBrace();
                        i++;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        i++;
                    }
                    else if (c == '\\')
                    {
                        i++;
                        if (i >= len)
                            break;
                        HandleBackslash(rtf, ref i);
                    }
                    else
                    {
                        HandlePlainTextSpan(rtf, ref i);
                    }
                }

                if (_paraHasExplicitContent || _currentRunBuf.Length > 0 || _hexByteBuf.Count > 0)
                {
                    FinishParagraph(fromPar: false);
                }
            }

            private void HandleOpenBrace()
            {
                FlushHexBytes();
                _skipFallbackChars = 0;
                _stack.Push(_state);
                _state = _state.Clone();
                if (_state.InFontTbl)
                {
                    _curFontEntryIdx = -1;
                    _curFontCharset = -1;
                    _curFontName.Clear();
                }
            }

            private void HandleCloseBrace()
            {
                FlushHexBytes();
                _skipFallbackChars = 0;
                if (_state.InFontTbl && _curFontEntryIdx >= 0 && _curFontName.Length > 0)
                {
                    string fn = _curFontName.ToString().Trim().TrimEnd(';').Trim();
                    if (!string.IsNullOrEmpty(fn))
                        _fontTable[_curFontEntryIdx] = fn;
                    if (_curFontCharset >= 0)
                        _fontCharsets[_curFontEntryIdx] = _curFontCharset;
                    _curFontEntryIdx = -1;
                    _curFontCharset = -1;
                    _curFontName.Clear();
                }

                if (_stack.Count > 0)
                    _state = _stack.Pop();
            }

            private void HandlePlainTextSpan(string rtf, ref int i)
            {
                int len = rtf.Length;
                FlushHexBytes();
                if (_skipFallbackChars > 0)
                {
                    _skipFallbackChars--;
                    i++;
                    return;
                }

                int textStart = i;
                while (i < len)
                {
                    char tc = rtf[i];
                    if (tc == '\\' || tc == '{' || tc == '}' || tc == '\r' || tc == '\n')
                        break;
                    i++;
                }

                if (i > textStart)
                {
                    AppendDecodedText(rtf.Substring(textStart, i - textStart));
                }
            }

            private void HandleBackslash(string rtf, ref int i)
            {
                int len = rtf.Length;
                char next = rtf[i];

                // Hex byte escape \'xx
                if (next == '\'')
                {
                    if (i + 2 < len &&
                        int.TryParse(rtf.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int byteVal))
                    {
                        i += 3;
                        if (_skipFallbackChars > 0)
                        {
                            _skipFallbackChars--;
                        }
                        else if (!_state.SkipGroup)
                        {
                            _hexByteBuf.Add((byte)byteVal);
                        }
                        return;
                    }

                    i++;
                    return;
                }

                FlushHexBytes();

                // Ignorable destination marker \*
                if (next == '*')
                {
                    _state.SkipGroup = true;
                    i++;
                    return;
                }

                // Control symbols
                if (!char.IsLetter(next))
                {
                    i++;
                    HandleControlSymbol(next);
                    return;
                }

                // Control word: [a-zA-Z]+ followed by optional signed integer, followed by optional single space
                int wordStart = i;
                while (i < len && char.IsLetter(rtf[i]))
                    i++;
                string word = rtf.Substring(wordStart, i - wordStart);

                bool hasParam = false;
                int param = 0;
                if (i < len && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                {
                    int numStart = i;
                    if (rtf[i] == '-')
                        i++;
                    while (i < len && char.IsDigit(rtf[i]))
                        i++;
                    hasParam = int.TryParse(rtf.Substring(numStart, i - numStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out param);
                }

                if (i < len && rtf[i] == ' ')
                    i++;

                HandleControlWord(word, hasParam, param);
            }

            private void HandleControlSymbol(char next)
            {
                if (next == '\\' || next == '{' || next == '}')
                {
                    if (_skipFallbackChars > 0)
                        _skipFallbackChars--;
                    else
                        AppendDecodedText(next.ToString());
                }
                else if (next == '~')
                {
                    if (_skipFallbackChars > 0)
                        _skipFallbackChars--;
                    else
                        AppendDecodedText("\u00A0");
                }
                else if (next == '_')
                {
                    if (_skipFallbackChars > 0)
                        _skipFallbackChars--;
                    else
                        AppendDecodedText("-");
                }
                else if ((next == '\r' || next == '\n') && !_state.SkipGroup && !_state.InFontTbl && !_state.InColorTbl)
                {
                    FinishParagraph(fromPar: true);
                }
            }

            private void HandleControlWord(string word, bool hasParam, int param)
            {
                if (string.Equals(word, "fonttbl", StringComparison.Ordinal))
                {
                    _state.InFontTbl = true;
                    return;
                }

                if (string.Equals(word, "colortbl", StringComparison.Ordinal))
                {
                    _state.InColorTbl = true;
                    _curR = _curG = _curB = -1;
                    return;
                }

                if (RtfIgnoredDestinations.Contains(word))
                {
                    _state.SkipGroup = true;
                    return;
                }

                if (_state.InFontTbl)
                {
                    if (string.Equals(word, "f", StringComparison.Ordinal) && hasParam)
                        _curFontEntryIdx = param;
                    else if (string.Equals(word, "fcharset", StringComparison.Ordinal) && hasParam)
                        _curFontCharset = param;
                    return;
                }

                if (_state.InColorTbl)
                {
                    if (string.Equals(word, "red", StringComparison.Ordinal) && hasParam)
                        _curR = param;
                    else if (string.Equals(word, "green", StringComparison.Ordinal) && hasParam)
                        _curG = param;
                    else if (string.Equals(word, "blue", StringComparison.Ordinal) && hasParam)
                        _curB = param;
                    return;
                }

                if (_state.SkipGroup)
                    return;

                DispatchDocumentControlWord(word, hasParam, param);
            }

            private void DispatchDocumentControlWord(string word, bool hasParam, int param)
            {
                switch (word)
                {
                    case "ansicpg":
                        if (hasParam && param > 0)
                            _docCodePage = param;
                        break;
                    case "deff":
                        if (hasParam)
                            _defaultFontIdx = param;
                        break;
                    case "uc":
                        _state.UcSkip = hasParam ? Math.Max(0, param) : 1;
                        break;
                    case "u":
                        if (hasParam)
                        {
                            int codeUnit = param < 0 ? param + 65536 : param;
                            if (codeUnit >= 0 && codeUnit <= 0xFFFF)
                                AppendDecodedText(((char)codeUnit).ToString());
                            _skipFallbackChars = _state.UcSkip;
                        }
                        break;
                    case "par":
                        _skipFallbackChars = 0;
                        FinishParagraph(fromPar: true);
                        break;
                    case "line":
                        _skipFallbackChars = 0;
                        AppendDecodedText("\n");
                        break;
                    case "tab":
                        _skipFallbackChars = 0;
                        AppendDecodedText("\t");
                        break;
                    case "emdash":
                        AppendDecodedText("\u2014");
                        break;
                    case "endash":
                        AppendDecodedText("\u2013");
                        break;
                    case "lquote":
                        AppendDecodedText("\u2018");
                        break;
                    case "rquote":
                        AppendDecodedText("\u2019");
                        break;
                    case "ldblquote":
                        AppendDecodedText("\u201C");
                        break;
                    case "rdblquote":
                        AppendDecodedText("\u201D");
                        break;
                    case "bullet":
                        AppendDecodedText("\u2022");
                        break;
                    default:
                        ApplyStyleControlWord(word, hasParam, param);
                        break;
                }
            }

            private void ApplyStyleControlWord(string word, bool hasParam, int param)
            {
                switch (word)
                {
                    case "pard":
                        _state.AlignKind = _defaults.AlignKind;
                        _state.IndLeft = 0;
                        _state.IndRight = 0;
                        _state.IndFirst = 0;
                        _state.SpaceBefore = 0;
                        _state.SpaceAfter = 0;
                        _state.SlRaw = 0;
                        _state.SlMult = 0;
                        break;
                    case "plain":
                        _state.Bold = false;
                        _state.Italic = false;
                        _state.Underline = false;
                        _state.Strike = false;
                        _state.Pos = CharPosKind.Normal;
                        _state.FontIndex = _defaultFontIdx;
                        _state.FontSizePt = _defaults.Size;
                        _state.ColorIndex = 0;
                        _state.BgColorIndex = 0;
                        break;
                    case "super":
                        _state.Pos = CharPosKind.Superscript;
                        break;
                    case "sub":
                        _state.Pos = CharPosKind.Subscript;
                        break;
                    case "nosupersub":
                        _state.Pos = CharPosKind.Normal;
                        break;
                    case "b":
                        _state.Bold = !hasParam || param != 0;
                        break;
                    case "i":
                        _state.Italic = !hasParam || param != 0;
                        break;
                    case "ul":
                    case "uld":
                    case "uldb":
                    case "ulw":
                        _state.Underline = !hasParam || param != 0;
                        break;
                    case "ulnone":
                        _state.Underline = false;
                        break;
                    case "strike":
                    case "striked":
                        _state.Strike = !hasParam || param != 0;
                        break;
                    case "fs":
                        if (hasParam && param > 0)
                            _state.FontSizePt = param / 2.0;
                        break;
                    case "f":
                        if (hasParam)
                            _state.FontIndex = param;
                        break;
                    case "cf":
                        _state.ColorIndex = hasParam ? param : 0;
                        break;
                    case "cb":
                    case "highlight":
                    case "chcbpat":
                        _state.BgColorIndex = hasParam ? param : 0;
                        break;
                    case "ql":
                        _state.AlignKind = ParaAlignKind.Left;
                        break;
                    case "qr":
                        _state.AlignKind = ParaAlignKind.Right;
                        break;
                    case "qc":
                        _state.AlignKind = ParaAlignKind.Center;
                        break;
                    case "qj":
                        _state.AlignKind = ParaAlignKind.Justify;
                        break;
                    case "li":
                        _state.IndLeft = hasParam ? Math.Max(0.0, param / 15.0) : 0;
                        break;
                    case "ri":
                        _state.IndRight = hasParam ? Math.Max(0.0, param / 15.0) : 0;
                        break;
                    case "fi":
                        _state.IndFirst = hasParam ? param / 15.0 : 0;
                        break;
                    case "sb":
                        _state.SpaceBefore = hasParam ? Math.Max(0.0, param / 15.0) : 0;
                        break;
                    case "sa":
                        _state.SpaceAfter = hasParam ? Math.Max(0.0, param / 15.0) : 0;
                        break;
                    case "sl":
                        _state.SlRaw = hasParam ? param : 0;
                        break;
                    case "slmult":
                        _state.SlMult = hasParam ? param : 0;
                        break;
                }
            }

            private void AppendDecodedText(string s)
            {
                if (string.IsNullOrEmpty(s))
                    return;

                if (_state.InFontTbl)
                {
                    AppendFontTableText(s);
                    return;
                }

                if (_state.InColorTbl)
                {
                    AppendColorTableText(s);
                    return;
                }

                if (_state.SkipGroup)
                    return;

                string normalized = EddxTextRun.NormalizeText(s);
                int csIdx = GetOrAddCharStyle(_state);
                if (_currentPara == null)
                {
                    _currentPara = new EddxTextParagraph
                    {
                        ParaStyleIndex = GetOrAddParaStyle(_state),
                        DefaultCharStyleIndex = csIdx
                    };
                }
                else
                {
                    _currentPara.ParaStyleIndex = GetOrAddParaStyle(_state);
                }

                if (_currentRunStyleIdx != csIdx && _currentRunBuf.Length > 0)
                {
                    _currentPara.Runs.Add(EddxTextRun.Create(_currentRunStyleIdx, _currentRunBuf.ToString()));
                    _currentRunBuf.Clear();
                }

                _currentRunStyleIdx = csIdx;
                _currentRunBuf.Append(normalized);
                _paraHasExplicitContent = true;
            }

            private void AppendFontTableText(string s)
            {
                for (int idx = 0; idx < s.Length; idx++)
                {
                    char ch = s[idx];
                    if (ch == ';')
                    {
                        if (_curFontEntryIdx >= 0)
                        {
                            string fn = _curFontName.ToString().Trim();
                            if (!string.IsNullOrEmpty(fn))
                                _fontTable[_curFontEntryIdx] = fn;
                            if (_curFontCharset >= 0)
                                _fontCharsets[_curFontEntryIdx] = _curFontCharset;
                        }
                        _curFontEntryIdx = -1;
                        _curFontCharset = -1;
                        _curFontName.Clear();
                    }
                    else
                    {
                        _curFontName.Append(ch);
                    }
                }
            }

            private void AppendColorTableText(string s)
            {
                for (int idx = 0; idx < s.Length; idx++)
                {
                    if (s[idx] != ';')
                        continue;

                    if (_curR >= 0 || _curG >= 0 || _curB >= 0)
                    {
                        int r = Math.Max(0, Math.Min(255, _curR < 0 ? 0 : _curR));
                        int g = Math.Max(0, Math.Min(255, _curG < 0 ? 0 : _curG));
                        int b = Math.Max(0, Math.Min(255, _curB < 0 ? 0 : _curB));
                        _colorTable.Add(string.Format(CultureInfo.InvariantCulture, "#FF{0:X2}{1:X2}{2:X2}", r, g, b));
                    }
                    else
                    {
                        _colorTable.Add(null);
                    }
                    _curR = _curG = _curB = -1;
                }
            }

            private void FlushHexBytes()
            {
                if (_hexByteBuf.Count == 0)
                    return;

                byte[] bytes = _hexByteBuf.ToArray();
                _hexByteBuf.Clear();

                if (_state.SkipGroup)
                    return;

                Encoding enc = GetSafeEncoding(GetActiveCodePage());
                string decoded = enc.GetString(bytes);
                AppendDecodedText(decoded);
            }

            private void FlushCurrentRun()
            {
                FlushHexBytes();
                if (_currentPara != null && _currentRunBuf.Length > 0)
                {
                    int styleIdx = _currentRunStyleIdx >= 0 ? _currentRunStyleIdx : _currentPara.DefaultCharStyleIndex;
                    _currentPara.Runs.Add(EddxTextRun.Create(styleIdx, _currentRunBuf.ToString()));
                    _currentRunBuf.Clear();
                }
            }

            private void FinishParagraph(bool fromPar)
            {
                FlushCurrentRun();
                if (_currentPara != null)
                {
                    _result.Paragraphs.Add(_currentPara);
                    _currentPara = null;
                    _currentRunStyleIdx = -1;
                    _paraHasExplicitContent = false;
                }
                else if (fromPar && _result.Paragraphs.Count > 0)
                {
                    int csIdx = GetOrAddCharStyle(_state);
                    var emptyPara = new EddxTextParagraph
                    {
                        ParaStyleIndex = GetOrAddParaStyle(_state),
                        DefaultCharStyleIndex = csIdx
                    };
                    emptyPara.Runs.Add(EddxTextRun.Create(csIdx, string.Empty));
                    _result.Paragraphs.Add(emptyPara);
                }
            }

            private int GetOrAddCharStyle(RtfState st)
            {
                string family = _fontTable.TryGetValue(st.FontIndex, out var fn) && !string.IsNullOrWhiteSpace(fn)
                    ? fn
                    : _defaults.Family;
                double size = st.FontSizePt > 0 ? st.FontSizePt : _defaults.Size;
                string color = (st.ColorIndex >= 0 && st.ColorIndex < _colorTable.Count && !string.IsNullOrEmpty(_colorTable[st.ColorIndex]))
                    ? _colorTable[st.ColorIndex]
                    : _defaults.Color;
                string bkColor = (st.BgColorIndex > 0 && st.BgColorIndex < _colorTable.Count && !string.IsNullOrEmpty(_colorTable[st.BgColorIndex]))
                    ? _colorTable[st.BgColorIndex]
                    : null;

                CharStyleFlags flags = CharStyleFlags.None;
                if (st.Bold) flags |= CharStyleFlags.Bold;
                if (st.Italic) flags |= CharStyleFlags.Italic;
                if (st.Underline) flags |= CharStyleFlags.Underline;
                if (st.Strike) flags |= CharStyleFlags.Strikethrough;

                string key = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1:F2}|{2}|{3}|{4}|{5}",
                    family ?? string.Empty,
                    size,
                    color ?? string.Empty,
                    (int)flags,
                    (int)st.Pos,
                    bkColor ?? string.Empty);

                if (!_charStyleMap.TryGetValue(key, out int ix))
                {
                    ix = _result.CharStyles.Count;
                    _charStyleMap[key] = ix;
                    _result.CharStyles[ix] = new EddxCharStyle
                    {
                        Index = ix,
                        Family = family,
                        Size = size,
                        Color = color,
                        StyleFlags = flags,
                        PosKind = st.Pos,
                        BkColor = bkColor
                    };
                }

                return ix;
            }

            private int GetOrAddParaStyle(RtfState st)
            {
                double spLine = 100.0;
                if (st.SlRaw != 0)
                {
                    if (st.SlMult == 1 && st.SlRaw > 0)
                        spLine = Math.Max(50.0, st.SlRaw * 100.0 / 240.0);
                    else if (st.SlRaw < 0)
                        spLine = -Math.Abs(st.SlRaw) / 20.0;
                }

                int qtAlign = EddxParaStyle.ParaAlignKindToQtAlign(st.AlignKind);
                string key = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1:F2}|{2:F2}|{3:F2}|{4:F2}|{5:F2}|{6:F2}",
                    qtAlign,
                    spLine,
                    st.IndLeft,
                    st.IndRight,
                    st.IndFirst,
                    st.SpaceBefore,
                    st.SpaceAfter);

                if (!_paraStyleMap.TryGetValue(key, out int ix))
                {
                    ix = _result.ParaStyles.Count;
                    _paraStyleMap[key] = ix;
                    _result.ParaStyles[ix] = new EddxParaStyle
                    {
                        Index = ix,
                        AlignKind = st.AlignKind,
                        SpLine = spLine,
                        IndLeft = st.IndLeft,
                        IndRight = st.IndRight,
                        IndFirst = st.IndFirst,
                        SpaceBefore = st.SpaceBefore,
                        SpaceAfter = st.SpaceAfter
                    };
                }

                return ix;
            }

            private int GetActiveCodePage()
            {
                if (_state.InFontTbl && _curFontCharset >= 0)
                    return CharsetToCodePage(_curFontCharset, _docCodePage);
                if (!_state.InFontTbl && _fontCharsets.TryGetValue(_state.FontIndex, out int cs))
                    return CharsetToCodePage(cs, _docCodePage);
                return _docCodePage;
            }
        }

        private static int CharsetToCodePage(int charset, int fallback)
        {
            switch (charset)
            {
                case 0: return 1252;
                case 128: return 932;
                case 129: return 949;
                case 130: return 1361;
                case 134: return 936;
                case 136: return 950;
                case 161: return 1253;
                case 162: return 1254;
                case 163: return 1258;
                case 177: return 1255;
                case 178: return 1256;
                case 186: return 1257;
                case 204: return 1251;
                case 222: return 874;
                case 238: return 1250;
                default: return fallback;
            }
        }

        private static Encoding GetSafeEncoding(int codePage)
        {
            try
            {
                return Encoding.GetEncoding(codePage);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
            {
                AppLogger.LogWarning(
                    "RtfTextParser.GetSafeEncoding",
                    "Unsupported RTF code page " + codePage.ToString(CultureInfo.InvariantCulture) + ", falling back to 1252/UTF-8.");
                try
                {
                    return Encoding.GetEncoding(1252);
                }
                catch (Exception fallbackEx) when (fallbackEx is ArgumentException || fallbackEx is NotSupportedException)
                {
                    return Encoding.UTF8;
                }
            }
        }
    }
}
