using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.IR;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>polypiler translate --from powerbasic</c> (#2348): the files a program includes are found beside
/// it as DOS finds them, a refusal ends with the exit code of its diagnostic, and the C# of every
/// fixture program prints what PowerBASIC prints.
/// </summary>
[TestFixture]
public sealed class PowerBasicTranslateTests {

  private DirectoryInfo _workspace = null!;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-powerbasic-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace.Delete(recursive: true);

  private (int Status, string Error, string? CSharp) Translate(string program, IReadOnlyDictionary<string, string>? files = null) {
    foreach (var (name, text) in files ?? new Dictionary<string, string>()) {
      var path = Path.Combine(this._workspace.FullName, name);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, text);
    }

    var source = Path.Combine(this._workspace.FullName, "PROG.BAS");
    File.WriteAllText(source, program);
    var output = Path.Combine(this._workspace.FullName, "out");
    using var error = new StringWriter();
    var status = Program.Run(["translate", source, "--from", "powerbasic", "--to", "csharp", "--output", output], TextWriter.Null, error);
    var generated = Directory.Exists(output) ? Directory.EnumerateFiles(output, "*.cs").SingleOrDefault() : null;
    return (status, error.ToString(), generated is null ? null : File.ReadAllText(generated));
  }

  [TestCase("INC.BI")]
  [TestCase("inc.bi")]
  [TestCase("SUB/INC.BI")]
  [TestCase("SUB/Inc.Bi")]
  public void Include_IsFoundBesideTheProgram_InAnyLetterCase(string onDisk) {
    var folder = onDisk.Contains('/') ? "SUB\\" : "";
    var (status, error, csharp) = this.Translate($"$INCLUDE \"{folder}INC.BI\"\nPRINT Twice%(2)\n", new Dictionary<string, string> {
      [onDisk.Contains('/') ? "SUB/" + Path.GetFileName(onDisk) : onDisk] = "FUNCTION Twice% (x%)\nTwice% = x% * 2\nEND FUNCTION\n"
    });
    Assert.That((status, error), Is.EqualTo((0, "")));
    Assert.That(csharp, Does.Contain("Twice"));
  }

  [Test]
  public void Include_ThatIsMissing_IsExitCode4_WithPLY1203() {
    var (status, error, csharp) = this.Translate("$INCLUDE \"GONE.BI\"\n");
    Assert.That((status, csharp), Is.EqualTo((4, (string?)null)));
    Assert.That(error, Does.Contain("PROG.BAS(1,1): error PLY1203: the $INCLUDE file 'GONE.BI' is not found"));
  }

  [Test]
  public void Include_InAFolderThatDoesNotExist_IsNotFound()
    => Assert.That(this.Translate("$INCLUDE \"NONE\\GONE.BI\"\n").Error, Does.Contain("PLY1203"));

  [Test]
  public void UnsupportedConstruct_IsExitCode3() {
    var (status, error, csharp) = this.Translate("SCREEN 12\n");
    Assert.That((status, csharp), Is.EqualTo((3, (string?)null)));
    Assert.That(error, Does.Contain("PROG.BAS(1,1): error PLY1201: PowerBASIC construct 'SCREEN' is not supported"));
  }

  [Test]
  public void Dialect_pb36_Translates() {
    var source = Path.Combine(this._workspace.FullName, "D.BAS");
    File.WriteAllText(source, "PRINT 1\n");
    var status = Program.Run(["translate", source, "--from", "powerbasic", "--pb-dialect", "pb36", "--to", "csharp", "--output", Path.Combine(this._workspace.FullName, "d")], TextWriter.Null, TextWriter.Null);
    Assert.That(status, Is.Zero);
  }

  [Test]
  public void Dialect_ThatIsUnknown_IsAUsageError() {
    var source = Path.Combine(this._workspace.FullName, "D.BAS");
    File.WriteAllText(source, "PRINT 1\n");
    using var error = new StringWriter();
    var status = Program.Run(["translate", source, "--from", "powerbasic", "--pb-dialect", "pb99", "--to", "csharp", "--output", Path.Combine(this._workspace.FullName, "d")], TextWriter.Null, error);
    Assert.That(status, Is.Not.Zero);
    Assert.That(error.ToString(), Does.Contain("unknown PowerBASIC dialect 'pb99'"));
  }

  /// <summary>
  /// A program and its <c>$INCLUDE</c> files are read a byte per character (#3976): PowerBASIC's strings
  /// are bytes, so the CP437 bytes 128 to 255 of a literal are the characters 128 to 255, never U+FFFD.
  /// A file that starts with UTF-8's byte order mark is read as UTF-8.
  /// </summary>
  [TestCase(new byte[0], "PRINT \"\xC9\"\n", "201", "205")]
  [TestCase(new byte[] { 0xEF, 0xBB, 0xBF }, "PRINT \"\u00C9\"\n", "201", "205")]
  public void Source_IsReadAByteToACharacter(byte[] mark, string program, string first, string included) {
    var bytes = mark.Concat(Bytes(mark.Length == 0, "$INCLUDE \"INC.BI\"\n" + program)).ToArray();
    File.WriteAllBytes(Path.Combine(this._workspace.FullName, "INC.BI"), Bytes(true, "PRINT \"\xCD\"\n"));
    File.WriteAllBytes(Path.Combine(this._workspace.FullName, "PROG.BAS"), bytes);
    var output = Path.Combine(this._workspace.FullName, "out");
    using var error = new StringWriter();
    var status = Program.Run(["translate", Path.Combine(this._workspace.FullName, "PROG.BAS"), "--from", "powerbasic", "--to", "csharp", "--output", output], TextWriter.Null, error);
    Assert.That((status, error.ToString()), Is.EqualTo((0, "")));
    var csharp = File.ReadAllText(Directory.EnumerateFiles(output, "*.cs").Single());
    Assert.That(csharp, Does.Not.Contain("\uFFFD").And.Not.Contain("\\uFFFD").IgnoreCase);
    Assert.That(Literal(csharp, (char)int.Parse(first)) && Literal(csharp, (char)int.Parse(included)), Is.True, csharp);
  }

  /// <summary>The text as bytes: a byte per character below 256, or UTF-8.</summary>
  private static byte[] Bytes(bool latin1, string text) => latin1 ? System.Text.Encoding.Latin1.GetBytes(text) : System.Text.Encoding.UTF8.GetBytes(text);

  /// <summary>Whether the C# holds the character, as itself or escaped.</summary>
  private static bool Literal(string csharp, char character)
    => csharp.Contains(character) || csharp.Contains($"\\u{(int)character:X4}", StringComparison.OrdinalIgnoreCase) || csharp.Contains($"\\x{(int)character:X2}", StringComparison.OrdinalIgnoreCase);

  /// <summary>The bytes a program writes to a file are the bytes of its source and of <c>CHR$</c>, read back the same (#3976).</summary>
  [Test, Category("EndToEnd")]
  public void CSharp_FileBytesAboveAscii_RoundTrip() {
    const string program = "OPEN \"B.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"\xC9\xCD\"; CHR$(187)\nCLOSE #1\nOPEN \"B.TXT\" FOR INPUT AS #1\nLINE INPUT #1, a$\nCLOSE #1\nOPEN \"C.TXT\" FOR OUTPUT AS #1\nPRINT #1, ASC(a$); ASC(MID$(a$, 2)); ASC(MID$(a$, 3)); LEN(a$)\nCLOSE #1\n";
    File.WriteAllBytes(Path.Combine(this._workspace.FullName, "PROG.BAS"), Bytes(true, program));
    var output = Path.Combine(this._workspace.FullName, "out");
    Assert.That(Program.Run(["translate", Path.Combine(this._workspace.FullName, "PROG.BAS"), "--from", "powerbasic", "--to", "csharp", "--output", output], TextWriter.Null, TextWriter.Null), Is.Zero);
    var build = Directory.CreateDirectory(Path.Combine(this._workspace.FullName, "run")).FullName;
    var built = HostFilesEndToEndTests.BuildProgram(File.ReadAllText(Directory.EnumerateFiles(output, "*.cs").Single()), build);
    var start = new ProcessStartInfo("dotnet", [built]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = build };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    Assert.That(File.ReadAllBytes(Path.Combine(build, "B.TXT")).Take(3), Is.EqualTo(new byte[] { 0xC9, 0xCD, 0xBB }));
    Assert.That(PowerBasicRun.Normalized(File.ReadAllText(Path.Combine(build, "C.TXT"))), Is.EqualTo(" 201  205  187  3"));
  }

  [Test]
  public void SyntaxError_IsExitCode4()
    => Assert.That(this.Translate("PRINT 1 +\n").Status, Is.EqualTo(4));

  /// <summary>A PowerBASIC string is bytes, and so are its standard streams (#3977).</summary>
  [Test]
  public void StandardStreams_AreAByteForACharacter()
    => Assert.That(PowerBasicRun.Module("T.BAS", "PRINT 1\n").StandardStreams, Is.EqualTo(IrTextEncoding.Latin1));

  /// <summary>Error path: a target that writes no standard stream refuses a program that prints, by name (#3977).</summary>
  [Test]
  public void StandardStreams_OfATargetWithoutBytes_AreRefused() {
    var source = Path.Combine(this._workspace.FullName, "PROG.BAS");
    File.WriteAllText(source, "PRINT 1\n");
    using var error = new StringWriter();
    var status = Program.Run(["translate", source, "--from", "powerbasic", "--to", "vbscript", "--output", Path.Combine(this._workspace.FullName, "vbs")], TextWriter.Null, error);
    Assert.That(status, Is.EqualTo(3));
    Assert.That(error.ToString(), Does.StartWith("polypiler: error PLY0104: standard streams of a byte per character (latin1) cannot be written by the vbscript backend" + Environment.NewLine));
  }

  /// <summary>
  /// The interpreter, the oracle of the compiled C#, writes and reads the same bytes (#3997): <c>LINE INPUT</c>
  /// of <c>C9 CD</c> reads 201 and 205, and <c>PRINT CHR$(201); CHR$(205)</c> writes <c>C9 CD</c>.
  /// </summary>
  [Test]
  public void Interpreter_StandardStreamBytesAboveAscii_RoundTrip() {
    var module = PowerBasicRun.Module("T.BAS", "LINE INPUT a$\nPRINT ASC(a$); ASC(MID$(a$, 2)); LEN(a$)\nPRINT CHR$(201); CHR$(205)\n");
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInputBytes = [0xC9, 0xCD, 0x0A] };
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    Assert.That(PowerBasicRun.Normalized(System.Text.Encoding.Latin1.GetString(host.OutputBytes)), Is.EqualTo(" 201  205  2\n\u00C9\u00CD"));
    Assert.That(host.OutputBytes.Where(value => value >= 0x80), Is.EqualTo(new byte[] { 0xC9, 0xCD }));
  }

  /// <summary>
  /// <c>PRINT CHR$(201)</c> writes the byte <c>C9</c>, and <c>LINE INPUT</c> of the bytes <c>C9 CD</c> reads
  /// the characters 201 and 205, as the DOS program does (#3977).
  /// </summary>
  [Test, Category("EndToEnd")]
  public void CSharp_StandardStreamBytesAboveAscii_RoundTrip() {
    const string program = "LINE INPUT a$\nPRINT ASC(a$); ASC(MID$(a$, 2)); LEN(a$)\nPRINT CHR$(201); CHR$(205)\n";
    File.WriteAllBytes(Path.Combine(this._workspace.FullName, "PROG.BAS"), System.Text.Encoding.ASCII.GetBytes(program));
    var output = Path.Combine(this._workspace.FullName, "out");
    Assert.That(Program.Run(["translate", Path.Combine(this._workspace.FullName, "PROG.BAS"), "--from", "powerbasic", "--to", "csharp", "--output", output], TextWriter.Null, TextWriter.Null), Is.Zero);
    var build = Directory.CreateDirectory(Path.Combine(this._workspace.FullName, "run")).FullName;
    var built = HostFilesEndToEndTests.BuildProgram(File.ReadAllText(Directory.EnumerateFiles(output, "*.cs").Single()), build);
    var start = new ProcessStartInfo("dotnet", [built]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = build };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    process.StandardInput.BaseStream.Write([0xC9, 0xCD, 0x0A]);
    process.StandardInput.Close();
    using var bytes = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(bytes);
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    var text = System.Text.Encoding.Latin1.GetString(bytes.ToArray());
    Assert.That(PowerBasicRun.Normalized(text), Is.EqualTo(" 201  205  2\n\u00C9\u00CD"));
    Assert.That(bytes.ToArray().Where(value => value >= 0x80), Is.EqualTo(new byte[] { 0xC9, 0xCD }));
  }

  /// <summary>Every byte of a string reaches standard output from the scripts the program is translated to as well (#3977).</summary>
  [TestCase("javascript", "node", "import('./PROG.mjs').then(program => program.Main())")]
  [TestCase("python", "python3", "import prog; prog.main()")]
  [Category("EndToEnd")]
  public void Scripts_WriteEveryByte(string target, string tool, string start) {
    var run = this.RunScript(target, tool, start, "FOR i% = 128 TO 255\nPRINT CHR$(i%);\nNEXT\n", []);
    Assert.That(run, Is.EqualTo(Enumerable.Range(128, 128).Select(value => (byte)value)));
  }

  /// <summary><c>LINE INPUT</c> of the bytes <c>C9 CD</c> in JavaScript, the other target with files.</summary>
  [Test, Category("EndToEnd")]
  public void JavaScript_ReadsAByteForACharacter() {
    var run = this.RunScript("javascript", "node", "import('./PROG.mjs').then(program => program.Main())", "LINE INPUT a$\nPRINT ASC(a$); LEN(a$); a$;\n", [0xC9, 0xCD, 0x0A]);
    Assert.That(System.Text.Encoding.Latin1.GetString(run), Is.EqualTo(" 201  2 \u00C9\u00CD"));
  }

  /// <summary>The bytes a script translated from a program writes to standard output.</summary>
  private byte[] RunScript(string target, string tool, string start, string program, byte[] input) {
    var source = Path.Combine(this._workspace.FullName, "PROG.BAS");
    File.WriteAllText(source, program);
    var output = Path.Combine(this._workspace.FullName, target);
    using var problems = new StringWriter();
    Assert.That(Program.Run(["translate", source, "--from", "powerbasic", "--to", target, "--output", output], TextWriter.Null, problems), Is.Zero, problems.ToString());
    using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() && tool == "python3" ? "python" : tool, [tool == "node" ? "-e" : "-c", start]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = output })!;
    var error = process.StandardError.ReadToEndAsync();
    process.StandardInput.BaseStream.Write(input);
    process.StandardInput.Close();
    using var bytes = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(bytes);
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return bytes.ToArray();
  }

  /// <summary>The C# program chains to itself by the name it runs under, <c>files.dll</c>, and keeps its <c>COMMON</c> variables.</summary>
  [Test, Category("EndToEnd")]
  public void CSharp_ChainsToItself_ByItsOwnName() {
    const string chain = "COMMON stage%, msg$\nIF stage% = 0 THEN\n  stage% = 1 : msg$ = \"hello chain\"\n  PRINT \"first pass\"\n  CHAIN \"FILES.EXE\"\nEND IF\nPRINT \"second pass\"; stage%\nPRINT msg$\n";
    var source = LegalizedCSharp.Emit(PowerBasicRun.Module("T.BAS", chain)).Single().Content;
    var program = HostFilesEndToEndTests.BuildProgram(source, this._workspace.FullName);
    var start = new ProcessStartInfo("dotnet", [program]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = this._workspace.FullName };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    Assert.That(PowerBasicRun.Normalized(output), Is.EqualTo("first pass\nsecond pass 1\nhello chain"));
  }

  private static IEnumerable<TestCaseData> Programs()
    => new[] { "programs", "frontend", "files", "errors", "arrays", "input", "runtime", "strings", "gaps", "lowlevel", "numeric" }.SelectMany(folder => Directory.GetFiles(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "powerbasic", folder), "*.BAS").Order(StringComparer.Ordinal)
      .Select(file => new TestCaseData(file).SetName($"CSharp_PrintsWhatPowerBasicPrints({folder}/{Path.GetFileName(file)})")));

  /// <summary>The C# of a program, compiled and started as a process, prints what PowerBASIC prints.</summary>
  [TestCaseSource(nameof(Programs)), Category("EndToEnd")]
  public void CSharp_PrintsWhatPowerBasicPrints(string file) {
    var directory = Path.GetDirectoryName(file)!;
    var module = PowerBasicRun.Module(Path.GetFileName(file), File.ReadAllText(file), name => File.Exists(Path.Combine(directory, name)) ? File.ReadAllText(Path.Combine(directory, name)) : null);
    var source = LegalizedCSharp.Emit(module).Single().Content;
    var build = Directory.CreateDirectory(Path.Combine(this._workspace.FullName, Path.GetFileNameWithoutExtension(file))).FullName;
    var program = HostFilesEndToEndTests.BuildProgram(source, build);
    // The program's files are made in the directory it is built in, one of its own.
    // Its standard input is the .IN file beside it, or empty.
    var start = new ProcessStartInfo("dotnet", [program]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = build };
    using var process = Process.Start(start)!;
    var input = Path.ChangeExtension(file, ".IN");
    if (File.Exists(input))
      process.StandardInput.Write(File.ReadAllText(input));
    process.StandardInput.Close();
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    // A program PowerBASIC ends with a run-time error it does not handle exits with the code of its .EXIT file.
    var exit = Path.ChangeExtension(file, ".EXIT");
    var code = File.Exists(exit) ? int.Parse(File.ReadAllText(exit).Trim(), System.Globalization.CultureInfo.InvariantCulture) : 0;
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((code, "")));
    Assert.That(PowerBasicRun.Normalized(output), Is.EqualTo(PowerBasicRun.Normalized(File.ReadAllText(Path.ChangeExtension(file, ".expected")))));
  }

}
