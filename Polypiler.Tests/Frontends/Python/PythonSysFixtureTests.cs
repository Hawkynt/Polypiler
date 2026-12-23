using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>tests/fixtures/python/sys/sys_tool.py</c> (#1740): a command-line tool on <c>sys.argv</c>,
/// <c>print</c>, <c>sys.stdout</c>, <c>sys.stderr</c>, <c>sys.exit</c>, <c>sys.platform</c>,
/// <c>sys.maxsize</c> and <c>sys.version_info</c>. Its <c>main()</c> runs with each list of arguments
/// CPython 3.14 ran the script with, and must write what CPython wrote to each stream and end with its
/// status. A translation has no entry of its own: the module of each run gets one, <see cref="Entry"/>,
/// which ends the program on a <c>SystemExit</c> as CPython's interpreter ends a script.
/// </summary>
[TestFixture]
public sealed class PythonSysFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "sys");

  private static readonly string Source = Path.Combine(Directory, "sys_tool.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "sys_tool.golden.json");

  /// <summary>The lists of arguments, as the recording runs them.</summary>
  private static readonly string[][] _runs = [
    [],
    ["--count", "3", "x"],
    ["--upper", "hello world", "grüße", "--sep", "|", "a"],
    ["--exit", "bad"],
    ["--exit", "0"],
    ["--exit", "none"],
    ["--exit", "bare"],
    ["--exit", "3"],
    ["--count"],
    ["--count", "x"],
    ["a", "--exit", "7"]
  ];

  private sealed record Run(string[] Arguments, string Output, string Error, int Status);

  private static readonly Lazy<IrModule> _module = new(() => Entry(PythonFixture.Module(PythonFixture.Import("sys_tool.py", File.ReadAllText(Source).ReplaceLineEndings("\n")))));

  private static IrModule Imported => _module.Value;

  private static IReadOnlyList<Run> Recorded() {
    using var document = JsonDocument.Parse(File.ReadAllText(Recording));
    return [.. document.RootElement.GetProperty("runs").EnumerateArray().Select(run => new Run(
      [.. run.GetProperty("arguments").EnumerateArray().Select(argument => argument.GetString()!)],
      run.GetProperty("output").GetString()!, run.GetProperty("error").GetString()!, run.GetProperty("status").GetInt32()))];
  }

  /// <summary>
  /// The module with <c>PyEntry()</c>, which calls <c>main()</c> and, where a <c>SystemExit</c> leaves
  /// it, ends the process as CPython does: with 1 after writing the text of an exit with a <c>str</c>
  /// to standard error, otherwise with the code, 0 for <c>None</c>.
  /// </summary>
  private static IrModule Entry(IrModule module) {
    var exit = PySystemExit.Class;
    var e = new IrLocal("e", IrType.Object(exit.Type));
    IrExpr Field(IrField field) => new IrFieldLoad(new IrLocalRef(e), field);
    var ended = new IrBlock([
      If(Not(new IrIsNull(Field(exit.Text))), Block(
        new IrExprStmt(IrHost.Of(IrHostOp.WriteError, Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, Field(exit.Text), new IrStrConst("\n")))),
        new IrExprStmt(IrHost.Of(IrHostOp.Exit, Int32(1))))),
      new IrExprStmt(IrHost.Of(IrHostOp.Exit, Convert(IrType.I32, new IrCoalesce(Field(exit.Code), new IrConst(IrType.I64, 0)))))
    ]);
    var body = new IrBlock([
      new IrTry(new IrBlock([new IrExprStmt(new IrCall("main", IrType.Void, []))]), [new IrCatch(exit.Type, e, null, ended)], null),
      new IrReturn(null)
    ]);
    return module with { Functions = [.. module.Functions, new IrFunction("PyEntry", true, IrType.Void, [], [e], body)] };
  }

  private static void AgreesWithCPython(Func<string[], Run> run) {
    var mismatches = Recorded().Select(expected => (Expected: expected, Actual: run(expected.Arguments)))
      .Where(pair => (pair.Actual.Output, pair.Actual.Error, pair.Actual.Status) != (pair.Expected.Output, pair.Expected.Error, pair.Expected.Status))
      .Select(pair => $"[{string.Join(", ", pair.Expected.Arguments)}]: {Show(pair.Actual)}, CPython: {Show(pair.Expected)}")
      .ToList();
    Assert.That(mismatches, Is.Empty);
  }

  private static string Show(Run run) => $"{JsonSerializer.Serialize(run.Output)} {JsonSerializer.Serialize(run.Error)} {run.Status}";

  [Test]
  public void TheFixture_ImportsIntoIrTheVerifierAccepts() => Assert.That(IrVerifier.Verify(Imported), Is.Empty);

  [Test]
  public void TheRecording_BelongsToTheRuns()
    => Assert.That(Recorded().Select(run => string.Join("\u0000", run.Arguments)), Is.EqualTo(_runs.Select(run => string.Join("\u0000", run))));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython(arguments => {
    var host = new FixedHost(arguments, new Dictionary<string, string>());
    var status = 0;
    try {
      IrInterpreter.InstantiateHosted(Imported, host).Call("PyEntry", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return new Run(arguments, host.Output, host.Error, status);
  });

  [TestCase("windows", "win32")]
  [TestCase("darwin", "darwin")]
  [TestCase("other", "other")]
  public void ThePlatform_IsCPythonsName(string host, string expected) {
    var module = PythonSnippet.Module("import sys\n\ndef f() -> str:\n    return sys.platform\n");
    Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>(), host)).Call("f", []), Is.EqualTo(expected));
  }

  [TestCase("csharp")]
  [TestCase("javascript")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-sys-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  [Test, Category("EndToEnd")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var source = LegalizedCSharp.Emit(Imported).Single().Content + "\npublic static class PolypilerEntry {\n  public static void Main() { sys_tool.PyEntry(); }\n}\n";
    var build = System.IO.Directory.CreateTempSubdirectory("polypiler-python-sys-build-").FullName;
    try {
      var program = Polypiler.Tests.IR.HostFilesEndToEndTests.BuildProgram(source, build);
      AgreesWithCPython(arguments => Started("dotnet", [program, .. arguments], arguments));
    } finally {
      System.IO.Directory.Delete(build, true);
    }
  }

  [Test, Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_DoesWhatCPythonDid() {
    var source = LegalizedJavaScript.Emit(Imported, JavaScriptProfile.Parse("es2022", "esm")).Single().Content;
    var build = System.IO.Directory.CreateTempSubdirectory("polypiler-python-sys-build-").FullName;
    try {
      File.WriteAllText(Path.Combine(build, "sys_tool.mjs"), source + "\nPyEntry();\n");
      AgreesWithCPython(arguments => Started("node", [Path.Combine(build, "sys_tool.mjs"), .. arguments], arguments));
    } finally {
      System.IO.Directory.Delete(build, true);
    }
  }

  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonDoesToday() {
    var interpreter = PythonOracle.Interpreter;
    AgreesWithCPython(arguments => Started(interpreter, ["-I", "-B", "-X", "utf8", Source, .. arguments], arguments, Directory, program: "sys_tool.py"));
  }

  /// <summary>A run of a program: what it wrote to each stream, its lines ended as on Linux, and its status.</summary>
  private static Run Started(string runtime, IEnumerable<string> arguments, string[] given, string? directory = null, string? program = null) {
    var start = new ProcessStartInfo(runtime) {
      WorkingDirectory = directory ?? Environment.CurrentDirectory,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      StandardOutputEncoding = System.Text.Encoding.UTF8,
      StandardErrorEncoding = System.Text.Encoding.UTF8
    };
    foreach (var argument in program is null ? arguments : arguments.Select(argument => argument == Source ? program : argument))
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return new Run(given, output.Replace("\r\n", "\n", StringComparison.Ordinal), error.Result.Replace("\r\n", "\n", StringComparison.Ordinal), process.ExitCode);
  }

}
