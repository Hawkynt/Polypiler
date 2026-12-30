using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>Scripting.FileSystemObject</c> (#1852): a script that calls
/// <c>CreateObject("Scripting.FileSystemObject")</c> gets two classes of its own, written below in
/// VBScript: the file system the call makes and the text stream its <c>OpenTextFile</c> and
/// <c>CreateTextFile</c> give. They reach the host's files through the built-ins <c>PlyIrFile…</c>,
/// which the lowering takes only inside these classes; a stream holds the IR's open text file,
/// opened as Latin-1 whose lines end at <c>\n</c>, the nearest the IR has to cscript's ANSI files.
/// A stream peeks one line for <c>AtEndOfStream</c> and gives it to the next read. <c>GetFolder</c>,
/// <c>CreateFolder</c> and <c>GetFile</c> give a folder and a file of classes of their own, and a folder's
/// <c>Files</c> and <c>SubFolders</c> give a collection of each (#1942).
/// </summary>
internal static class VBScriptFileSystem {

  /// <summary>The ProgID that makes a file system.</summary>
  public const string ProgId = "Scripting.FileSystemObject";

  /// <summary>
  /// The names the classes take unless the script already uses them: the file system's, the text
  /// stream's, a folder's, a file's and the collections of folders and of files.
  /// </summary>
  private static readonly string[] _names = ["PlyFileSystem", "PlyTextStream", "PlyFolder", "PlyFile", "PlyFolders", "PlyFiles"];

  /// <summary>
  /// The classes, the file system <c>{0}</c>, the text stream <c>{1}</c>, the folder <c>{2}</c>, the file
  /// <c>{3}</c> and the collections <c>{4}</c> of folders and <c>{5}</c> of files, with the members of
  /// cscript's and its error numbers: 5 for a mode it has not or a negative count, 53 for a file that is missing, 54 for a
  /// stream used against its mode or after <c>Close</c>, 58 for a file or folder that exists, 62 for a read past
  /// the end, 70 for a folder where a file is wanted and 76 for a folder that is missing. A stream is
  /// opened in the mode <c>how</c>: 1 to read, 2 to write, 8 to append and 3 to write a file that must not
  /// exist. A folder and a file hold the path they were reached by and their name, the last part of it;
  /// the name of a folder reached as <c>.</c>, <c>..</c> or a drive's root is the host's absolute path's,
  /// which the IR's host does not give, and raises 5. A folder's entries are reached by its path, a
  /// <c>/</c> and their name.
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

      Public Function CreateFolder(path)
        Dim parent
        If PlyIrFileKind(path) <> 0 Then Err.Raise 58
        parent = GetParentFolderName(path)
        If parent <> "" Then
          If PlyIrFileKind(parent) <> 2 Then Err.Raise 76
        End If
        PlyIrFileMakeDir path
        Set CreateFolder = GetFolder(path)
      End Function

      Public Function GetFolder(path)
        Dim f
        If PlyIrFileKind(path) <> 2 Then Err.Raise 76
        Set f = New {2}
        f.PlySet path, GetFileName(path)
        Set GetFolder = f
      End Function

      Public Function GetFile(path)
        Dim f
        If PlyIrFileKind(path) <> 1 Then Err.Raise 53
        Set f = New {3}
        f.PlySet path, GetFileName(path)
        Set GetFile = f
      End Function

      Public Sub DeleteFolder(path, force)
        ' A file of the name is left as it is, without an error, as Microsoft's cscript leaves it.
        If PlyIrFileKind(path) = 1 Then Exit Sub
        GetFolder(path).Delete force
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
      Private held
      Private row
      Private col

      Private Sub Class_Initialize()
        state = 0
        opened = False
        held = ""
        row = 1
        col = 1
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

      Private Sub Fill()
        If held = "" Then held = PlyIrFileReadLine()
      End Sub

      Private Sub Advance(text)
        Dim i, n
        n = Len(text)
        For i = 1 To n
          If Mid(text, i, 1) = Chr(10) Then
            row = row + 1
            col = 1
          Else
            col = col + 1
          End If
        Next
      End Sub

      Private Function Taken(count)
        Dim n, part, got
        n = CLng(count)
        If n < 0 Then Err.Raise 5
        Reading
        got = ""
        Do While Len(got) < n
          Fill
          If held = "" Then Exit Do
          part = Left(held, n - Len(got))
          held = Mid(held, Len(part) + 1)
          got = got & part
        Loop
        If n > 0 And got = "" Then Err.Raise 62
        Advance got
        Taken = got
      End Function

      Public Property Get AtEndOfStream()
        If Not opened Then Err.Raise 91
        Reading
        Fill
        AtEndOfStream = held = ""
      End Property

      Public Property Get AtEndOfLine()
        If Not opened Then Err.Raise 91
        Reading
        Fill
        AtEndOfLine = held = "" Or held = Chr(13) & Chr(10) Or Left(held, 1) = Chr(10)
      End Property

      Public Property Get Line()
        Line = row
      End Property

      Public Property Get Column()
        Column = col
      End Property

      Public Function ReadLine()
        Dim text
        Reading
        Fill
        text = held
        held = ""
        If text = "" Then Err.Raise 62
        Advance text
        If Right(text, 2) = Chr(13) & Chr(10) Then
          ReadLine = Left(text, Len(text) - 2)
        ElseIf Right(text, 1) = Chr(10) Then
          ReadLine = Left(text, Len(text) - 1)
        Else
          ReadLine = text
        End If
      End Function

      Public Function ReadAll()
        Dim rest
        Reading
        rest = held & PlyIrFileRead()
        held = ""
        If rest = "" Then Err.Raise 62
        Advance rest
        ReadAll = rest
      End Function

      Public Function Read(count)
        Read = Taken(count)
      End Function

      Public Sub Skip(count)
        Taken count
      End Sub

      Public Sub SkipLine()
        Reading
        Fill
        If held = "" Then Err.Raise 62
        Advance held
        held = ""
      End Sub

      Public Sub Write(text)
        Writing
        PlyIrFileWrite text
        Advance text
      End Sub

      Public Sub WriteLine(text)
        Writing
        PlyIrFileWrite text & Chr(13) & Chr(10)
        Advance text & Chr(13) & Chr(10)
      End Sub

      Public Sub WriteBlankLines(lines)
        Dim n
        Writing
        n = CLng(lines)
        If n < 0 Then Err.Raise 5
        Do While n > 0
          PlyIrFileWrite Chr(13) & Chr(10)
          row = row + 1
          col = 1
          n = n - 1
        Loop
      End Sub

      Public Sub Close()
        If opened Then PlyIrFileClose
        opened = False
      End Sub
    End Class

    Class {2}
      Private p, n

      Public Sub PlySet(path, name)
        p = path
        n = name
      End Sub

      Public Property Get Name()
        If n = "" Or n = "." Or n = ".." Then Err.Raise 5
        Name = n
      End Property

      Private Function Joined(name)
        Dim t
        t = p
        Do While Len(t) > 1
          If Right(t, 1) <> "\" And Right(t, 1) <> "/" Then Exit Do
          t = Left(t, Len(t) - 1)
        Loop
        If t = "." Then
          Joined = name
        ElseIf Right(t, 1) = "\" Or Right(t, 1) = "/" Then
          Joined = t & name
        Else
          Joined = t & "/" & name
        End If
      End Function

      Private Function Entries(kind)
        Dim c, names, i, child, o
        If kind = 2 Then
          Set c = New {4}
        Else
          Set c = New {5}
        End If
        names = PlyIrFileList(p)
        For i = 0 To UBound(names)
          child = Joined(names(i))
          If PlyIrFileKind(child) = kind Then
            If kind = 2 Then
              Set o = New {2}
            Else
              Set o = New {3}
            End If
            o.PlySet child, names(i)
            c.PlyAdd o
          End If
        Next
        Set Entries = c
      End Function

      Public Property Get Files()
        Set Files = Entries(1)
      End Property

      Public Property Get SubFolders()
        Set SubFolders = Entries(2)
      End Property

      Public Sub Delete(force)
        Dim names, i, child, inner
        If PlyIrFileKind(p) <> 2 Then Err.Raise 76
        names = PlyIrFileList(p)
        For i = 0 To UBound(names)
          child = Joined(names(i))
          If PlyIrFileKind(child) = 2 Then
            Set inner = New {2}
            inner.PlySet child, names(i)
            inner.Delete force
          Else
            PlyIrFileRemove child
          End If
        Next
        PlyIrFileRemoveDir p
      End Sub
    End Class

    Class {3}
      Private p, n

      Public Sub PlySet(path, name)
        p = path
        n = name
      End Sub

      Public Property Get Name()
        Name = n
      End Property

      Public Property Get Size()
        Dim s
        If PlyIrFileKind(p) <> 1 Then Err.Raise 53
        s = PlyIrFileSize(p)
        If s <= 2147483647 Then
          Size = CLng(s)
        Else
          Size = s
        End If
      End Property

      Public Sub Delete(force)
        If PlyIrFileKind(p) <> 1 Then Err.Raise 53
        PlyIrFileRemove p
      End Sub
    End Class

    Class {4}
      Private items(), n

      Private Sub Class_Initialize()
        n = 0
        ReDim items(3)
      End Sub

      Public Sub PlyAdd(o)
        If n > UBound(items) Then ReDim Preserve items(2 * n + 1)
        Set items(n) = o
        n = n + 1
      End Sub

      Public Property Get Count()
        Count = n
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

    Class {5}
      Private items(), n

      Private Sub Class_Initialize()
        n = 0
        ReDim items(3)
      End Sub

      Public Sub PlyAdd(o)
        If n > UBound(items) Then ReDim Preserve items(2 * n + 1)
        Set items(n) = o
        n = n + 1
      End Sub

      Public Property Get Count()
        Count = n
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
    """;

  /// <summary>
  /// The module with the classes of the file system added where the script creates one, and their
  /// names; the module itself and <see langword="null"/> where it creates none.
  /// </summary>
  /// <param name="module">The script as a classic module.</param>
  /// <param name="fileName">The script's file, which diagnostics of the classes would name.</param>
  /// <returns>The module and the names of the file system's class, the text stream's, and those of a folder, a file and the collections of each (#1942), if any.</returns>
  public static (VbaModule Module, (string System, string Stream, string[] Objects)? Classes) Added(VbaModule module, string fileName) {
    var (added, names) = VBScriptDictionary.AddedClasses(module, fileName, ProgId, _names, Source);
    return (added, names is [var system, var stream, .. var objects] ? (system, stream, objects) : null);
  }

}
