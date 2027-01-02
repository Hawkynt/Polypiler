using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Cli.Checking;
using Polypiler.Core;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Cli.Checking;

/// <summary><c>polypiler check</c> (#4571), held against what <c>translate</c> says of each function alone.</summary>
[TestFixture]
public sealed class CheckCommandTests {

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "check-report.schema.json")));

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = SourceFolder.RealPath(Directory.CreateTempSubdirectory("polypiler-check-").FullName);

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private void Write(string path, string text) {
    var full = Path.Combine(this._directory, path);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllText(full, text);
  }

  private (int ExitCode, string Output, string Error) Run(params string[] arguments) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(arguments, output, error, Program.CreateRegistry(), this._directory);
    return (exitCode, output.ToString(), error.ToString());
  }

  /// <summary>The JSON report, which keeps to its schema, with the exit code; nothing is written.</summary>
  private (int ExitCode, JsonObject Report) Check(params string[] arguments) {
    var before = Directory.GetFileSystemEntries(this._directory, "*", SearchOption.AllDirectories);
    var (exitCode, output, error) = this.Run(["check", .. arguments, "--format", "json"]);
    Assert.That(Directory.GetFileSystemEntries(this._directory, "*", SearchOption.AllDirectories), Is.EquivalentTo(before), "nothing is written");
    Assert.That(output, Is.Not.Empty, error);
    var report = JsonNode.Parse(output)!.AsObject();
    Assert.That(_schema.Evaluate(System.Text.Json.JsonSerializer.SerializeToElement(report)).IsValid, Is.True, output);
    return (exitCode, report);
  }

  private static Dictionary<string, string> States(JsonObject report) => report["functions"]!.AsArray().ToDictionary(function => (string)function!["name"]!, function => (string)function!["state"]!);

  private static string[] Reasons(JsonObject report) => [.. report["reasons"]!.AsArray().Select(reason => $"{reason!["stage"]} {reason["code"]} {reason["functions"]?.ToString() ?? "null"} {reason["message"]}")];

  private const string Loop = "{ top: ++x; if (x < 9) goto top; return x; }";

  /// <summary>Test design 1: a folder that translates.</summary>
  [TestCase("--to", "go")]
  [TestCase]
  public void WhatTranslates_IsCounted_AndTheExitCodeIs0(params string[] target) {
    this.Write("p/A.cs", "public static class A { public static int F(int x) => B.G(x); private static int H => 2; static A() { } }");
    this.Write("p/B.cs", "public static class B { public static int G(int x) => x + 1; }");
    var result = this.Run(["check", "p", "--from", "csharp", .. target]);
    Assert.That(result, Is.EqualTo((0, "4 functions: 4 translate, 0 refused, 0 not checked\n", "")));
  }

  /// <summary>Test design 2: no function and one.</summary>
  [TestCase("public static class A { }", "0 functions: 0 translate, 0 refused, 0 not checked\n")]
  [TestCase("public static class A { public static int F() => 1; }", "1 function: 1 translate, 0 refused, 0 not checked\n")]
  public void TheCount_IsThatOfTheFunctions(string source, string text) {
    this.Write("A.cs", source);
    Assert.That(this.Run("check", "A.cs", "--from", "csharp", "--to", "javascript"), Is.EqualTo((0, text, "")));
  }

  /// <summary>Test design 3: refusals of the import and of the target, each function held against <c>translate --entry</c> of it alone.</summary>
  [Test]
  public void EachFunction_IsJudgedAsTranslateJudgesItAlone() {
    this.Write("p/A.cs", $$"""
      using System;
      public static class A {
        public static int Plain(int x) => x;
        public static int Loop(int x) {{Loop}}
        public static int Calls(int x) => Plain(x) + Loop(x);
        public static int First(Memory<int> x) => 1;
        public static int Both(Memory<int> x) => 1;
        public static decimal Money(decimal x) => x;
        public static int Last(int x) => Plain(x) * 2;
      }
      """);
    var (exitCode, report) = this.Check("p", "--from", "csharp", "--to", "powerbasic");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    foreach (var (name, state) in States(report)) {
      var entry = name[..name.IndexOf('(')];
      var alone = this.Run("translate", "p", "--from", "csharp", "--to", "powerbasic", "--entry", entry, "--output", "out-" + entry);
      Assert.That(state, Is.EqualTo(alone.ExitCode == 0 ? "translates" : "refused"), name + alone.Error);
    }

    Assert.That(Reasons(report), Is.EqualTo(new[] {
      "frontend PLY1002 2 'a goto backwards or into another section' is not supported yet",
      "backend PLY1250 2 type 'memory<i32>' has no PowerBASIC representation in profile 'powerbasic/pb35'",
      "frontend PLY1002 1 'decimal' is not supported yet"
    }));
    Assert.That(report["summary"]!.ToJsonString(), Is.EqualTo("""{"functions":7,"translate":2,"refused":5,"notChecked":0}"""));
  }

  /// <summary>The diagnostics of both stages reach standard error, each once, and those of the whole translation first.</summary>
  [Test]
  public void TheDiagnostics_AreThoseOfTranslate_ThenWhatOnlyAFunctionAloneShows() {
    this.Write("A.cs", $"public static class A {{ public static int F(System.Memory<int> x) => 1; public static int G(int x) {Loop} public static int H(int x) => G(x); }}");
    var translated = this.Run("translate", "A.cs", "--from", "csharp", "--to", "powerbasic", "--output", "out");
    var (exitCode, output, error) = this.Run("check", "A.cs", "--from", "csharp", "--to", "powerbasic");
    var lines = error.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    Assert.That(exitCode, Is.EqualTo(translated.ExitCode));
    Assert.That(lines, Has.Length.EqualTo(3), error);
    Assert.That(lines[0], Is.EqualTo(translated.Error.Split(Environment.NewLine)[0]));
    Assert.That(lines[1], Does.Contain("PLY1250"));
    Assert.That(output, Does.Contain("PLY1002 (frontend) blocks 2 functions: 'a goto backwards or into another section' is not supported yet\n  A.cs(1,"));
  }

  /// <summary>Test design 4: what does not compile is refused, and the rest not checked.</summary>
  [Test]
  public void SourceThatDoesNotCompile_LeavesTheRestUnchecked() {
    this.Write("p/A.cs", "public static class A { public static int F() => y; public static int G() => 1; }");
    this.Write("p/B.cs", "public static class B { public static int H() => 1; }");
    var (exitCode, report) = this.Check("p", "--from", "csharp", "--to", "go");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.InvalidSource));
    Assert.That(States(report), Is.EqualTo(new Dictionary<string, string> { ["A.F()"] = "refused", ["A.G()"] = "not-checked", ["B.H()"] = "not-checked" }));
    Assert.That(Reasons(report).Single(), Does.StartWith("frontend PLY1000 1 CS0103"));
  }

  /// <summary>A generic function is what its uses are: judged by a function that translates and needs it, or not at all.</summary>
  [TestCase("", "not-checked", 0)]
  [TestCase("public static int U(int x) => I(x);", "translates", 0)]
  [TestCase($"public static int U(int x) => I(x); public static int L(int x) {Loop}", "translates", 3)]
  [TestCase($"public static int U(int x) {{ I(x); {"top: ++x; if (x < 9) goto top; return x;"} }}", "not-checked", 3)]
  public void AGenericFunction_IsJudgedByItsUses(string uses, string state, int exitCode) {
    this.Write("A.cs", $"public static class A {{ public static int P() => 1; private static T I<T>(T x) => x; {uses} }}");
    var (found, report) = this.Check("A.cs", "--from", "csharp");
    Assert.That((States(report)["A.I<T>(T)"], found), Is.EqualTo((state, exitCode)));
  }

  /// <summary>A public generic function nothing uses is refused, unless the command line names what it is for.</summary>
  [Test]
  public void AnInstantiation_MakesAGenericFunctionTranslate() {
    this.Write("A.cs", $"public static class A {{ public static T I<T>(T x) => x; public static int L(int x) {Loop} }}");
    Assert.That(States(this.Check("A.cs", "--from", "csharp").Report)["A.I<T>(T)"], Is.EqualTo("refused"));
    Assert.That(States(this.Check("A.cs", "--from", "csharp", "--instantiate", "I[int]").Report)["A.I<T>(T)"], Is.EqualTo("translates"));
  }

  /// <summary>A refusal no function needs is there, with the count 0.</summary>
  [Test]
  public void ARefusalOutsideOfFunctions_BlocksNone() {
    this.Write("A.cs", "public static class A { public static int F() => 1; private static readonly decimal _money = 1; }");
    var (exitCode, output, _) = this.Run("check", "A.cs", "--from", "csharp");
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.UnsupportedConstruct, "1 function: 1 translate, 0 refused, 0 not checked\n\nPLY1002 (frontend) blocks no function by itself: 'decimal' is not supported yet\n  A.cs(1,77)\n")));
  }

  /// <summary>More refused and sound functions than a set holds, so that sets are halved and split.</summary>
  [Test]
  public void ManyFunctions_AreEachFound() {
    var functions = Enumerable.Range(0, 60).Select(index => index % 20 == 7 ? $"public static int F{index}(System.Memory<int> x) => 1;" : $"public static int F{index}(int x) => x + {index};");
    this.Write("A.cs", $"public static class A {{ {string.Join('\n', functions)} public static int L(int x) {Loop} }}");
    var (_, report) = this.Check("A.cs", "--from", "csharp", "--to", "powerbasic");
    Assert.That(States(report).Where(function => function.Value != "translates").Select(function => function.Key), Is.EqualTo(new[] { "A.F7(System.Memory<int>)", "A.F27(System.Memory<int>)", "A.F47(System.Memory<int>)", "A.L(int)" }));
  }

  /// <summary>Of a project and of entries, only what they need is counted.</summary>
  [Test]
  public void AnEntry_IsCheckedWithWhatItNeeds() {
    this.Write("a/A.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
    this.Write("a/A.cs", $"public static class A {{ public static int F(int x) => G(x); private static int G(int x) => x; public static int L(int x) {Loop} }}");
    var (exitCode, report) = this.Check("a/A.csproj", "--from", "csharp", "--to", "go", "--entry", "A.F");
    Assert.That(exitCode, Is.Zero);
    Assert.That(States(report).Keys, Is.EqualTo(new[] { "A.F(int)", "A.G(int)" }));
  }

  /// <summary>A language that is imported as a whole: its functions are counted once it is imported.</summary>
  [Test]
  public void AnotherLanguage_IsCheckedAsAWhole() {
    this.Write("a.mjs", "/** @param {number} x @returns {number} */ export function f(x) { return x + 1; }\n");
    this.Write("b.mjs", "/** @param {number} x @returns {number} */ export function f(x) { return x + 1; }\nexport function g(a) { return eval(a); }\n");
    var (exitCode, report) = this.Check("a.mjs", "--from", "javascript", "--to", "go");
    Assert.That(exitCode, Is.Zero);
    Assert.That(States(report), Is.EqualTo(new Dictionary<string, string> { ["f"] = "translates" }));

    (exitCode, report) = this.Check("b.mjs", "--from", "javascript", "--to", "go");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That((report["summary"], report["functions"], (string)report["reasons"]![0]!["stage"]!), Is.EqualTo(((JsonNode?)null, (JsonNode?)null, "frontend")));
    Assert.That(Reasons(report), Has.All.Contains(" null "));
    Assert.That(this.Run("check", "b.mjs", "--from", "javascript").Output, Does.StartWith("functions not counted: the import of 'javascript' names none of a source it refuses\n\nPLY"));
  }

  /// <summary>What the target refuses of an imported module belongs to its function where there is but one.</summary>
  [TestCase("", "refused", "PLY1250 (backend) blocks 1 function: type 'map<")]
  [TestCase("def g(x: int) -> int:\n    return x\n", "not-checked", "PLY1250 (backend): type 'map<")]
  public void ABackendRefusal_OfAnotherLanguage_IsGivenToTheOnlyFunction(string more, string state, string reason) {
    this.Write("a.py", "def f(d: dict[int, str]) -> int:\n    return len(d)\n" + more);
    var (exitCode, report) = this.Check("a.py", "--from", "python", "--to", "powerbasic");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(States(report).Values.Distinct(), Is.EqualTo(new[] { state }));
    Assert.That(this.Run("check", "a.py", "--from", "python", "--to", "powerbasic").Output, Does.Contain(reason));
  }

  /// <summary>The text names the first places of a reason and says how many more there are.</summary>
  [TestCase(3, "  A.cs(1,1), A.cs(2,1), A.cs(3,1)\n")]
  [TestCase(5, "  A.cs(1,1), A.cs(2,1), A.cs(3,1) and 2 more\n")]
  public void TheText_NamesTheFirstPlaces(int places, string line) {
    Refusal[] refusals = [.. Enumerable.Range(1, places).Reverse().Select(index => new Refusal(CheckStage.Frontend, new Diagnostic("PLY1002", DiagnosticSeverity.Error, "no", "A.cs", index, 1)))];
    Assert.That(new CheckReport("csharp", null, [], refusals).Text(), Is.EqualTo("0 functions: 0 translate, 0 refused, 0 not checked\n\nPLY1002 (frontend) blocks no function by itself: no\n" + line));
  }

  [TestCase("check", "A.cs", "--from", "cobol")]
  [TestCase("check", "A.cs", "--from", "csharp", "--to", "cobol")]
  [TestCase("check", "A.cs", "--from", "csharp", "--output", "out")]
  [TestCase("check", "A.cs", "--from", "csharp", "--entry", "Nobody")]
  [TestCase("check", "A.cs", "--from", "csharp", "--format", "xml")]
  public void AWrongCommandLine_IsRefused_WithoutAReport(params string[] arguments) {
    this.Write("A.cs", "public static class A { public static int F() => 1; }");
    var (exitCode, output, error) = this.Run(arguments);
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.UsageError, "")), error);
  }

  [Test]
  public void AFileThatIsNotThere_IsRefused_WithoutAReport() {
    var (exitCode, output, _) = this.Run("check", "None.cs", "--from", "csharp");
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.EnvironmentError, "")));
  }

}
