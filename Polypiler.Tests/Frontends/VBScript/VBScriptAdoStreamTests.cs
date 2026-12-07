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
/// <c>ADODB.Stream</c> as a text stream (#1924). Microsoft's ADO reference gives what each row expects;
/// Wine's msado15 has no <c>LoadFromFile</c>, so the rows run under cscript on Windows alone. In the
/// interpreter each runs against a fixed host whose directory holds <c>u8.txt</c>, the UTF-8 bytes of
/// <c>ab</c>, e acute, a line feed and <c>cd</c>, without a byte order mark.
/// </summary>
[TestFixture]
public sealed class VBScriptAdoStreamTests {

  private const string New = "Dim s\nSet s = CreateObject(\"ADODB.Stream\")\n";

  private static readonly byte[] _utf8 = [0x61, 0x62, 0xC3, 0xA9, 0x0A, 0x63, 0x64];

  /// <summary>The script and the lines Microsoft's cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The issue's lines: a UTF-8 file read whole, its line feed kept.
    new object[] { "Dim t, s\nSet s = CreateObject(\"ADODB.Stream\")\ns.Charset = \"UTF-8\"\ns.Open\ns.LoadFromFile(\"u8.txt\")\nt = s.ReadText\ns.Close\nWScript.Echo Len(t) & \"|\" & AscW(Mid(t, 3, 1)) & \"|\" & UBound(Split(t, Chr(10)))\n", "6|233|1" },
    // The defaults, State, TypeName, EOS, ReadText of a count and past the end, and ReadText 0.
    new object[] { New + "WScript.Echo s.Charset & \"|\" & s.Type & \"|\" & s.State & \"|\" & TypeName(s)\ns.Charset = \"utf-8\"\ns.Open\nWScript.Echo s.State\ns.LoadFromFile \"u8.txt\"\nWScript.Echo s.ReadText(2) & \"|\" & s.ReadText(0) & \"|\" & s.EOS\nWScript.Echo Len(s.ReadText(100))\nWScript.Echo s.EOS & \"|\" & s.ReadText & \"|\"\ns.Close\nWScript.Echo s.State\n", "Unicode|2|0|Stream\n1\nab||False\n4\nTrue||\n0" },
    // WriteText with and without adWriteLine, saved in UTF-8 and ISO 8859-1, read back.
    new object[] { New + "s.Charset = \"utf-8\"\ns.Open\ns.WriteText \"x\" & ChrW(233)\ns.WriteText \"y\", 1\ns.SaveToFile \"o.txt\", 2\ns.Close\ns.Open\ns.LoadFromFile \"o.txt\"\nt = s.ReadText\nWScript.Echo Left(t, 1) & AscW(Mid(t, 2, 1)) & Replace(Mid(t, 3), Chr(13) & Chr(10), \"|\") & Len(\"\")\ns.Close\ns.Charset = \"iso-8859-1\"\ns.Open\ns.WriteText ChrW(233)\ns.SaveToFile \"o.txt\", 2\ns.LoadFromFile \"o.txt\"\nWScript.Echo AscW(s.ReadText)\ns.Close\n", "x233y|0\n233" },
    // In memory, in the default Unicode; Echo writes a Boolean as -1, as cscript does.
    new object[] { New + "s.Open\ns.WriteText \"mem\"\nWScript.Echo s.EOS\ns.Close\n", "-1" },
    // Errors: a closed stream, Open twice, a missing file, an existing file without overwrite.
    new object[] { New + "On Error Resume Next\nx = s.EOS\nWScript.Echo Err.Number : Err.Clear\ns.Open\ns.Open\nWScript.Echo Err.Number : Err.Clear\ns.Charset = \"utf-8\"\ns.LoadFromFile \"no.txt\"\nWScript.Echo Err.Number : Err.Clear\ns.SaveToFile \"u8.txt\"\nWScript.Echo Err.Number : Err.Clear\ns.Close\n", "3704\n3705\n3002\n3004" },
    // Unicode is UTF-16 little-endian: a file without a mark read in pairs, the last odd byte dropped; the mark FF FE written.
    new object[] { New + "s.Charset = \"Unicode\"\ns.Open\ns.LoadFromFile \"u8.txt\"\nt = s.ReadText\nWScript.Echo Len(t) & \"|\" & Hex(AscW(Mid(t, 1, 1))) & Hex(AscW(Mid(t, 2, 1))) & Hex(AscW(Mid(t, 3, 1)))\ns.Close\ns.Open\ns.WriteText \"a\" & ChrW(8364)\ns.SaveToFile \"w.txt\", 2\ns.Close\ns.Charset = \"iso-8859-1\"\ns.Open\ns.LoadFromFile \"w.txt\"\nt = s.ReadText\nFor i = 1 To Len(t) : r = r & Hex(AscW(Mid(t, i, 1))) & \" \" : Next\nWScript.Echo r\ns.Close\n", "3|6261A9C3630A\nFF FE 61 0 AC 20 " }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    var seeded = host.Open("u8.txt", IrHostMode.Write);
    seeded.Write(_utf8);
    seeded.Close();
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output.TrimEnd('\n'), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints_OnWindows(string script, string expected) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's msado15 has no LoadFromFile; Microsoft's cscript on Windows is the reference.");
    var directory = Path.Combine(Path.GetTempPath(), $"vbs-ado-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    try {
      File.WriteAllBytes(Path.Combine(directory, "u8.txt"), _utf8);
      var path = Path.Combine(directory, "script.vbs");
      File.WriteAllText(path, script.Replace("\n", "\r\n", StringComparison.Ordinal));
      var start = CScriptHost.StartInfo(path);
      start.WorkingDirectory = directory;
      CScriptRun run;
      using (var process = Process.Start(start)!)
        run = CScriptHost.Finish(process, CScriptHost.DefaultTimeout);
      Assert.That((run.ExitCode, (run.Stdout + run.Stderr).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n')), Is.EqualTo((0, expected)));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>A UTF-8 file with a byte order mark: the mark is skipped; one written in UTF-8 has it.</summary>
  [Test]
  public void TheByteOrderMark_IsSkippedAndWritten() {
    var result = VBScriptFrontend.Import("t.vbs", New + "s.Charset = \"utf-8\"\ns.Open\ns.LoadFromFile \"b.txt\"\nWScript.Echo s.ReadText\ns.SaveToFile \"c.txt\"\ns.Close\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    var seeded = host.Open("b.txt", IrHostMode.Write);
    seeded.Write([0xEF, 0xBB, 0xBF, 0x7A]);
    seeded.Close();
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo("z\n"));
    Assert.That(host.Files["c.txt"], Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF, 0x7A }));
  }

  /// <summary>What the class does not take is refused by name.</summary>
  [TestCase(New + "s.Open\nWScript.Echo s.Position\n", "the member 'Position' of an ADODB.Stream")]
  [TestCase(New + "s.Open\nx = s.Read(4)\n", "the member 'Read' of an ADODB.Stream")]
  [TestCase(New + "s.Type = 1\n", "an ADODB.Stream of the type adTypeBinary")]
  [TestCase(New + "s.Charset = \"windows-1252\"\n", "the Charset 'windows-1252' of an ADODB.Stream")]
  [TestCase(New + "s.Open\nx = s.ReadText(-2)\n", "ReadText of a line (adReadLine)")]
  public void WhatTheClassDoesNotTake_IsRefusedByName(string script, string message)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>What the class takes, and what a class of the script names the same, is no refusal.</summary>
  [TestCase(New + "s.Type = 2\ns.Charset = \"Unicode\"\ns.Charset = \"ISO-8859-1\"\ns.Open\nx = s.ReadText(-1)\ns.Close\n")]
  [TestCase("Class P\n  Public Type, Charset\n  Public Function ReadText(n)\n    ReadText = n\n  End Function\nEnd Class\nDim holder\nSet holder = New P\nholder.Type = 1\nholder.Charset = \"x\"\nx = holder.ReadText(-2)\n" + New)]
  public void WhatTheClassTakes_IsNoRefusal(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics, Is.Empty);

  /// <summary>A class of the script with a member the stream lacks keeps it, and the built-ins of the files are no names of the script.</summary>
  [Test]
  public void TheScriptsOwnMembers_AreTaken_AndTheBuiltinsAreNot() {
    var result = VBScriptFrontend.Import("t.vbs", "Class P\n  Public Position\nEnd Class\nDim holder\nSet holder = New P\nholder.Position = 3\n" + New + "WScript.Echo holder.Position\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(VBScriptFrontend.Import("t.vbs", New + "x = PlyIrFileLoad(\"a\", 0)\n").Diagnostics, Is.Not.Empty);
  }

}
