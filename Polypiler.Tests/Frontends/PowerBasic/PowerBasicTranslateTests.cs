using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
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

  [Test]
  public void SyntaxError_IsExitCode4()
    => Assert.That(this.Translate("PRINT 1 +\n").Status, Is.EqualTo(4));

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
