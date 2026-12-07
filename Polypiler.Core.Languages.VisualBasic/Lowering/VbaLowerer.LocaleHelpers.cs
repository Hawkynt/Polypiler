namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

internal sealed partial class VbaLowerer {

  /// <summary>
  /// The conversions of text to numbers, written in the subset: <c>PlyNumText</c> reads a text as
  /// [MS-VBAL] §5.5.1.2.4's numeric-coercion-string - blanks, a sign, digits with the locale's digit
  /// group separator, the locale's decimal separator, an exponent after <c>E</c> or <c>D</c>, or
  /// <c>&amp;H</c>/<c>&amp;O</c> and its digits - and gives the number as the canonical text the IR's
  /// <c>ParseDotNet</c> reads exactly, or <c>""</c> for a text of no number; <c>PlyIrDec</c> and
  /// <c>PlyIrGrp</c> are the two separators of the locale of the import. <c>PlyFmtNum</c> is
  /// <c>FormatNumber</c>: the 15 digits <c>CStr</c> writes, rounded half away from zero (#1937). <c>PlyVal</c> is <c>Val</c>,
  /// which reads every locale alike: blanks anywhere, a point, the longest number at the start.
  /// </summary>
  private const string LocaleHelperSource = """
    Private Function PlyNumBlank(ByVal s As String, ByVal i As Long) As Long
        Do While i < Len(s)
            If PlyIrCodeUnit(s, i) <> 32 And PlyIrCodeUnit(s, i) <> 9 Then Exit Do
            i = i + 1
        Loop
        PlyNumBlank = i
    End Function

    Private Function PlyNumRadix(ByVal s As String, ByVal i As Long, ByVal strict As Boolean) As String
        Dim n As Long, c As Long, b As Long, d As Long, v As Double
        n = Len(s)
        b = 8
        If i < n Then
            c = PlyIrCodeUnit(s, i) Or 32
            If c = 104 Then
                b = 16
                i = i + 1
            ElseIf c = 111 Then
                i = i + 1
            End If
        End If
        Do While i < n
            c = PlyIrCodeUnit(s, i)
            If c >= 48 And c <= 57 And c - 48 < b Then
                c = c - 48
            ElseIf b = 16 And (c Or 32) >= 97 And (c Or 32) <= 102 Then
                c = (c Or 32) - 87
            Else
                Exit Do
            End If
            v = v * b + c
            d = d + 1
            i = i + 1
        Loop
        If strict Then
            If d = 0 Or PlyNumBlank(s, i) < n Then Exit Function
        End If
        If v > 4294967295# Then Error 6
        If v > 65535 Then
            If v >= 2147483648# Then v = v - 4294967296#
        ElseIf v >= 32768 Then
            v = v - 65536
        End If
        PlyNumRadix = CStr(CLng(v))
    End Function

    Private Function PlyNumText(ByVal s As String) As String
        Dim i As Long, n As Long, c As Long, t As String, d As Long, e As Long, dec As Long, grp As Long
        dec = PlyIrDec()
        grp = PlyIrGrp()
        n = Len(s)
        i = PlyNumBlank(s, 0)
        If i < n Then
            c = PlyIrCodeUnit(s, i)
            If c = 38 Then
                PlyNumText = PlyNumRadix(s, i + 1, True)
                Exit Function
            End If
            If c = 43 Or c = 45 Then
                If c = 45 Then t = "-"
                i = PlyNumBlank(s, i + 1)
            End If
        End If
        Do While i < n
            c = PlyIrCodeUnit(s, i)
            If c >= 48 And c <= 57 Then
                t = t & PlyIrFromCodeUnit(c)
                d = d + 1
            ElseIf c <> grp Or d = 0 Then
                Exit Do
            End If
            i = i + 1
        Loop
        If i < n Then
            If PlyIrCodeUnit(s, i) = dec Then
                t = t & "."
                i = i + 1
                Do While i < n
                    c = PlyIrCodeUnit(s, i)
                    If c < 48 Or c > 57 Then Exit Do
                    t = t & PlyIrFromCodeUnit(c)
                    d = d + 1
                    i = i + 1
                Loop
            End If
        End If
        If d = 0 Then Exit Function
        i = PlyNumBlank(s, i)
        If i < n Then
            c = PlyIrCodeUnit(s, i) Or 32
            If c = 101 Or c = 100 Then
                t = t & "e"
                i = PlyNumBlank(s, i + 1)
                If i < n Then
                    c = PlyIrCodeUnit(s, i)
                    If c = 43 Or c = 45 Then
                        If c = 45 Then t = t & "-"
                        i = PlyNumBlank(s, i + 1)
                    End If
                End If
                Do While i < n
                    c = PlyIrCodeUnit(s, i)
                    If c < 48 Or c > 57 Then Exit Do
                    t = t & PlyIrFromCodeUnit(c)
                    e = e + 1
                    i = i + 1
                Loop
                If e = 0 Then Exit Function
                i = PlyNumBlank(s, i)
            End If
        End If
        If i = n Then PlyNumText = t
    End Function

    Private Function PlyCDbl(ByVal s As String) As Double
        Dim t As String, x As Double
        t = PlyNumText(s)
        If Len(t) = 0 Then Error 13
        x = PlyIrParse(t)
        If x - x <> 0 Then Error 6
        PlyCDbl = x
    End Function

    Private Function PlyCSng(ByVal s As String) As Single
        Dim t As String, x As Single
        t = PlyNumText(s)
        If Len(t) = 0 Then Error 13
        x = PlyIrParseS(t)
        If x - x <> 0 Then Error 6
        PlyCSng = x
    End Function

    Private Function PlyTextIs(ByVal s As String, ByVal w As String) As Boolean
        Dim i As Long
        If Len(s) <> Len(w) Then Exit Function
        For i = 0 To Len(s) - 1
            If (PlyIrCodeUnit(s, i) Or 32) <> PlyIrCodeUnit(w, i) Then Exit Function
        Next
        PlyTextIs = True
    End Function

    Private Function PlyTextBool(ByVal s As String) As Boolean
        If PlyTextIs(s, "true") Or s = "#TRUE#" Then
            PlyTextBool = True
        ElseIf Not PlyTextIs(s, "false") And s <> "#FALSE#" Then
            PlyTextBool = PlyCDbl(s) <> 0
        End If
    End Function

    Private Function PlyIsNumText(ByVal s As String) As Boolean
        PlyIsNumText = Len(PlyNumText(s)) > 0
    End Function

    Private Function PlyFmtNum(ByVal x As Double, ByVal digits As Long, ByVal lead As Long, ByVal paren As Long, ByVal grouped As Long) As String
        Dim s As String, m As String, w As String, i As Long, n As Long, c As Long, e As Long, es As Long, p As Long, q As Long, k As Long, dec As Long, neg As Boolean
        If digits < 0 Then digits = 2
        dec = PlyIrDec()
        s = PlyIrFormat(x)
        n = Len(s)
        If PlyIrCodeUnit(s, 0) = 45 Then
            neg = True
            i = 1
        End If
        p = -1
        Do While i < n
            c = PlyIrCodeUnit(s, i)
            If c >= 48 And c <= 57 Then
                m = m & PlyIrFromCodeUnit(c)
            ElseIf c = dec Then
                p = Len(m)
            Else
                Exit Do
            End If
            i = i + 1
        Loop
        If p < 0 Then p = Len(m)
        If i < n Then
            es = 1
            i = i + 1
            c = PlyIrCodeUnit(s, i)
            If c = 45 Then es = -1
            If c = 43 Or c = 45 Then i = i + 1
            Do While i < n
                e = e * 10 + PlyIrCodeUnit(s, i) - 48
                i = i + 1
            Loop
            p = p + es * e
        End If
        If p < 1 Then
            m = PlyIrRepeat(48, 1 - p) & m
            p = 1
        End If
        q = p + digits
        If Len(m) < q + 1 Then m = m & PlyIrRepeat(48, q + 1 - Len(m))
        c = PlyIrCodeUnit(m, q)
        m = PlyIrSubstring(m, 0, q)
        If c >= 53 Then
            k = q - 1
            Do While k >= 0
                c = PlyIrCodeUnit(m, k)
                If c < 57 Then
                    m = PlyIrSubstring(m, 0, k) & PlyIrFromCodeUnit(c + 1) & PlyIrRepeat(48, q - 1 - k)
                    Exit Do
                End If
                k = k - 1
            Loop
            If k < 0 Then
                m = "1" & PlyIrRepeat(48, q)
                p = p + 1
            End If
        End If
        k = 0
        Do While k < p - 1
            If PlyIrCodeUnit(m, k) <> 48 Then Exit Do
            k = k + 1
        Loop
        w = PlyIrSubstring(m, k, p - k)
        If w = "0" And lead = 0 Then w = ""
        If grouped <> 0 Then
            k = Len(w)
            Do While k > 3
                w = PlyIrSubstring(w, 0, k - 3) & PlyIrFromCodeUnit(PlyIrGrp()) & PlyIrSubstring(w, k - 3, Len(w) - k + 3)
                k = k - 3
            Loop
        End If
        If digits > 0 Then w = w & PlyIrFromCodeUnit(dec) & PlyIrSubstring(m, p, digits)
        If neg Then
            If paren <> 0 And paren <> -2 Then
                w = "(" & w & ")"
            Else
                w = "-" & w
            End If
        End If
        PlyFmtNum = w
    End Function

    Private Function PlyVal(ByVal s As String) As Double
        Dim i As Long, n As Long, c As Long, t As String, k As String, d As Long, j As Long, x As Double
        For i = 0 To Len(s) - 1
            c = PlyIrCodeUnit(s, i)
            If c <> 32 And c <> 9 And c <> 10 Then k = k & PlyIrFromCodeUnit(c)
        Next
        n = Len(k)
        i = 0
        If n > 0 Then
            c = PlyIrCodeUnit(k, 0)
            If c = 38 Then
                PlyVal = CLng(PlyNumRadix(k, 1, False))
                Exit Function
            End If
            If c = 43 Or c = 45 Then
                If c = 45 Then t = "-"
                i = 1
            End If
        End If
        Do While i < n
            c = PlyIrCodeUnit(k, i)
            If c < 48 Or c > 57 Then Exit Do
            t = t & PlyIrFromCodeUnit(c)
            d = d + 1
            i = i + 1
        Loop
        If i < n Then
            If PlyIrCodeUnit(k, i) = 46 Then
                t = t & "."
                i = i + 1
                Do While i < n
                    c = PlyIrCodeUnit(k, i)
                    If c < 48 Or c > 57 Then Exit Do
                    t = t & PlyIrFromCodeUnit(c)
                    d = d + 1
                    i = i + 1
                Loop
            End If
        End If
        If d = 0 Then Exit Function
        If i < n Then
            c = PlyIrCodeUnit(k, i) Or 32
            If c = 101 Or c = 100 Then
                j = i + 1
                If j < n Then
                    c = PlyIrCodeUnit(k, j)
                    If c = 43 Or c = 45 Then j = j + 1
                End If
                If j < n Then
                    c = PlyIrCodeUnit(k, j)
                    If c >= 48 And c <= 57 Then
                        t = t & "e"
                        If PlyIrCodeUnit(k, j - 1) = 45 Then t = t & "-"
                        Do While j < n
                            c = PlyIrCodeUnit(k, j)
                            If c < 48 Or c > 57 Then Exit Do
                            t = t & PlyIrFromCodeUnit(c)
                            j = j + 1
                        Loop
                    End If
                End If
            End If
        End If
        x = PlyIrParse(t)
        If x - x <> 0 Then Error 6
        PlyVal = x
    End Function
    """;

}
