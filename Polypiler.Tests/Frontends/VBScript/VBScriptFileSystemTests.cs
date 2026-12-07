using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Scripting.FileSystemObject</c> over the host's files (#1852). Microsoft's cscript is the
/// reference; a row Wine's cscript answers otherwise carries its value and runs under cscript on
/// Windows alone. Each script runs in the interpreter against a fixed host of its own, an empty
/// directory, and under cscript in a fresh temporary directory; both must leave it empty.
/// </summary>
[TestFixture]
public sealed class VBScriptFileSystemTests {

  private const string New = "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\n";

  /// <summary>A file <c>t.txt</c> of the text given, made with <c>Write</c>.</summary>
  private static string Made(string text) => New + $"Set f = fso.CreateTextFile(\"t.txt\")\nf.Write {text}\nf.Close\n";

  private const string Gone = "fso.DeleteFile \"t.txt\"\n";

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // Happy path: the line count of the issue, write, append and read back, every member.
    new object?[] { Made("\"a\" & (Chr(13) & Chr(10)) & \"b\" & (Chr(13) & Chr(10)) & \"c\"") + "Dim n\nSet f = fso.OpenTextFile(\"t.txt\", 1)\nDo Until f.AtEndOfStream\n  f.ReadLine : n = n + 1\nLoop\nf.Close\n" + Gone + "WScript.Echo n\n", "3", null },
    new object?[] { New + "Set f = fso.CreateTextFile(\"t.txt\")\nf.WriteLine \"one\"\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 8)\nf.Write \"two\"\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\")\nDim r\nr = f.ReadAll\nf.Close\n" + Gone + "WScript.Echo r = \"one\" & (Chr(13) & Chr(10)) & \"two\"\nWScript.Echo Replace(r, (Chr(13) & Chr(10)), \"|\")\n", "-1\none|two", null },
    new object?[] { Made("\"x\"") + "WScript.Echo fso.FileExists(\"t.txt\") & fso.FolderExists(\"t.txt\") & fso.FileExists(\".\") & fso.FolderExists(\".\") & fso.FileExists(\"no.txt\") & fso.FolderExists(\"no\")\n" + Gone + "WScript.Echo fso.FileExists(\"t.txt\")\n", "TrueFalseFalseTrueFalseFalse\n0", null },
    new object?[] { New + "Set f = fso.CreateTextFile(\"t.txt\", True)\nWScript.Echo TypeName(fso) & \" \" & TypeName(f) & \" \" & IsObject(f)\nf.WriteLine\nf.WriteLine 5\nf.WriteBlankLines 2\nf.Write \"end\"\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 1, False, 0)\nWScript.Echo Replace(f.ReadAll, (Chr(13) & Chr(10)), \"|\")\nf.Close\n" + Gone, "FileSystemObject TextStream True\n|5|||end", null },
    new object?[] { Made("\"l1\" & (Chr(13) & Chr(10)) & \"l2\" & (Chr(13) & Chr(10)) & \"l3\" & (Chr(13) & Chr(10))") + "Set f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.ReadLine & \"+\" & Replace(f.ReadAll, (Chr(13) & Chr(10)), \"|\")\nf.Close\n" + Gone, "l1+l2|l3|", null },
    // The path functions, with both separators.
    new object?[] { New + "Dim p\nFor Each p In Array(\"C:\\a\\b.txt\", \"a/b.txt\", \"a\\b/c.d.e\", \"noext\", \"C:\\\", \"C:\\a\\\", \"\", \".x\", \"x.\", \"\\\\srv\\share\\f.t\", \"a//b\", \"C:\\a\")\n  WScript.Echo \"[\" & fso.GetFileName(p) & \"|\" & fso.GetExtensionName(p) & \"|\" & fso.GetBaseName(p) & \"|\" & fso.GetParentFolderName(p) & \"]\"\nNext\n",
      "[b.txt|txt|b|C:\\a]\n[b.txt|txt|b|a]\n[c.d.e|e|c.d|a\\b]\n[noext||noext|]\n[|||]\n[a||a|C:\\]\n[|||]\n[.x|x||]\n[x.||x|]\n[f.t|t|f|\\\\srv\\share]\n[b||b|a]\n[a||a|C:\\]", null },
    new object?[] { New + "WScript.Echo fso.BuildPath(\"a\", \"b\") & \"|\" & fso.BuildPath(\"a\\\", \"b\") & \"|\" & fso.BuildPath(\"a\", \"\\b\") & \"|\" & fso.BuildPath(\"a\\\", \"\\b\") & \"|\" & fso.BuildPath(\"a\", \"\") & \"|\" & fso.BuildPath(\"C:\", \"b\")\n", "a\\b|a\\b|a\\b|a\\b|a|C:b", "a\\b|a\\b|a\\b|a\\b|a\\|C:b" },
    new object?[] { New + "WScript.Echo fso.BuildPath(\"a/\", \"b\") & \"|\" & fso.BuildPath(\"a\", \"/b\") & \"|\" & fso.BuildPath(\"a/\", \"/b\")\n", "a/b|a/b|a/b", "a/\\b|a\\/b|a/\\/b" },
    // Errors: a missing file, an existing file without overwrite, a read past the end, the wrong direction, a use after Close.
    new object?[] { New + "On Error Resume Next\nSet f = fso.OpenTextFile(\"no.txt\", 1)\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nSet f = fso.OpenTextFile(\"no.txt\", 8)\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.OpenTextFile(\"no.txt\", 2, False)\nWScript.Echo Err.Number : Err.Clear\nfso.DeleteFile \"no.txt\"\nWScript.Echo Err.Number & fso.FileExists(\"no.txt\") : Err.Clear\nSet f = fso.OpenTextFile()\nWScript.Echo Err.Number : Err.Clear\n", "53 File not found\n53\n53\n53False\n450", null },
    new object?[] { Made("\"keep\"") + "On Error Resume Next\nSet f = fso.CreateTextFile(\"t.txt\", False)\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.ReadAll\nf.Close\n" + Gone, "58 File already exists\nkeep", null },
    new object?[] { Made("\"only\"") + "On Error Resume Next\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.ReadLine\nDim r\nr = f.ReadLine\nWScript.Echo Err.Number : Err.Clear\nr = f.ReadAll\nWScript.Echo Err.Number & f.AtEndOfStream : Err.Clear\nf.Write \"x\"\nWScript.Echo Err.Number : Err.Clear\nf.Close\n" + Gone, "only\n62\n62True\n54", null },
    new object?[] { Made("\"\"") + "On Error Resume Next\nSet f = fso.OpenTextFile(\"t.txt\")\nf.ReadLine\nWScript.Echo Err.Description : Err.Clear\nf.Write \"x\"\nWScript.Echo Err.Description : Err.Clear\nf.Close\n" + Gone, "Input past end of file\nBad file mode", "Unknown runtime error\nUnknown runtime error" },
    new object?[] { New + "On Error Resume Next\nSet f = fso.CreateTextFile(\"t.txt\")\nDim r\nr = f.ReadLine\nWScript.Echo Err.Number : Err.Clear\nr = f.ReadAll\nWScript.Echo Err.Number : Err.Clear\nr = f.AtEndOfStream\nWScript.Echo Err.Number : Err.Clear\nf.Close\nf.Close\nWScript.Echo Err.Number : Err.Clear\nr = f.ReadLine\nWScript.Echo Err.Number : Err.Clear\nr = f.AtEndOfStream\nWScript.Echo Err.Number : Err.Clear\n" + Gone, "54\n54\n54\n0\n54\n91", "54\n54\n54\n0\n54\n54" },
    new object?[] { New + "On Error Resume Next\nSet f = fso.CreateTextFile(\"t.txt\")\nf.Close\nf.Write \"x\"\nWScript.Echo Err.Number : Err.Clear\nf.WriteLine \"x\"\nWScript.Echo Err.Number : Err.Clear\n" + Gone, "91\n91", "-2147467259\n-2147467259" },
    new object?[] { New + "On Error Resume Next\nSet f = fso.OpenTextFile(\"t.txt\", 3, True)\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.OpenTextFile(\"t.txt\", 0, True)\nWScript.Echo Err.Number & fso.FileExists(\"t.txt\") : Err.Clear\nSet f = fso.OpenTextFile(\".\", 1)\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nSet f = fso.CreateTextFile(\".\", False)\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.CreateTextFile(\".\")\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.CreateTextFile(\"t.txt\")\nf.WriteBlankLines -1\nWScript.Echo Err.Number : Err.Clear\nf.Close\n" + Gone, "5\n5False\n70 Permission denied\n70\n70\n5", "5\n5False\n70 Permission denied\n58\n70\n5" },
    // Boundaries: an empty file, a last line without its terminator, WriteBlankLines 0, lines that end at a lone CR or LF.
    new object?[] { Made("\"\"") + "On Error Resume Next\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.AtEndOfStream\nDim r\nr = f.ReadAll\nWScript.Echo Err.Number & \"[\" & r & \"]\" : Err.Clear\nr = f.ReadLine\nWScript.Echo Err.Number : Err.Clear\nf.Close\n" + Gone, "-1\n62[]\n62", null },
    new object?[] { New + "Set f = fso.CreateTextFile(\"t.txt\")\nf.WriteBlankLines 0\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.AtEndOfStream\nf.Close\n" + Gone, "-1", null },
    new object?[] { Made("\"a\" & Chr(10) & \"b\" & Chr(13) & \"c\" & (Chr(13) & Chr(10)) & \"d\"") + "Set f = fso.OpenTextFile(\"t.txt\", 1)\nDo Until f.AtEndOfStream\n  WScript.Echo \"[\" & Replace(f.ReadLine, Chr(13), \"<CR>\") & \"]\"\nLoop\nf.Close\n" + Gone, "[a]\n[b<CR>c]\n[d]", null },
    // Equivalence: modes 1, 2 and 8, create True and False, overwrite True and False, ReadLine after AtEndOfStream.
    new object?[] { Made("\"old\" & (Chr(13) & Chr(10))") + "Set f = fso.OpenTextFile(\"t.txt\", 2)\nf.Write \"new\"\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 8, False)\nf.Write \"er\"\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 1)\nWScript.Echo f.ReadAll\nf.Close\nSet f = fso.CreateTextFile(\"t.txt\", True)\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.AtEndOfStream\nf.Close\n" + Gone, "newer\n-1", null },
    new object?[] { New + "Set f = fso.OpenTextFile(\"r.txt\", 1, True)\nWScript.Echo fso.FileExists(\"r.txt\") & f.AtEndOfStream\nf.Close\nSet f = fso.OpenTextFile(\"a.txt\", 8, True)\nf.Write \"z\"\nf.Close\nSet f = fso.OpenTextFile(\"w.txt\", 2, True)\nf.Write \"y\"\nf.Close\nSet f = fso.OpenTextFile(\"a.txt\")\nWScript.Echo f.ReadAll\nf.Close\nSet f = fso.OpenTextFile(\"w.txt\")\nWScript.Echo f.ReadAll\nf.Close\nfso.DeleteFile \"r.txt\"\nfso.DeleteFile \"a.txt\"\nfso.DeleteFile \"w.txt\", True\n", "TrueTrue\nz\ny", null },
    new object?[] { Made("\"p\" & (Chr(13) & Chr(10)) & \"q\"") + "Set f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.AtEndOfStream & f.AtEndOfStream & f.ReadLine & f.AtEndOfStream & f.ReadLine & f.AtEndOfStream\nf.Close\n" + Gone, "FalseFalsepFalseqTrue", null },
    // The objects passed to a procedure and held in its locals, a class of the script with the name of the frontend's, and a dictionary beside them.
    new object?[] { "Class PlyFileSystem\n  Public Line\nEnd Class\nDim o, d\nSet o = New PlyFileSystem\no.Line = 4\nSet d = CreateObject(\"Scripting.Dictionary\")\n" + New + "Sub Save(fs, name, text)\n  Dim s\n  Set s = fs.CreateTextFile(name)\n  s.Write text\n  s.Close\nEnd Sub\nFunction Load(fs, name)\n  Dim s\n  Set s = fs.OpenTextFile(name)\n  Load = s.ReadAll\n  s.Close\nEnd Function\nSave fso, \"t.txt\", \"saved\"\nd(\"k\") = Load(fso, \"t.txt\")\nWScript.Echo TypeName(o) & o.Line & \" \" & TypeName(fso) & \" \" & d(\"k\")\n" + Gone, "PlyFileSystem4 FileSystemObject saved", null },
    new object?[] { "Sub T()\n  Dim fs, s, n\n  Set fs = CreateObject(\"Scripting.FileSystemObject\")\n  Set s = fs.CreateTextFile(\"t.txt\")\n  s.WriteLine \"x\"\n  s.WriteLine \"y\"\n  s.Close\n  Set s = fs.OpenTextFile(\"t.txt\")\n  Do While Not s.AtEndOfStream\n    n = n & s.ReadLine\n  Loop\n  s.Close\n  fs.DeleteFile \"t.txt\"\n  WScript.Echo n & fs.GetBaseName(\"t.txt\")\nEnd Sub\nT\n", "xyt", null },
    // Read across a line end, mixed with ReadLine, ReadAll and AtEndOfStream; at the end, of 0, of a negative count, of a text (#1939).
    new object?[] { Made("\"ab\" & (Chr(13) & Chr(10)) & \"cd\" & Chr(10) & \"ef\"") + "Dim x\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo \"[\" & f.Read(1) & \"]\"\nWScript.Echo \"[\" & Replace(Replace(f.Read(3), Chr(13), \"\\r\"), Chr(10), \"\\n\") & \"]\"\nWScript.Echo \"[\" & f.ReadLine & \"]\" & f.AtEndOfStream\nWScript.Echo \"[\" & f.Read(5) & \"]\" & f.AtEndOfStream\nOn Error Resume Next\nx = f.Read(1)\nWScript.Echo Err.Number : Err.Clear\nx = f.Read(0)\nWScript.Echo Err.Number & \"[\" & x & \"]\" : Err.Clear\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\")\nx = f.Read(-1)\nWScript.Echo Err.Number : Err.Clear\nWScript.Echo \"[\" & f.Read(\"2\") & \"]\" & f.AtEndOfStream\nWScript.Echo Replace(Replace(f.ReadAll, Chr(13), \"\\r\"), Chr(10), \"\\n\")\nf.Close\n" + Gone,
      "[a]\n[b\\r\\n]\n[cd]False\n[ef]True\n62\n0[]\n5\n[ab]False\n\\r\\ncd\\nef", null },
    // Read of an empty file, and on a stream opened to write.
    new object?[] { Made("\"\"") + "Dim x\nOn Error Resume Next\nSet f = fso.OpenTextFile(\"t.txt\")\nx = f.Read(1)\nWScript.Echo Err.Number : Err.Clear\nf.Close\nSet f = fso.CreateTextFile(\"t.txt\")\nx = f.Read(1)\nWScript.Echo Err.Number : Err.Clear\nf.Close\n" + Gone, "62\n54", null },
    // Line, Column, AtEndOfLine, Skip and SkipLine, which Wine's scrrun has not, as Microsoft's VBScript reference describes them.
    new object?[] { Made("\"ab\" & (Chr(13) & Chr(10)) & \"cd\" & Chr(10) & \"ef\"") + "Dim x\nSet f = fso.OpenTextFile(\"t.txt\")\nWScript.Echo f.Line & \",\" & f.Column & \",\" & f.AtEndOfLine\nx = f.Read(2)\nWScript.Echo f.Line & \",\" & f.Column & \",\" & f.AtEndOfLine\nf.SkipLine\nWScript.Echo f.Line & \",\" & f.Column\nf.Skip 1\nWScript.Echo f.ReadLine & \"|\" & f.Line & \",\" & f.Column\nf.Skip 1\nWScript.Echo f.Read(1) & \"|\" & f.Line & \",\" & f.Column & \",\" & f.AtEndOfLine & f.AtEndOfStream\nOn Error Resume Next\nf.SkipLine\nWScript.Echo Err.Number : Err.Clear\nf.Skip 1\nWScript.Echo Err.Number : Err.Clear\nf.Skip -1\nWScript.Echo Err.Number : Err.Clear\nf.Close\n" + Gone,
      "1,1,False\n1,3,True\n2,1\nd|3,1\nf|3,3,TrueTrue\n62\n62\n5", "error 445, Object doesn't support this action" },
    new object?[] { New + "Set f = fso.CreateTextFile(\"t.txt\")\nf.Write \"ab\"\nWScript.Echo f.Line & \",\" & f.Column\nf.WriteLine \"c\"\nWScript.Echo f.Line & \",\" & f.Column\nf.WriteBlankLines 2\nWScript.Echo f.Line & \",\" & f.Column\nf.Close\n" + Gone, "1,3\n2,1\n4,1", "error 445, Object doesn't support this action" },
    // The corpus's form: SkipLine in a loop that drops lines 2 and 3 of five.
    new object?[] { Made("\"1\" & Chr(10) & \"2\" & Chr(10) & \"3\" & Chr(10) & \"4\" & Chr(10) & \"5\"") + "Dim n, out\nSet f = fso.OpenTextFile(\"t.txt\", 1, False)\nn = 1\nDo Until f.AtEndOfStream\n  If n = 2 Then\n    f.SkipLine\n    f.SkipLine\n    n = n + 2\n  Else\n    out = out & f.ReadLine\n    n = n + 1\n  End If\nLoop\nf.Close\n" + Gone + "WScript.Echo out\n", "145", "error 445, Object doesn't support this action" },
    // Folders and files (#1942): make, list, size and delete; TypeName of each object.
    new object?[] { "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nDim d, x\nSet d = fso.CreateFolder(\"d\")\nWScript.Echo TypeName(d) & \" \" & d.Name\nSet f = fso.CreateTextFile(\"d/b.txt\")\nf.Write \"hello\"\nf.Close\nSet f = fso.CreateTextFile(\"d/a.txt\")\nf.Close\nfso.CreateFolder \"d/e\"\nSet d = fso.GetFolder(\"d\")\nWScript.Echo TypeName(d.Files) & \" \" & TypeName(d.SubFolders) & \" \" & d.Files.Count & \" \" & d.SubFolders.Count\nFor Each x In d.Files\n  WScript.Echo TypeName(x) & \" \" & x.Name & \" \" & x.Size & \" \" & TypeName(x.Size)\nNext\nFor Each x In d.SubFolders\n  WScript.Echo TypeName(x) & \" \" & x.Name & \" \" & x.Files.Count\nNext\nWScript.Echo fso.GetFolder(\".\").SubFolders.Count\nfso.DeleteFolder \"d\"\nWScript.Echo fso.FolderExists(\"d\")\n", "Folder d\nFiles Folders 2 1\nFile a.txt 0 Long\nFile b.txt 5 Long\nFolder e 0\n1\n0", null },
    // GetFile and the Delete of a file and of a folder, nested folders deleted at once.
    new object?[] { "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nDim d\nfso.CreateFolder \"d\"\nfso.CreateFolder \"d/e\"\nfso.CreateFolder \"d/e/g\"\nSet f = fso.CreateTextFile(\"d/e/g/b.txt\")\nf.Write \"hello\"\nf.Close\nSet f = fso.CreateTextFile(\"d/a.txt\")\nf.Close\nSet f = fso.GetFile(\"d/a.txt\")\nWScript.Echo TypeName(f) & \" \" & f.Name & \" \" & f.Size\nf.Delete\nWScript.Echo fso.FileExists(\"d/a.txt\") & fso.GetFile(\"d/e/g/b.txt\").Size\nfso.GetFolder(\"d/e\").Delete\nWScript.Echo fso.FolderExists(\"d/e\") & fso.FolderExists(\"d\")\nfso.GetFolder(\"d\").Delete True\nWScript.Echo fso.FolderExists(\"d\")\n", "File a.txt 0\nFalse5\nFalseTrue\n0", null },
    // An empty folder: no files, no folders, a For Each that runs no time; the corpus's IsDirEmpty.
    new object?[] { "Function IsDirEmpty(path)\n  IsDirEmpty = False\n  Set objFSO = CreateObject(\"Scripting.FileSystemObject\")\n  Set objFolder = objFSO.GetFolder(path)\n  If objFolder.Files.Count = 0 And objFolder.SubFolders.Count = 0 Then\n    IsDirEmpty = True\n  End If\nEnd Function\nDim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nDim x, n\nfso.CreateFolder \"d\"\nWScript.Echo IsDirEmpty(\"d\")\nn = 0\nFor Each x In fso.GetFolder(\"d\").Files\n  n = n + 1\nNext\nFor Each x In fso.GetFolder(\"d\").SubFolders\n  n = n + 1\nNext\nWScript.Echo n\nfso.CreateFolder \"d/e\"\nWScript.Echo IsDirEmpty(\"d\")\nfso.DeleteFolder \"d\", False\n", "-1\n0\n0", null },
    // Errors cscript and Wine's agree on: a folder or file that exists, a folder or file missing, a folder that is a file.
    new object?[] { "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nOn Error Resume Next\nDim d\nfso.CreateFolder \"d\"\nfso.CreateFolder \"d\"\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nSet f = fso.CreateTextFile(\"t.txt\")\nf.Close\nfso.CreateFolder \"t.txt\"\nWScript.Echo Err.Number : Err.Clear\nSet d = fso.GetFolder(\"no\")\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nSet d = fso.GetFolder(\"t.txt\")\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.GetFile(\"no.txt\")\nWScript.Echo Err.Number & \" \" & Err.Description : Err.Clear\nfso.DeleteFolder \"d\"\nfso.DeleteFile \"t.txt\"\nWScript.Echo Err.Number & fso.FolderExists(\"d\") : Err.Clear\n", "58 File already exists\n58\n76 Path not found\n76\n53 File not found\n0False", null },
    // Errors Wine's cscript answers otherwise: a missing parent, a file that is a folder, a folder to delete
    // that is missing; a folder to delete that is a file stays, without an error.
    new object?[] { "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nOn Error Resume Next\nDim d\nfso.CreateFolder \"m/n\"\nWScript.Echo Err.Number : Err.Clear\nfso.CreateFolder \"d\"\nSet f = fso.GetFile(\"d\")\nWScript.Echo Err.Number : Err.Clear\nfso.DeleteFolder \"no\"\nWScript.Echo Err.Number : Err.Clear\nSet f = fso.CreateTextFile(\"t.txt\")\nf.Close\nfso.DeleteFolder \"t.txt\"\nWScript.Echo Err.Number & fso.FileExists(\"t.txt\") : Err.Clear\nfso.DeleteFile \"t.txt\"\nfso.DeleteFolder \"d\"\n", "76\n53\n76\n0True", "-2147024893\n-2147467259\n53\n0True" },
    // A folder and a file deleted already: their members raise as cscript's do.
    new object?[] { "Dim fso, f\nSet fso = CreateObject(\"Scripting.FileSystemObject\")\nOn Error Resume Next\nDim d, n\nfso.CreateFolder \"d\"\nSet f = fso.CreateTextFile(\"d/t.txt\")\nf.Close\nSet f = fso.GetFile(\"d/t.txt\")\nSet d = fso.GetFolder(\"d\")\nf.Delete\nf.Delete\nWScript.Echo Err.Number : Err.Clear\nn = f.Size\nWScript.Echo Err.Number : Err.Clear\nd.Delete\nd.Delete\nWScript.Echo Err.Number & fso.FolderExists(\"d\") : Err.Clear\n", "53\n53\n76False", null },
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo((cscript, 0)));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScript(script), Is.EqualTo((0, cscript, 0)));
  }

  /// <summary>A member the classes do not take, a format but ANSI and another ProgID are refused by name.</summary>
  [TestCase(New + "WScript.Echo fso.GetFile(\"t.txt\").DateLastModified\n", "the member 'DateLastModified' of a FileSystemObject or a TextStream")]
  [TestCase(New + "WScript.Echo fso.GetFolder(\".\").Path\n", "the member 'Path' of a FileSystemObject or a TextStream")]
  [TestCase(New + "fso.CopyFile \"a\", \"b\"\n", "the member 'CopyFile' of a FileSystemObject or a TextStream")]
  [TestCase(New + "fso.MoveFile \"a\", \"b\"\n", "the member 'MoveFile' of a FileSystemObject or a TextStream")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, -1)\n", "OpenTextFile of a Unicode file")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, True)\n", "OpenTextFile of a Unicode file")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, vbTrue)\n", "OpenTextFile of a Unicode file")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, -2)\n", "OpenTextFile with TristateUseDefault")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, vbUseDefault)\n", "OpenTextFile with TristateUseDefault")]
  [TestCase(New + "Dim u\nu = 0\nSet f = fso.OpenTextFile(\"t.txt\", 1, False, u)\n", "OpenTextFile of a format that is no literal of ANSI")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, -3)\n", "OpenTextFile of a format that is no literal of ANSI")]
  [TestCase(New + "Set f = fso.OpenTextFile(\"t.txt\", 1, False, +1)\n", "OpenTextFile of a format that is no literal of ANSI")]
  [TestCase(New + "fso.CreateTextFile \"t.txt\", True, True\n", "CreateTextFile of a Unicode file")]
  [TestCase(New + "Dim d\nSet d = CreateObject(\"Scripting.Dictionary\")\nSet f = CreateObject(\"WScript.Shell\")\n", "CreateObject(\"WScript.Shell\")")]
  public void WhatTheClassesDoNotTake_IsRefusedByName(string script, string message) => Refused(script, VBScriptFrontend.UnsupportedConstructCode, message);

  /// <summary>The built-ins of the host's files are no names of the script.</summary>
  [TestCase(New + "PlyIrFileClose\n", "PlyIrFileClose")]
  [TestCase(New + "Dim k\nk = PlyIrFileKind(\".\")\n", "PlyIrFileKind")]
  [TestCase("PlyIrFileRemove \"t.txt\"\n", "PlyIrFileRemove")]
  [TestCase(New + "Dim k\nk = PlyIrFileList(\".\")\n", "PlyIrFileList")]
  [TestCase(New + "PlyIrFileMakeDir \"d\"\n", "PlyIrFileMakeDir")]
  [TestCase("Class C\n  Sub M()\n    PlyIrFileClose\n  End Sub\nEnd Class\n" + New, "PlyIrFileClose")]
  [TestCase("Class C\n  Function M()\n    M = PlyIrFileRead()\n  End Function\nEnd Class\n" + New, "PlyIrFileRead")]
  public void TheBuiltinsOfTheFiles_AreNoNamesOfTheScript(string script, string message) => Refused(script, VBScriptFrontend.UnresolvedSymbolCode, message);

  /// <summary>A member of a class of the script that cscript's objects have too is the script's own, and a format of ANSI is taken in each spelling.</summary>
  [TestCase("Class Page\n  Public Line\n  Public Sub Skip()\n  End Sub\nEnd Class\nDim p\nSet p = New Page\np.Line = 2\np.Skip\n" + New + "WScript.Echo p.Line\n", "2")]
  [TestCase("Class Store\n  Public Function OpenTextFile(a, b, c, d)\n    OpenTextFile = d\n  End Function\nEnd Class\nDim s\nSet s = New Store\n" + New + "WScript.Echo s.OpenTextFile(1, 2, 3, -1)\n", "-1")]
  [TestCase(New + "Set f = fso.CreateTextFile(\"t.txt\", True, False)\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 1, False, 0)\nWScript.Echo \"\" & f.AtEndOfStream\nf.Close\nSet f = fso.OpenTextFile(\"t.txt\", 1, False, False)\nf.Close\n" + Gone, "True")]
  public void TheScriptsOwnMembersAndAnsi_AreTaken(string script, string expected) => Assert.That(Run(script), Is.EqualTo((expected, 0)));

  /// <summary>
  /// The name of a folder reached as <c>.</c>, <c>..</c> or a drive's root is that of the host's absolute
  /// path, which the IR's host does not give: it raises 5, where cscript gives the name (#1942).
  /// </summary>
  [TestCase(".")]
  [TestCase("..")]
  [TestCase("C:\\")]
  public void TheNameOfAFolderWithoutOne_Raises5(string path) {
    var script = New + $"On Error Resume Next\nDim n\nn = fso.GetFolder(\"{path}\").Name\nWScript.Echo Err.Number & \"[\" & n & \"]\"\n";
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    host.AddDirectory(path);
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo("5[]\n"));
  }

  /// <summary>A file the script leaves open is the host's to close; its text is written all the same in the interpreter.</summary>
  [Test]
  public void AFileLeftOpen_KeepsWhatWasWritten() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var result = VBScriptFrontend.Import("t.vbs", New + "Set f = fso.CreateTextFile(\"t.txt\")\nf.Write \"x\"\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Files.Keys, Is.EqualTo(new[] { "t.txt" }));
    Assert.That(host.Files["t.txt"], Is.EqualTo("x"u8.ToArray()));
  }

  /// <summary>An error the script does not handle ends it with the error's number.</summary>
  [Test]
  public void AnErrorNotHandled_EndsTheScript() {
    var result = VBScriptFrontend.Import("t.vbs", New + "Set f = fso.OpenTextFile(\"no.txt\")\nWScript.Echo \"never\"\n");
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.That(() => IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main"), Throws.InstanceOf<IrException>());
    Assert.That(host.Output, Is.Empty);
  }

  private static void Refused(string script, string code, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.One.Matches<(string Code, string Message)>(
      diagnostic => diagnostic.Code == code && diagnostic.Message.Contains(message, StringComparison.Ordinal)));
  }

  /// <summary>The lines the script writes, run in the interpreter against an empty directory, and the count of files it leaves there.</summary>
  private static (string Output, int Left) Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    return (host.Output.TrimEnd('\n'), host.Files.Count);
  }

  /// <summary>cscript's exit code, its output, one line each, under en-US, and the count of files it leaves in its fresh directory; ignored where no cscript runs.</summary>
  private static (int Exit, string Output, int Left) CScript(string source) {
    var directory = Path.Combine(Path.GetTempPath(), $"vbs-files-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    try {
      var path = Path.Combine(directory, "script.vbs");
      File.WriteAllText(path, source.Replace("\n", "\r\n", StringComparison.Ordinal));
      var start = CScriptHost.StartInfo(path);
      start.WorkingDirectory = directory;
      Process process;
      try {
        process = Process.Start(start)!;
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Ignore("No cscript runs on this host.");
        throw;
      }

      CScriptRun run;
      using (process)
        run = CScriptHost.Finish(process, CScriptHost.DefaultTimeout);
      if (run.TimedOut)
        Assert.Fail(CScriptHost.TimeoutMessage(run, source));
      var output = (run.Stdout + run.Stderr).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
      var lines = output.Split('\n').Where(text => !text.Contains("pci id", StringComparison.Ordinal) && !text.Contains("MESA", StringComparison.Ordinal));
      return (run.ExitCode, string.Join("\n", lines), Directory.GetFiles(directory).Length - 1);
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
