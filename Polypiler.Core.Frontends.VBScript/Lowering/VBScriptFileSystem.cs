using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>Scripting.FileSystemObject</c> (#1852): a script that calls
/// <c>CreateObject("Scripting.FileSystemObject")</c> gets two classes of its own, written below in
/// VBScript: the file system the call makes and the text stream its <c>OpenTextFile</c> and
/// <c>CreateTextFile</c> give. They reach the host's files through the built-ins <c>PlyIrFile…</c>,
/// which the lowering takes only inside these classes; a stream holds the IR's open text file,
/// opened as Latin-1 whose lines end at <c>\n</c>, the nearest the IR has to cscript's ANSI files.
/// A stream peeks one line for <c>AtEndOfStream</c> and gives it to the next read.
/// </summary>
internal static class VBScriptFileSystem {

  /// <summary>The ProgID that makes a file system.</summary>
  public const string ProgId = "Scripting.FileSystemObject";

  /// <summary>The names the classes take unless the script already uses them: the file system's, the text stream's.</summary>
  private static readonly string[] _names = ["PlyFileSystem", "PlyTextStream"];

  /// <summary>
  /// The classes, the file system <c>{0}</c> and the text stream <c>{1}</c>, with the members of
  /// cscript's and its error numbers: 5 for a mode it has not, 53 for a file that is missing, 54 for a
  /// stream used against its mode or after <c>Close</c>, 58 for a file that exists, 62 for a read past
  /// the end and 70 for a folder where a file is wanted. A stream is opened in the mode <c>how</c>: 1
  /// to read, 2 to write, 8 to append and 3 to write a file that must not exist.
  /// </summary>
  private const string Source = """
    Class {0}
      Public Function OpenTextFile(path, iomode, create, format)
        Dim kind, s
        If iomode <> 1 And iomode <> 2 And iomode <> 8 Then Err.Raise 5
        kind = PlyIrFileKind(path)
        If kind = 2 Then Err.Raise 70
        If kind = 0 Then
          If Not create Then Err.Raise 53
        End If
        Set s = New {1}
        s.PlyOpen path, iomode, kind = 0
        Set OpenTextFile = s
      End Function

      Public Function CreateTextFile(path, overwrite, unicode)
        Dim kind, s
        kind = PlyIrFileKind(path)
        If kind = 2 Then Err.Raise 70
        If kind = 1 And Not overwrite Then Err.Raise 58
        Set s = New {1}
        If overwrite Then
          s.PlyOpen path, 2, False
        Else
          s.PlyOpen path, 3, False
        End If
        Set CreateTextFile = s
      End Function

      Public Function FileExists(path)
        FileExists = PlyIrFileKind(path) = 1
      End Function

      Public Function FolderExists(path)
        FolderExists = PlyIrFileKind(path) = 2
      End Function

      Public Sub DeleteFile(path, force)
        If PlyIrFileKind(path) <> 1 Then Err.Raise 53
        PlyIrFileRemove path
      End Sub

      Private Function IsSeparator(c)
        IsSeparator = c = "\" Or c = "/"
      End Function

      Private Function Trimmed(path)
        Dim n
        n = Len(path)
        Do While n > 0
          If Not IsSeparator(Mid(path, n, 1)) Then Exit Do
          n = n - 1
        Loop
        Trimmed = Left(path, n)
      End Function

      Private Function LastOf(text, dot)
        Dim i, c
        i = Len(text)
        Do While i > 0
          c = Mid(text, i, 1)
          If dot Then
            If c = "." Then Exit Do
          ElseIf IsSeparator(c) Then
            Exit Do
          End If
          i = i - 1
        Loop
        LastOf = i
      End Function

      Private Function IsDrive(path)
        IsDrive = Len(path) = 2 And Mid(path, 2, 1) = ":"
      End Function

      Public Function GetFileName(path)
        Dim t
        t = Trimmed(path)
        If IsDrive(t) Then
          GetFileName = ""
        Else
          GetFileName = Mid(t, LastOf(t, False) + 1)
        End If
      End Function

      Public Function GetExtensionName(path)
        Dim n, i
        n = GetFileName(path)
        i = LastOf(n, True)
        If i = 0 Then
          GetExtensionName = ""
        Else
          GetExtensionName = Mid(n, i + 1)
        End If
      End Function

      Public Function GetBaseName(path)
        Dim n, i
        n = GetFileName(path)
        i = LastOf(n, True)
        If i = 0 Then
          GetBaseName = n
        Else
          GetBaseName = Left(n, i - 1)
        End If
      End Function

      Public Function GetParentFolderName(path)
        Dim t, i, p
        t = Trimmed(path)
        i = LastOf(t, False)
        If i = 0 Then
          GetParentFolderName = ""
        Else
          p = Trimmed(Left(t, i - 1))
          If IsDrive(p) Then p = p & Mid(t, 3, 1)
          GetParentFolderName = p
        End If
      End Function

      Public Function BuildPath(path, name)
        Dim ends, starts
        If name = "" Then
          BuildPath = path
          Exit Function
        End If
        ends = IsSeparator(Right(path, 1)) Or Right(path, 1) = ":"
        starts = IsSeparator(Left(name, 1))
        If ends And starts Then
          BuildPath = path & Mid(name, 2)
        ElseIf ends Or starts Then
          BuildPath = path & name
        Else
          BuildPath = path & "\" & name
        End If
      End Function
    End Class

    Class {1}
      Private state
      Private opened
      Private peeked
      Private held

      Private Sub Class_Initialize()
        state = 0
        opened = False
        peeked = False
        held = ""
      End Sub

      Public Sub PlyOpen(path, how, fresh)
        If how = 1 Then
          If fresh Then
            PlyIrFileOpen path, 1
            PlyIrFileClose
          End If
          PlyIrFileOpen path, 0
          state = 1
        ElseIf how = 2 Then
          PlyIrFileOpen path, 1
          state = 2
        ElseIf how = 8 Then
          PlyIrFileOpen path, 2
          state = 2
        Else
          PlyIrFileOpen path, 3
          state = 2
        End If
        opened = True
      End Sub

      Private Sub Reading()
        If state <> 1 Then Err.Raise 54
        If Not opened Then Err.Raise 91
      End Sub

      Private Sub Writing()
        If state <> 2 Then Err.Raise 54
        If Not opened Then Err.Raise 91
      End Sub

      Public Property Get AtEndOfStream()
        If Not opened Then Err.Raise 91
        Reading
        If Not peeked Then
          held = PlyIrFileReadLine()
          peeked = True
        End If
        AtEndOfStream = held = ""
      End Property

      Public Function ReadLine()
        Dim line
        Reading
        If peeked Then
          line = held
          peeked = False
        Else
          line = PlyIrFileReadLine()
        End If
        If line = "" Then Err.Raise 62
        If Right(line, 2) = Chr(13) & Chr(10) Then
          ReadLine = Left(line, Len(line) - 2)
        ElseIf Right(line, 1) = Chr(10) Then
          ReadLine = Left(line, Len(line) - 1)
        Else
          ReadLine = line
        End If
      End Function

      Public Function ReadAll()
        Dim rest
        Reading
        rest = PlyIrFileRead()
        If peeked Then
          rest = held & rest
          peeked = False
        End If
        If rest = "" Then Err.Raise 62
        ReadAll = rest
      End Function

      Public Sub Write(text)
        Writing
        PlyIrFileWrite text
      End Sub

      Public Sub WriteLine(text)
        Writing
        PlyIrFileWrite text & Chr(13) & Chr(10)
      End Sub

      Public Sub WriteBlankLines(lines)
        Dim n
        Writing
        n = CLng(lines)
        If n < 0 Then Err.Raise 5
        Do While n > 0
          PlyIrFileWrite Chr(13) & Chr(10)
          n = n - 1
        Loop
      End Sub

      Public Sub Close()
        If opened Then PlyIrFileClose
        opened = False
      End Sub
    End Class
    """;

  /// <summary>
  /// The module with the classes of the file system added where the script creates one, and their
  /// names; the module itself and <see langword="null"/> where it creates none.
  /// </summary>
  /// <param name="module">The script as a classic module.</param>
  /// <param name="fileName">The script's file, which diagnostics of the classes would name.</param>
  /// <returns>The module and the names of the file system's class and the text stream's, if any.</returns>
  public static (VbaModule Module, (string System, string Stream)? Classes) Added(VbaModule module, string fileName) {
    var (added, names) = VBScriptDictionary.AddedClasses(module, fileName, ProgId, _names, Source);
    return (added, names is [var system, var stream] ? (system, stream) : null);
  }

}
