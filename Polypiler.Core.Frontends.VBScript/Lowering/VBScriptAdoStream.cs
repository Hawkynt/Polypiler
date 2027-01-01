using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>ADODB.Stream</c> as a text stream (#1924): a script that calls <c>CreateObject("ADODB.Stream")</c>
/// gets a class of its own, written below in VBScript, whose object the call makes. It keeps the
/// stream's text and the position of the next character read in fields. <c>Charset</c> is
/// <c>Unicode</c> until it is set; a file is read and written in <c>utf-8</c> (a byte order mark
/// skipped where it reads one and written where it writes), <c>iso-8859-1</c> or <c>Unicode</c> (UTF-16
/// little-endian, its mark written and skipped, a last odd byte dropped), and in another charset
/// raises 3001 (<c>adErrInvalidArgument</c>). A member of a closed stream raises 3704
/// (<c>adErrObjectClosed</c>), <c>Open</c> of an open one 3705, a file that cannot be read 3002
/// (<c>adErrOpeningFile</c>), <c>SaveToFile</c> onto a file without <c>adSaveCreateOverWrite</c> 3004
/// (<c>adErrWriteFile</c>), as Microsoft's ADO reference gives them. The members reach the host's files
/// through the built-ins <c>PlyIrFileKind</c>, <c>PlyIrFileLoad</c> and <c>PlyIrFileSave</c>, which only
/// a member of the class names.
/// </summary>
internal static class VBScriptAdoStream {

  /// <summary>The ProgID that makes a stream.</summary>
  public const string ProgId = "ADODB.Stream";

  /// <summary>The name the class takes unless the script already uses it.</summary>
  private const string Name = "PlyAdoStream";

  /// <summary>The class, its name <c>{0}</c>.</summary>
  private const string Source = """
    Class {0}
      Private text
      Private at
      Private chars
      Private opened

      Private Sub Class_Initialize()
        text = ""
        at = 0
        chars = "Unicode"
        opened = False
      End Sub

      Private Sub Check()
        If Not opened Then Err.Raise 3704
      End Sub

      Private Function Encoding()
        Select Case LCase(chars)
          Case "utf-8"
            Encoding = 0
          Case "iso-8859-1"
            Encoding = 1
          Case "unicode"
            Encoding = 2
          Case Else
            Err.Raise 3001
        End Select
      End Function

      Public Property Get Charset()
        Charset = chars
      End Property

      Public Property Let Charset(value)
        chars = CStr(value)
      End Property

      Public Property Get Type()
        Type = 2
      End Property

      Public Property Let Type(value)
        If value <> 2 Then Err.Raise 3001
      End Property

      Public Property Get State()
        If opened Then
          State = 1
        Else
          State = 0
        End If
      End Property

      Public Property Get EOS()
        Check
        EOS = at >= Len(text)
      End Property

      Public Sub Open()
        If opened Then Err.Raise 3705
        opened = True
        text = ""
        at = 0
      End Sub

      Public Sub Close()
        Check
        opened = False
      End Sub

      Public Sub LoadFromFile(path)
        Dim kind
        Check
        kind = Encoding()
        If PlyIrFileKind(path) <> 1 Then Err.Raise 3002
        If kind = 0 Then
          text = PlyIrFileLoad(path, 0)
        ElseIf kind = 1 Then
          text = PlyIrFileLoad(path, 1)
        Else
          text = FromUnicode(PlyIrFileLoad(path, 1))
        End If
        at = 0
      End Sub

      Public Function ReadText(count)
        Dim n, read
        Check
        n = CLng(count)
        If n = -1 Then
          read = Mid(text, at + 1)
        ElseIf n < 0 Then
          Err.Raise 3001
        Else
          read = Mid(text, at + 1, n)
        End If
        at = at + Len(read)
        ReadText = read
      End Function

      Public Sub WriteText(data, options)
        Dim written
        Check
        written = CStr(data)
        If options = 1 Then written = written & Chr(13) & Chr(10)
        text = Left(text, at) & written & Mid(text, at + Len(written) + 1)
        at = at + Len(written)
      End Sub

      Public Sub SaveToFile(path, options)
        Dim kind
        Check
        kind = Encoding()
        If options <> 2 And PlyIrFileKind(path) <> 0 Then Err.Raise 3004
        If kind = 0 Then
          PlyIrFileSave path, text, 0
        ElseIf kind = 1 Then
          PlyIrFileSave path, text, 1
        Else
          PlyIrFileSave path, ToUnicode(text), 1
        End If
      End Sub

      Private Function FromUnicode(raw)
        Dim i, n, r, c
        r = ""
        i = 1
        n = Len(raw)
        If n >= 2 Then
          If AscW(Mid(raw, 1, 1)) = 255 And AscW(Mid(raw, 2, 1)) = 254 Then i = 3
        End If
        Do While i < n
          c = CLng(AscW(Mid(raw, i, 1))) + 256 * CLng(AscW(Mid(raw, i + 1, 1)))
          If c > 32767 Then c = c - 65536
          r = r & ChrW(c)
          i = i + 2
        Loop
        FromUnicode = r
      End Function

      Private Function ToUnicode(t)
        Dim i, c, r
        r = ChrW(255) & ChrW(254)
        For i = 1 To Len(t)
          c = AscW(Mid(t, i, 1))
          If c < 0 Then c = c + 65536
          r = r & ChrW(c Mod 256) & ChrW(c \ 256)
        Next
        ToUnicode = r
      End Function
    End Class
    """;

  /// <summary>
  /// The module with the class of the stream added where the script creates one, and the class's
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
