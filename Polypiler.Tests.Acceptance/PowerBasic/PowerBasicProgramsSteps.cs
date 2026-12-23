using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The steps of <c>tests/features/lang/pb/fe-pb-programs.feature</c> (#2348), <c>fe-pb-input.feature</c>
/// (#2353) and the other PowerBASIC features of the frontend: a fixture program translated by the
/// executable, its C# compiled and started - with a file as its standard input - and a line of
/// PowerBASIC imported and run on the IR interpreter or refused.
/// </summary>
[Binding, Scope(Feature = "PowerBASIC 3.5 programs translate to C#"), Scope(Feature = "PowerBASIC keyboard input"), Scope(Feature = "PowerBASIC run-time functions"), Scope(Feature = "PowerBASIC string and environment functions"), Scope(Feature = "PowerBASIC statements and operators of the differential battery"), Scope(Feature = "PowerBASIC low-level constructs"), Scope(Feature = "PowerBASIC numerics as the x87 computes them"), Scope(Feature = "PowerBASIC $ERROR checks"), Scope(Feature = "PowerBASIC inline assembler lifted to the IR")]
public sealed class PowerBasicProgramsSteps(ScenarioWorkspace workspace) {

  private string _program = "";
  private string _input = "";
  private string _source = "";
  private string _output = "";
  private PowerBasicImportResult? _imported;

  [Given("^the program (\\S+)$")]
  public void TheProgram(string path) => this._program = Path.Combine(PrototypeFixture.RepositoryRoot, path.Replace('/', Path.DirectorySeparatorChar));

  [Given("^the program (\\S+) with the input (\\S+)$")]
  public void TheProgramWithInput(string path, string input) {
    this.TheProgram(path);
    this._input = File.ReadAllText(Path.Combine(Path.GetDirectoryName(this._program)!, input));
  }

  [Given("^the PowerBASIC line \"(.*)\"$")]
  public void TheLine(string line) => this._source = line.Replace("\\\"", "\"", StringComparison.Ordinal) + "\n";

  [When("^it is translated with --from powerbasic --to csharp and the C# program runs$")]
  public void TranslatedAndRun() {
    var output = Path.Combine(workspace.Path, "out");
    var (exitCode, messages) = Toolchain.RunPolypiler(workspace.Path, "translate", this._program, "--from", "powerbasic", "--to", "csharp", "--output", output);
    Assert.That(exitCode, Is.Zero, messages);
    var source = File.ReadAllText(Directory.EnumerateFiles(output, "*.cs").Single());
    this._output = Run(source, workspace.Path, this._input);
  }

  [When("^it is imported and run$")]
  public void ImportedAndRun() {
    this.Imported();
    Assert.That(this._imported!.Diagnostics, Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(this._imported.Module!, host).Call("Main", []);
    this._output = host.Output;
  }

  [When("^it is imported$")]
  public void Imported() => this._imported = PowerBasicFrontend.Import("LINE.BAS", this._source);

  [Then("^its standard output equals (.+) after removing trailing blanks$")]
  public void OutputEquals(string expected)
    => Assert.That(Normalized(this._output), Is.EqualTo(Normalized(File.ReadAllText(Path.Combine(Path.GetDirectoryName(this._program)!, expected)))));

  [Then("^it prints \"(.*)\"$")]
  public void Prints(string text) => Assert.That(Normalized(this._output), Is.EqualTo(text));

  [Then("^the import fails with (PLY\\d+) naming \"(.*)\"$")]
  public void Fails(string code, string construct) {
    Assert.That(this._imported!.Module, Is.Null);
    var diagnostic = this._imported.Diagnostics.Single();
    Assert.That(diagnostic.Code, Is.EqualTo(code));
    Assert.That(diagnostic.Message, Does.Contain($"'{construct}'"));
  }

  /// <summary>Text with LF line ends and no blanks at the ends of its lines, as PB-Compiler's test script compares it.</summary>
  private static string Normalized(string text)
    => string.Join("\n", text.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(line => line.TrimEnd())).TrimEnd('\n');

  /// <summary>Compiles C# to a console program of the running framework and starts it with a standard input: what it printed.</summary>
  private static string Run(string source, string directory, string input) {
    var program = Path.Combine(directory, "program.dll");
    var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
      .Select(file => MetadataReference.CreateFromFile(file));
    var compilation = CSharpCompilation.Create("program", [CSharpSyntaxTree.ParseText(source)], assemblies,
      new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release));
    var result = compilation.Emit(program);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty);
    File.WriteAllText(Path.Combine(directory, "program.runtimeconfig.json"),
      $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
    using var process = Process.Start(new ProcessStartInfo("dotnet", [program]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
    process.StandardInput.Write(input);
    process.StandardInput.Close();
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return output;
  }

}
