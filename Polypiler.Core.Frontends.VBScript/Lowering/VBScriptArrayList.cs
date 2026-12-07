using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>System.Collections.ArrayList</c> (#1890): a script that calls
/// <c>CreateObject("System.Collections.ArrayList")</c> gets a class of its own, written below in
/// VBScript, whose object the call makes. It keeps the elements in a dynamic array and does what .NET's
/// <c>ArrayList</c> does through COM: equality is <c>Object.Equals</c> of the values as COM gives them to
/// .NET (the same subtype and an equal value, objects by identity), an index outside the list raises
/// -2146233086 (<c>ArgumentOutOfRangeException</c>), a range past its end -2147024809
/// (<c>ArgumentException</c>), and a <c>Sort</c> of elements that do not compare -2146233079
/// (<c>InvalidOperationException</c>). COM shows one overload of each method, the one Microsoft's cscript
/// reaches: <c>IndexOf(value, startIndex)</c>, which raises 5 without its start, <c>LastIndexOf(value)</c>
/// and <c>Reverse()</c>; a call with the arguments of another overload is refused, where cscript raises 450.
/// </summary>
internal static class VBScriptArrayList {

  /// <summary>The ProgID that makes an ArrayList.</summary>
  public const string ProgId = "System.Collections.ArrayList";

  /// <summary>The name the class takes unless the script already uses it.</summary>
  private const string Name = "PlyArrayList";

  /// <summary>The class, its name <c>{0}</c>.</summary>
  private const string Source = """
    Class {0}
      Private items()
      Private n

      Private Sub Class_Initialize()
        n = 0
        ReDim items(3)
      End Sub

      Private Sub Check(i, last)
        If i < 0 Or i > last Then Err.Raise -2146233086
      End Sub

      Private Sub Grow()
        If n > UBound(items) Then ReDim Preserve items(2 * n + 1)
      End Sub

      Private Sub Put(i, v)
        If IsObject(v) Then
          Set items(i) = v
        Else
          items(i) = v
        End If
      End Sub

      Private Sub Move(source, target)
        If IsObject(items(source)) Then
          Set items(target) = items(source)
        Else
          items(target) = items(source)
        End If
      End Sub

      Private Function Same(a, b)
        Same = False
        If IsObject(a) Or IsObject(b) Then
          If IsObject(a) And IsObject(b) Then Same = a Is b
          Exit Function
        End If
        If VarType(a) <> VarType(b) Then Exit Function
        If IsEmpty(a) Or IsNull(a) Then
          Same = True
        Else
          Same = (a = b)
        End If
      End Function

      Private Function Before(a, b)
        Dim t
        If IsEmpty(a) Then
          Before = Not IsEmpty(b)
          Exit Function
        End If
        If IsEmpty(b) Then
          Before = False
          Exit Function
        End If
        t = VarType(a)
        If t <> VarType(b) Then Err.Raise -2146233079
        If t = 8 Then
          If LCase(a) = LCase(b) Then
            Before = a > b
          Else
            Before = LCase(a) < LCase(b)
          End If
        ElseIf t >= 2 And t <= 7 Then
          Before = a < b
        ElseIf t = 11 Then
          Before = a < b
        ElseIf t = 17 Then
          Before = a < b
        Else
          Err.Raise -2146233079
        End If
      End Function

      Public Function Add(v)
        Grow
        Put n, v
        Add = n
        n = n + 1
      End Function

      Public Property Get Count()
        Count = n
      End Property

      Public Default Property Get Item(i)
        Check i, n - 1
        If IsObject(items(i)) Then
          Set Item = items(i)
        Else
          Item = items(i)
        End If
      End Property

      Public Property Let Item(i, v)
        Check i, n - 1
        items(i) = v
      End Property

      Public Property Set Item(i, v)
        Check i, n - 1
        Set items(i) = v
      End Property

      Public Sub Insert(i, v)
        Dim j
        Check i, n
        Grow
        For j = n To i + 1 Step -1
          Move j - 1, j
        Next
        Put i, v
        n = n + 1
      End Sub

      Public Sub RemoveRange(i, c)
        Dim j
        If i < 0 Or c < 0 Then Err.Raise -2146233086
        If i + c > n Then Err.Raise -2147024809
        For j = i To n - c - 1
          Move j + c, j
        Next
        For j = n - c To n - 1
          items(j) = Empty
        Next
        n = n - c
      End Sub

      Public Sub RemoveAt(i)
        Check i, n - 1
        RemoveRange i, 1
      End Sub

      Public Sub Remove(v)
        Dim i
        i = IndexOf(v, 0)
        If i >= 0 Then RemoveAt i
      End Sub

      Public Sub Clear()
        n = 0
        ReDim items(3)
      End Sub

      Public Function IndexOf(v, start)
        Dim i
        ' COM shows IndexOf(value, startIndex) alone: without the start Microsoft's cscript raises 5.
        If IsEmpty(start) Then Err.Raise 5
        Check start, n
        For i = start To n - 1
          If Same(items(i), v) Then
            IndexOf = i
            Exit Function
          End If
        Next
        IndexOf = -1
      End Function

      Public Function LastIndexOf(v)
        Dim i
        LastIndexOf = -1
        For i = n - 1 To 0 Step -1
          If Same(items(i), v) Then
            LastIndexOf = i
            Exit Function
          End If
        Next
      End Function

      Public Function Contains(v)
        Contains = IndexOf(v, 0) >= 0
      End Function

      Public Sub Reverse()
        Dim i, j, t
        i = 0
        j = n - 1
        Do While i < j
          If IsObject(items(i)) Then
            Set t = items(i)
          Else
            t = items(i)
          End If
          Move j, i
          Put j, t
          i = i + 1
          j = j - 1
        Loop
      End Sub

      Public Sub Sort()
        Dim i, j, t
        For i = 1 To n - 1
          If IsObject(items(i)) Then
            Set t = items(i)
          Else
            t = items(i)
          End If
          j = i - 1
          Do While j >= 0
            If Not Before(t, items(j)) Then Exit Do
            Move j, j + 1
            j = j - 1
          Loop
          Put j + 1, t
        Next
      End Sub

      Public Function ToArray()
        Dim r(), i
        ReDim r(n - 1)
        For i = 0 To n - 1
          If IsObject(items(i)) Then
            Set r(i) = items(i)
          Else
            r(i) = items(i)
          End If
        Next
        ToArray = r
      End Function
    End Class
    """;

  /// <summary>
  /// The module with the class of the ArrayList added where the script creates one, and the class's
  /// name; the module itself and <see langword="null"/> where it creates none.
  /// </summary>
  /// <param name="module">The script as a classic module.</param>
  /// <param name="fileName">The script's file, which diagnostics of the class would name.</param>
  /// <returns>The module and the name of the class, if any.</returns>
  public static (VbaModule Module, string? Class) Added(VbaModule module, string fileName) {
    var (added, names) = VBScriptDictionary.AddedClasses(module, fileName, ProgId, [Name], Source);
    return (added, names?[0]);
  }

}
