using System;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>VBScript.RegExp</c> (#1895): a script that writes <c>New RegExp</c> or calls
/// <c>CreateObject("VBScript.RegExp")</c> gets classes of its own, written below in VBScript: the
/// expression, the collection of matches, a match and its groups. The expression translates its
/// pattern, when the program runs, from the syntax of VBScript (JScript 5.5's, ECMAScript 3) into the
/// canonical form of <c>RegexExec</c>, which .NET and ECMAScript read the same way: every character a
/// <c>\uHHHH</c> escape, every set of characters an explicit class, a letter under <c>IgnoreCase</c> the
/// class of its two cases, <c>$</c> the end of the subject or, under <c>MultiLine</c>, also the place
/// before a line break, <c>\b</c> and <c>\B</c> lookarounds over the word characters. <c>.</c> leaves out
/// the line feed and <c>\s</c> is <c>[ \f\n\r\t\v]</c>, as Microsoft's documentation describes them. A
/// pattern outside the syntax raises Microsoft's error where the expression is used: 5020 for a group
/// not closed, 5019 for a class not closed, 5018 for a quantifier with nothing to repeat, 5021 for a
/// range out of order, 5017 for the rest. A group inside a repetition keeps its capture of an earlier
/// repetition, as Microsoft's engine does.
/// </summary>
internal static class VBScriptRegExp {

  /// <summary>The ProgID that makes a regular expression.</summary>
  public const string ProgId = "VBScript.RegExp";

  /// <summary>The names the classes take unless the script already uses them: the expression's is the name <c>New</c> gives.</summary>
  private static readonly string[] _names = ["RegExp", "PlyMatchCollection", "PlyMatch", "PlySubMatches"];

  /// <summary>The classes, their names <c>{0}</c> to <c>{3}</c>.</summary>
  private const string Source = """
    Class {0}
      Public Pattern, Global, IgnoreCase, MultiLine
      Private src, pos, total, ic, ml, key, canon, quantifiable, setText

      Private Function Word()
        Word = "\u0030-\u0039\u0041-\u005A\u005F\u0061-\u007A"
      End Function

      Private Sub Class_Initialize()
        Pattern = ""
        Global = False
        IgnoreCase = False
        MultiLine = False
        key = "-"
      End Sub

      Private Function Canonical()
        Dim k
        ic = False
        ml = False
        If IgnoreCase Then ic = True
        If MultiLine Then ml = True
        k = CStr(Pattern)
        If ic Then k = "1" & k Else k = "0" & k
        If ml Then k = "1" & k Else k = "0" & k
        If k <> key Then
          canon = Translate(CStr(Pattern))
          key = k
        End If
        Canonical = canon
      End Function

      Private Function U(c)
        U = "\u" & Right("000" & Hex(c), 4)
      End Function

      Private Function Code(c)
        Code = (AscW(c) + 65536) Mod 65536
      End Function

      Private Function IsDigit(c)
        IsDigit = False
        If Len(c) = 1 Then
          If c >= "0" And c <= "9" Then IsDigit = True
        End If
      End Function

      Private Function HexValue(c)
        Dim h
        h = InStr(1, "0123456789abcdef", LCase(c), 0)
        HexValue = h - 1
      End Function

      Private Function Hexes(count)
        Dim i, v, d
        Hexes = -1
        If pos + count - 1 > Len(src) Then Exit Function
        v = 0
        For i = 0 To count - 1
          d = HexValue(Mid(src, pos + i, 1))
          If d < 0 Then Exit Function
          v = v * 16 + d
        Next
        pos = pos + count
        Hexes = v
      End Function

      Private Function Other(c)
        Dim t
        Other = -1
        If c < 128 Then
          If c >= 65 And c <= 90 Then Other = c + 32
          If c >= 97 And c <= 122 Then Other = c - 32
          Exit Function
        End If
        t = Code(UCase(ChrW(c)))
        If t = c Then t = Code(LCase(ChrW(c)))
        If t <> c And t >= 128 Then Other = t
      End Function

      Private Function Lit(c)
        Dim o
        o = -1
        If ic Then o = Other(c)
        If o < 0 Then
          Lit = U(c)
        Else
          Lit = "[" & U(c) & U(o) & "]"
        End If
      End Function

      Private Function Folded(lo, hi, a, b, shift)
        Folded = ""
        If lo <= b And hi >= a Then
          Dim l, h
          l = lo
          h = hi
          If l < a Then l = a
          If h > b Then h = b
          Folded = U(l + shift) & "-" & U(h + shift)
        End If
      End Function

      Private Function Span(lo, hi)
        Dim r, o
        If lo = hi Then r = U(lo) Else r = U(lo) & "-" & U(hi)
        If ic Then
          If lo = hi Then
            o = Other(lo)
            If o >= 0 Then r = r & U(o)
          Else
            r = r & Folded(lo, hi, 65, 90, 32) & Folded(lo, hi, 97, 122, -32)
            r = r & Folded(lo, hi, 192, 214, 32) & Folded(lo, hi, 216, 222, 32)
            r = r & Folded(lo, hi, 224, 246, -32) & Folded(lo, hi, 248, 254, -32)
          End If
        End If
        Span = r
      End Function

      Private Function Sets(c)
        Sets = ""
        If c = "d" Then Sets = "\u0030-\u0039"
        If c = "D" Then Sets = "\u0000-\u002F\u003A-\uFFFF"
        If c = "w" Then Sets = Word
        If c = "W" Then Sets = "\u0000-\u002F\u003A-\u0040\u005B-\u005E\u0060\u007B-\uFFFF"
        If c = "s" Then Sets = "\u0009-\u000D\u0020"
        If c = "S" Then Sets = "\u0000-\u0008\u000E-\u001F\u0021-\uFFFF"
      End Function

      Private Function Groups(p)
        Dim i, c, inClass
        Groups = 0
        inClass = False
        i = 1
        Do While i <= Len(p)
          c = Mid(p, i, 1)
          If c = "\" Then
            i = i + 1
          ElseIf inClass Then
            If c = "]" Then inClass = False
          ElseIf c = "[" Then
            inClass = True
          ElseIf c = "(" Then
            If Mid(p, i + 1, 1) <> "?" Then Groups = Groups + 1
          End If
          i = i + 1
        Loop
      End Function

      Private Function Translate(p)
        src = p
        pos = 1
        total = Groups(p)
        Translate = Disjunction()
        If pos <= Len(src) Then Err.Raise 5017
      End Function

      Private Function Peek()
        Peek = Mid(src, pos, 1)
      End Function

      Private Function Disjunction()
        Dim r
        r = Alternative()
        Do While Peek() = "|"
          pos = pos + 1
          r = r & "|" & Alternative()
        Loop
        Disjunction = r
      End Function

      Private Function Alternative()
        Dim r, c, atom, q
        r = ""
        Do While pos <= Len(src)
          c = Peek()
          If c = "|" Or c = ")" Then Exit Do
          atom = Term()
          q = ""
          c = Peek()
          If c = "*" Or c = "+" Or c = "?" Then
            q = c
            pos = pos + 1
          ElseIf c = "{" Then
            q = Braces()
          End If
          If q <> "" Then
            If Not quantifiable Then Err.Raise 5018
            If Peek() = "?" Then
              q = q & "?"
              pos = pos + 1
            End If
          End If
          r = r & atom & q
        Loop
        Alternative = r
      End Function

      Private Function Digits()
        Digits = ""
        Do While IsDigit(Peek())
          Digits = Digits & Peek()
          pos = pos + 1
        Loop
      End Function

      Private Function Braces()
        Dim at, low, high, comma
        at = pos
        Braces = ""
        pos = pos + 1
        low = Digits()
        comma = False
        high = ""
        If low <> "" And Peek() = "," Then
          comma = True
          pos = pos + 1
          high = Digits()
        End If
        If low = "" Or Peek() <> "}" Then
          pos = at
          Exit Function
        End If
        pos = pos + 1
        If high <> "" Then
          If CDbl(low) > CDbl(high) Then Err.Raise 5017
        End If
        If comma Then
          Braces = "{" & low & "," & high & "}"
        Else
          Braces = "{" & low & "}"
        End If
      End Function

      Private Function Term()
        Dim c, r, open, q
        c = Peek()
        pos = pos + 1
        quantifiable = True
        If c = "^" Then
          quantifiable = False
          If ml Then r = "(?:^|(?<=[\u000A\u000D]))" Else r = "^"
        ElseIf c = "$" Then
          quantifiable = False
          If ml Then r = "(?=[\u000A\u000D]|(?![\u0000-\uFFFF]))" Else r = "(?![\u0000-\uFFFF])"
        ElseIf c = "." Then
          r = "[^\u000A]"
        ElseIf c = "(" Then
          q = True
          open = "("
          If Mid(src, pos, 2) = "?:" Then
            open = "(?:"
          ElseIf Mid(src, pos, 2) = "?=" Then
            open = "(?="
            q = False
          ElseIf Mid(src, pos, 2) = "?!" Then
            open = "(?!"
            q = False
          ElseIf Peek() = "?" Then
            Err.Raise 5017
          End If
          pos = pos + Len(open) - 1
          r = open & Disjunction()
          If Peek() <> ")" Then Err.Raise 5020
          pos = pos + 1
          r = r & ")"
          quantifiable = q
        ElseIf c = "[" Then
          r = CharClass()
        ElseIf c = "\" Then
          r = Escape()
        ElseIf c = "*" Or c = "+" Or c = "?" Then
          Err.Raise 5018
        ElseIf c = "{" Then
          pos = pos - 1
          If Braces() <> "" Then Err.Raise 5018
          pos = pos + 1
          r = Lit(123)
        Else
          r = Lit(Code(c))
        End If
        Term = r
      End Function

      Private Function Octal()
        Dim v, d
        v = 0
        Do While pos <= Len(src)
          d = Peek()
          If d < "0" Or d > "7" Then Exit Do
          If v * 8 + CLng(d) > 255 Then Exit Do
          v = v * 8 + CLng(d)
          pos = pos + 1
        Loop
        Octal = v
      End Function

      Private Function Control()
        Dim c
        ' Microsoft's cscript takes the character after \c, whatever it is, Mod 32: \c1 is no "\c1" and
        ' \c\ swallows the backslash. At the end of the pattern \c matches no "\c" either; the NUL it is
        ' taken for here is a hypothesis.
        Control = 0
        c = Peek()
        If Len(c) = 1 Then
          pos = pos + 1
          Control = Code(c) Mod 32
        End If
      End Function

      Private Function Escaped(c)
        Dim v
        Escaped = -2
        If c = "f" Then Escaped = 12
        If c = "n" Then Escaped = 10
        If c = "r" Then Escaped = 13
        If c = "t" Then Escaped = 9
        If c = "v" Then Escaped = 11
        If c = "x" Then
          v = Hexes(2)
          If v < 0 Then v = 120
          Escaped = v
        End If
        If c = "u" Then
          v = Hexes(4)
          If v < 0 Then v = 117
          Escaped = v
        End If
        If c = "c" Then Escaped = Control()
      End Function

      Private Function Escape()
        Dim c, v, n
        If pos > Len(src) Then Err.Raise 5017
        c = Peek()
        pos = pos + 1
        If c = "b" Or c = "B" Then
          quantifiable = False
          If c = "b" Then
            Escape = "(?:(?<=[" & Word & "])(?![" & Word & "])|(?<![" & Word & "])(?=[" & Word & "]))"
          Else
            Escape = "(?:(?<=[" & Word & "])(?=[" & Word & "])|(?<![" & Word & "])(?![" & Word & "]))"
          End If
          Exit Function
        End If
        If Sets(c) <> "" Then
          Escape = "[" & Sets(c) & "]"
          Exit Function
        End If
        If IsDigit(c) Then
          pos = pos - 1
          n = Digits()
          If c <> "0" And CDbl(n) <= total Then
            If CDbl(n) > 9 Then Err.Raise 5017
            Escape = "\" & n
            Exit Function
          End If
          pos = pos - Len(n)
          If c = "8" Or c = "9" Then
            pos = pos + 1
            Escape = Lit(Code(c))
          Else
            Escape = Lit(Octal())
          End If
          Exit Function
        End If
        v = Escaped(c)
        If v = -2 Then v = Code(c)
        Escape = Lit(v)
      End Function

      Private Function ClassAtom()
        Dim c, v
        c = Peek()
        pos = pos + 1
        If c <> "\" Then
          ClassAtom = Code(c)
          Exit Function
        End If
        If pos > Len(src) Then Err.Raise 5017
        c = Peek()
        pos = pos + 1
        If Sets(c) <> "" Then
          setText = Sets(c)
          ClassAtom = -1
          Exit Function
        End If
        If c = "b" Then
          ClassAtom = 8
          Exit Function
        End If
        If IsDigit(c) Then
          pos = pos - 1
          If c = "8" Or c = "9" Then
            pos = pos + 1
            ClassAtom = Code(c)
          Else
            ClassAtom = Octal()
          End If
          Exit Function
        End If
        v = Escaped(c)
        If v = -2 Then v = Code(c)
        ClassAtom = v
      End Function

      Private Function CharClass()
        Dim negate, r, lo, hi
        negate = False
        If Peek() = "^" Then
          negate = True
          pos = pos + 1
        End If
        r = ""
        Do
          If pos > Len(src) Then Err.Raise 5019
          If Peek() = "]" Then Exit Do
          lo = ClassAtom()
          If lo >= 0 And Peek() = "-" And pos + 1 <= Len(src) And Mid(src, pos + 1, 1) <> "]" Then
            pos = pos + 1
            hi = ClassAtom()
            If hi < 0 Or hi < lo Then Err.Raise 5021
            r = r & Span(lo, hi)
          ElseIf lo >= 0 Then
            r = r & Span(lo, lo)
          Else
            r = r & setText
          End If
        Loop
        pos = pos + 1
        If r = "" Then
          If negate Then CharClass = "[\u0000-\uFFFF]" Else CharClass = "[^\u0000-\uFFFF]"
        ElseIf negate Then
          CharClass = "[^" & r & "]"
        Else
          CharClass = "[" & r & "]"
        End If
      End Function

      Public Function Test(s)
        Test = UBound(PlyIrRegexExec(s, Canonical(), 0)) >= 0
      End Function

      Public Function PlyExecute(s)
        Dim found, text, p, at, spans, m
        text = CStr(s)
        p = Canonical()
        Set found = New {1}
        at = 0
        Do
          spans = PlyIrRegexExec(text, p, at)
          If UBound(spans) < 0 Then Exit Do
          Set m = New {2}
          m.PlySet text, spans
          found.PlyAdd m
          If Not Global Then Exit Do
          If spans(1) = 0 Then at = spans(0) + 1 Else at = spans(0) + spans(1)
          If at > Len(text) Then Exit Do
        Loop
        Set PlyExecute = found
      End Function

      Private Function Group(text, spans, n)
        If spans(2 * n) < 0 Then
          Group = ""
        Else
          Group = Mid(text, spans(2 * n) + 1, spans(2 * n + 1))
        End If
      End Function

      Private Function Expand(text, spans, given)
        Dim i, c, d, e, n, width, out, count
        count = (UBound(spans) + 1) \ 2 - 1
        i = 1
        out = ""
        Do While i <= Len(given)
          c = Mid(given, i, 1)
          d = Mid(given, i + 1, 1)
          width = 1
          If c <> "$" Or d = "" Then
            out = out & c
          ElseIf d = "$" Then
            out = out & "$"
            width = 2
          ElseIf d = "&" Then
            out = out & Mid(text, spans(0) + 1, spans(1))
            width = 2
          ElseIf d = "`" Then
            out = out & Left(text, spans(0))
            width = 2
          ElseIf d = "'" Then
            out = out & Mid(text, spans(0) + spans(1) + 1)
            width = 2
          ElseIf IsDigit(d) Then
            n = -1
            e = Mid(given, i + 2, 1)
            If IsDigit(e) Then
              If CLng(d & e) >= 1 And CLng(d & e) <= count Then
                n = CLng(d & e)
                width = 3
              End If
            End If
            If n < 0 And CLng(d) >= 1 And CLng(d) <= count Then
              n = CLng(d)
              width = 2
            End If
            If n < 0 Then out = out & "$" Else out = out & Group(text, spans, n)
          Else
            out = out & "$"
          End If
          i = i + width
        Loop
        Expand = out
      End Function

      Public Function Replace(s, given)
        Dim text, p, at, spans, out, last, by
        text = CStr(s)
        by = CStr(given)
        p = Canonical()
        at = 0
        last = 0
        out = ""
        Do
          spans = PlyIrRegexExec(text, p, at)
          If UBound(spans) < 0 Then Exit Do
          out = out & Mid(text, last + 1, spans(0) - last) & Expand(text, spans, by)
          last = spans(0) + spans(1)
          If Not Global Then Exit Do
          If spans(1) = 0 Then at = last + 1 Else at = last
          If at > Len(text) Then Exit Do
        Loop
        Replace = out & Mid(text, last + 1)
      End Function
    End Class

    Class {1}
      Private items(), n

      Private Sub Class_Initialize()
        n = 0
        ReDim items(3)
      End Sub

      Public Sub PlyAdd(m)
        If n > UBound(items) Then ReDim Preserve items(2 * n + 1)
        Set items(n) = m
        n = n + 1
      End Sub

      Public Property Get Count()
        Count = n
      End Property

      Public Default Property Get Item(i)
        If i < 0 Or i >= n Then Err.Raise 5
        Set Item = items(i)
      End Property

      Public Function PlyItems()
        Dim r(), i
        ReDim r(n - 1)
        For i = 0 To n - 1
          Set r(i) = items(i)
        Next
        PlyItems = r
      End Function
    End Class

    Class {2}
      Private v, first, size, groups

      Public Sub PlySet(text, spans)
        first = spans(0)
        size = spans(1)
        v = Mid(text, first + 1, size)
        Set groups = New {3}
        groups.PlySet text, spans
      End Sub

      Public Default Property Get Value()
        Value = v
      End Property

      Public Property Get FirstIndex()
        FirstIndex = first
      End Property

      Public Property Get Length()
        Length = size
      End Property

      Public Property Get SubMatches()
        Set SubMatches = groups
      End Property
    End Class

    Class {3}
      Private items(), n

      Public Sub PlySet(text, spans)
        Dim i
        n = (UBound(spans) + 1) \ 2 - 1
        ReDim items(n)
        For i = 1 To n
          If spans(2 * i) >= 0 Then
            items(i - 1) = Mid(text, spans(2 * i) + 1, spans(2 * i + 1))
          Else
            items(i - 1) = Empty
          End If
        Next
      End Sub

      Public Property Get Count()
        Count = n
      End Property

      Public Default Property Get Item(i)
        If i < 0 Or i >= n Then Err.Raise 5
        Item = items(i)
      End Property

      Public Function PlyItems()
        Dim r(), i
        ReDim r(n - 1)
        For i = 0 To n - 1
          r(i) = items(i)
        Next
        PlyItems = r
      End Function
    End Class
    """;

  /// <summary>
  /// The module with the classes of the regular expression added where the script creates one, and
  /// their names; the module itself and <see langword="null"/> where it creates none. A script with a
  /// class of its own named <c>RegExp</c> keeps it for <c>New RegExp</c>.
  /// </summary>
  /// <param name="module">The script as a classic module.</param>
  /// <param name="fileName">The script's file, which diagnostics of the classes would name.</param>
  /// <returns>The module and the names of the classes, if any.</returns>
  public static (VbaModule Module, string[]? Classes) Added(VbaModule module, string fileName) {
    var own = module.Declarations.OfType<VbaClassDeclaration>().Any(type => string.Equals(type.Name, _names[0], StringComparison.OrdinalIgnoreCase));
    return VBScriptDictionary.AddedClasses(module, fileName, ProgId, _names, Source, own ? null : _names[0]);
  }

}
