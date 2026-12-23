namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

internal sealed partial class VbaLowerer {

  /// <summary>
  /// The helpers that read a text as a <c>Date</c> (#1970), converted from Wine's <c>VarDateFromStr</c>
  /// (LGPL-2.1-or-later, see <c>THIRD-PARTY-NOTICE.Wine.txt</c>) and brought to what Microsoft's cscript
  /// does where Wine's differs. The text is split into up to six numbers, month names (any start of
  /// three letters or more of an English month name), and <c>A</c>, <c>AM</c>, <c>P</c> or <c>PM</c>;
  /// any other word, a day name too, is no date. A <c>:</c> or a <c>.</c> after a number makes it a
  /// field of the time, a <c>/</c> or a <c>-</c> one of the date. The fields of the time are placed by
  /// the pattern of those separators, and the two or three of the date take the first order of day,
  /// month and year that makes a real day: first the order of the locale (<c>PlyIrIDate</c>, 0 for
  /// month first, 1 for day first), then the orders it allows, then any; three numbers are never year,
  /// day, month, a month name between two numbers is tried day, month, year first, and one after them
  /// day, year, month as well. A year of two digits up to 49 is 20xx, beyond 19xx; a date of two numbers
  /// is in the current year, or else a month and a year. <c>PlyDateText</c> answers <c>-1E+300</c> where
  /// the text is no date; <c>PlyTextDate</c> then reads it as a number, as cscript's <c>CDate</c> and
  /// the parts of a date do, and raises 13 where it is neither.
  /// </summary>
  private const string DateTextHelperSource = """
    Private Function PlyDateWord(ByVal w As String) As Long
        Dim names As String, p As Long, q As Long, k As Long
        If PlyTextIs(w, "a") Or PlyTextIs(w, "am") Then
            PlyDateWord = 13
        ElseIf PlyTextIs(w, "p") Or PlyTextIs(w, "pm") Then
            PlyDateWord = 14
        ElseIf Len(w) >= 3 Then
            names = "january february march april may june july august september october november december "
            Do While p < Len(names)
                q = PlyIrIndexOf(names, " ", p)
                k = k + 1
                If Len(w) <= q - p Then
                    If PlyTextIs(w, PlyIrSubstring(names, p, Len(w))) Then
                        PlyDateWord = k
                        Exit Function
                    End If
                End If
                p = q + 1
            Loop
        End If
    End Function

    Private Function PlyDayValid(ByVal d As Long, ByVal m As Long, ByVal y As Long) As Boolean
        Dim last As Long
        If d < 1 Or m < 1 Or m > 12 Then Exit Function
        If m = 2 Then
            last = 28
            If y Mod 4 = 0 And (y Mod 100 <> 0 Or y Mod 400 = 0) Then last = 29
        ElseIf m = 4 Or m = 6 Or m = 9 Or m = 11 Then
            last = 30
        Else
            last = 31
        End If
        PlyDayValid = d <= last
    End Function

    Private Function PlyDateText(ByVal s As String) As Double
        Dim v(5) As Long, f(5) As Long, n As Long, flags As Long, seps As Long, i As Long, c As Long, k As Long, at As Long, x As Double
        Dim h As Long, mi As Long, se As Long, off As Long, tf As Long, order As Long, a As Long, b As Long, y As Long, t As Long, all As Long, tries As Long, try As Long
        Dim found As Boolean, sign As Double, first As Long
        PlyDateText = -1E+300
        order = PlyIrIDate()
        Do While i < Len(s)
            c = PlyIrCodeUnit(s, i)
            If c >= 48 And c <= 57 Then
                If n >= 6 Then Exit Function
                x = 0
                Do While i < Len(s)
                    c = PlyIrCodeUnit(s, i)
                    If c < 48 Or c > 57 Then Exit Do
                    If x < 100000 Then x = x * 10 + c - 48
                    i = i + 1
                Loop
                v(n) = x
                n = n + 1
                i = i - 1
            ElseIf c = 58 Or c = 46 Then
                If n = 0 Or i = Len(s) - 1 Then Exit Function
                f(n - 1) = f(n - 1) Or 1
            ElseIf c = 45 Or c = 47 Then
                seps = seps + 1
                If seps > 2 Or n = 0 Or i = Len(s) - 1 Then Exit Function
                f(n - 1) = f(n - 1) Or 2
            ElseIf c = 44 Or c = 32 Or (c >= 9 And c <= 13) Then
                If c = 44 And i = Len(s) - 1 Then Exit Function
            Else
                k = i
                Do While k < Len(s)
                    c = PlyIrCodeUnit(s, k) Or 32
                    If c < 97 Or c > 122 Then Exit Do
                    k = k + 1
                Loop
                If k = i Then Exit Function
                at = PlyDateWord(PlyIrSubstring(s, i, k - i))
                If at >= 1 And at <= 12 Then
                    If n >= 6 Then Exit Function
                    v(n) = at
                    f(n) = f(n) Or 6
                    n = n + 1
                ElseIf at > 12 Then
                    If n = 0 Or (flags And 24) <> 0 Then Exit Function
                    If at = 13 Then t = 8 Else t = 16
                    f(n - 1) = f(n - 1) Or t
                    flags = flags Or t
                Else
                    Exit Function
                End If
                i = k - 1
            End If
            i = i + 1
        Loop
        If n = 0 Or (n = 1 And (flags And 24) = 0) Then Exit Function

        tf = (f(0) And 1) Or (f(1) And 1) * 2 Or (f(2) And 1) * 4 Or (f(3) And 1) * 8 Or (f(4) And 1) * 16
        If tf = 1 Then
            If n > 3 And ((f(2) And 24) <> 0 Or (f(3) And 24) <> 0 Or (f(4) And 24) <> 0) Then Exit Function
            If n <> 2 And n <> 4 And n <> 5 Then Exit Function
            h = v(0)
            mi = v(1)
            n = n - 2
            off = 2
        ElseIf tf = 3 Then
            If n > 4 And ((f(3) And 24) <> 0 Or (f(4) And 24) <> 0 Or (f(5) And 24) <> 0) Then Exit Function
            If n <> 3 And n <> 5 And n <> 6 Then Exit Function
            h = v(0)
            mi = v(1)
            se = v(2)
            n = n - 3
            off = 3
        ElseIf tf = 4 Then
            If n <> 4 Or (f(0) And 24) <> 0 Or (f(1) And 24) <> 0 Then Exit Function
            h = v(2)
            mi = v(3)
            n = n - 2
        ElseIf tf = 0 Or tf = 8 Then
            If tf = 0 Then
                If n = 1 Then
                    h = v(0)
                    n = 0
                    found = True
                ElseIf n > 4 Or (n < 3 And (flags And 24) <> 0) Then
                    Exit Function
                ElseIf n = 3 Then
                    If (f(0) And 24) <> 0 Then
                        n = 2
                        h = v(0)
                        off = 1
                        found = True
                    ElseIf (f(2) And 24) <> 0 Then
                        n = 2
                        h = v(2)
                        found = True
                    ElseIf (flags And 24) <> 0 Then
                        Exit Function
                    End If
                ElseIf n = 4 Then
                    n = 3
                    If (f(0) And 24) <> 0 Then
                        h = v(0)
                        off = 1
                    ElseIf (f(3) And 24) <> 0 Then
                        h = v(3)
                    Else
                        Exit Function
                    End If
                    found = True
                End If
            End If
            If Not found Then
                If (n = 2 And (flags And 24) <> 0) Or n = 4 Or n = 6 Then Exit Function
                If n = 5 And ((f(0) And 24) <> 0 Or (f(1) And 24) <> 0 Or (f(2) And 24) <> 0) Then Exit Function
                h = v(3)
                mi = v(4)
                If n = 5 Then n = 3
            End If
        ElseIf tf = 12 Then
            If n <> 5 Or (f(0) And 24) <> 0 Or (f(1) And 24) <> 0 Then Exit Function
            h = v(2)
            mi = v(3)
            se = v(4)
            n = 2
        ElseIf tf = 24 Then
            If (f(0) And 24) <> 0 Or (f(1) And 24) <> 0 Or (f(2) And 24) <> 0 Then Exit Function
            h = v(3)
            mi = v(4)
            se = v(5)
            n = n - 3
        Else
            Exit Function
        End If

        found = False
        If order = 0 Then first = 1 Else first = 8
        If n = 0 Then
            a = 30
            b = 12
            y = 1899
            found = True
        Else
            a = v(off)
            b = v(off + 1)
            If n = 2 Then y = Year(Now) Else y = v(off + 2)
            If (f(off) And 4) <> 0 Then
                all = 1
            ElseIf (f(off + 1) And 4) <> 0 Then
                all = 8
                first = 8
                If n > 2 Then all = all Or 2
            ElseIf n > 2 And (f(off + 2) And 4) <> 0 Then
                all = 36
            Else
                all = 9
                If n > 2 Then all = all Or 2
            End If
        End If
        Do While Not found
            tries = 0
            Do While all <> 0 And Not found
                If tries = 0 Then
                    try = all And first
                ElseIf tries = 1 Then
                    If order = 1 Then try = all And Not 21 Else try = all And Not 12
                Else
                    try = all
                End If
                tries = tries + 1
                If (try And 1) <> 0 Then
                    If PlyDayValid(b, a, y) Then
                        t = a
                        a = b
                        b = t
                        found = True
                    Else
                        all = all And Not 1
                    End If
                End If
                If Not found And (try And 2) <> 0 Then
                    If PlyDayValid(y, b, a) Then
                        t = a
                        a = y
                        y = t
                        found = True
                    Else
                        all = all And Not 2
                    End If
                End If
                If Not found And (try And 4) <> 0 Then
                    If PlyDayValid(b, y, a) Then
                        t = a
                        a = b
                        b = y
                        y = t
                        found = True
                    Else
                        all = all And Not 4
                    End If
                End If
                If Not found And (try And 8) <> 0 Then
                    If PlyDayValid(a, b, y) Then found = True Else all = all And Not 8
                End If
                If Not found And (try And 32) <> 0 Then
                    If PlyDayValid(a, y, b) Then
                        t = b
                        b = y
                        y = t
                        found = True
                    Else
                        all = all And Not 32
                    End If
                End If
                If Not found And (try And 16) <> 0 Then
                    If PlyDayValid(y, a, b) Then
                        t = a
                        a = y
                        y = b
                        b = t
                        found = True
                    Else
                        all = all And Not 16
                    End If
                End If
            Loop
            If found Or n <> 2 Then Exit Do
            y = 1
            all = 18
            n = 0
        Loop
        If Not found Then Exit Function

        If h > 23 Or mi > 59 Or se > 59 Then Exit Function
        If h < 12 And (flags And 16) <> 0 Then
            h = h + 12
        ElseIf h = 12 And (flags And 8) <> 0 Then
            h = 0
        End If
        If y <= 49 Then
            y = y + 2000
        ElseIf y <= 99 Then
            y = y + 1900
        End If
        If y > 9999 Then Exit Function
        x = PlyCivil(y, b, a)
        sign = 1
        If x < 0 Then sign = -1
        x = x + h / 24 * sign
        x = x + mi / 1440 * sign
        PlyDateText = x + se / 86400 * sign
    End Function

    Private Function PlyTextDate(ByVal s As String) As Double
        Dim x As Double
        x = PlyDateText(s)
        If x = -1E+300 Then x = PlyCDbl(s)
        PlyTextDate = PlyDateCheck(x)
    End Function
    """;

}
