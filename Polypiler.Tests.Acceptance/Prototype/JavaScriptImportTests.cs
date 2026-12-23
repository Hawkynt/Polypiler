using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>
/// The scenarios of <c>tests/features/prototype/javascript-to-ir.feature</c> and the test design of
/// the JavaScript importer, with the real <c>polypiler</c> executable and <c>node</c>. The expected
/// outcome of a call is never computed here: it is what <c>node</c> does with the original source,
/// and the imported code is held to it in the interpreter, as the JavaScript emitted from the IR and
/// run by <c>node</c> again, and as the C# emitted from the IR and built by the C# compiler.
/// <para>
/// Every test here starts processes, so the fixture is in the <c>EndToEnd</c> tier: the fast tier on
/// a branch push leaves it out, the pull request runs it on every operating system.
/// </para>
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("core")]
[Category("Prototype")]
public sealed class JavaScriptImportTests {

  private const string Sum = "/** @param {int32} a @param {int32} b @returns {int32} */ function f(a, b) { return a + b; }";

  private string _directory = "";

  /// <summary>Whether this case translates in process: the test design does, the scenarios start the executable.</summary>
  private bool _inProcess;

  /// <summary>
  /// What node does for the calls. A module that computes in doubles has two zeros, so the outcome
  /// of every call here tells -0 from 0.
  /// </summary>
  private static IReadOnlyList<string> Exact(string directory, string module, IReadOnlyList<PrototypeCall> calls)
    => Toolchain.NodeOutcomes(directory, module, calls, true);

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>Test design 9: a syntax error is exit code 4 and carries the parser's message and position.</summary>
  [Test]
  public void SyntaxError_IsExitCode4() {
    var (exitCode, output) = this.TranslateText("function f( {");
    Assert.That(exitCode, Is.EqualTo(4));
    Assert.That(output, Does.Match(@"snippet\.js\(1,\d+\): error PLY1100: \S"));
    Assert.That(Directory.Exists(Path.Combine(this._directory, "out")), Is.False);
  }

  /// <summary>
  /// Test design 14: the whole pinned file does not import, and says so once for every function it
  /// refuses; the list is the one the unit tests hold the importer to, but for the names that are no
  /// function to export by name - a constructor function is a class - which a whole file never exports.
  /// </summary>
  [Test]
  public void WholeCipherFile_IsRefusedFunctionByFunction() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._directory, "translate", JavaScriptFixture.OpCodesPath, "--from", "javascript", "--to", "javascript", "--output", "out");
    var expected = JavaScriptFixture.OpCodesExpectation()
      .Select(line => line.Status)
      .Where(status => status != JavaScriptFixture.Imported && !status.Contains("PLY1104", StringComparison.Ordinal))
      .Distinct();
    var reported = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
      .Where(line => line.Contains("OpCodes.js(", StringComparison.Ordinal))
      .Select(line => line[line.IndexOf("OpCodes.js(", StringComparison.Ordinal)..].TrimEnd('\r'));
    Assert.That(exitCode, Is.EqualTo(3));
    Assert.That(reported, Is.SupersetOf(expected));
    Assert.That(output.TrimEnd().Split('\n')[^1].TrimEnd('\r'), Does.Match(@"^polypiler: \d+ error\(s\), \d+ warning\(s\)$"));
    Assert.That(Directory.Exists(Path.Combine(this._directory, "out")), Is.False);
  }

  /// <summary>
  /// Test design 1 to 7 and 15: every call of every fixture - the published vectors, each operator on
  /// each type at its boundaries and on a thousand random operand tuples (seed 2026), each statement
  /// and each array access inside its array - has one outcome in node on the original, in the
  /// interpreter, in node on the module emitted from the IR and in the C# emitted from the IR,
  /// whichever overflow checking the C# compiler is told to use.
  /// </summary>
  [TestCaseSource(typeof(JavaScriptFixture), nameof(JavaScriptFixture.Names))]
  public void NodeOnTheOriginal_Interpreter_AndTheEmittedJavaScriptAndCSharp_Agree(string fixture) {
    this._inProcess = true;
    var calls = JavaScriptCases.For(fixture).ToList();
    if (JavaScriptCases.RandomFixtures.Contains(fixture))
      calls.AddRange(JavaScriptCases.RandomCalls(fixture));

    var module = JavaScriptFixture.Import(fixture);
    var original = Exact(this._directory, JavaScriptFixture.PathOf(fixture), calls);
    var reEmitted = this.TranslateFixture(fixture, calls);
    var builds = this.TranslateToCSharp(JavaScriptFixture.PathOf(fixture), ClassNameOf(fixture));
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var interpreted = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      var compiled = builds.Select(build => build.Outcome(calls[index])).Distinct().ToList();
      if (interpreted != original[index] || reEmitted[index] != original[index] || compiled.Count != 1 || compiled[0] != original[index])
        mismatches.Add($"{calls[index]}: node on the original {original[index]}, interpreter {interpreted}, node on the re-emitted module {reEmitted[index]}, C# {string.Join(" and ", compiled)}");
    }

    TestContext.Out.WriteLine($"{fixture}: {calls.Count} calls, {mismatches.Count} mismatches");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  /// <summary>
  /// The functions of Cipher's <c>OpCodes.js</c> that import and take numbers and truth values only
  /// behave like the original: at the boundaries of their parameter types and on two hundred random
  /// tuples each, node on the original, the interpreter, node on the re-emitted module and the
  /// emitted C# agree.
  /// </summary>
  [Test]
  public void CiphersImportedFunctions_BehaveLikeTheOriginal() {
    this._inProcess = true;
    var imported = JavaScriptFixture.OpCodesExpectation().Where(line => line.Status == JavaScriptFixture.Imported).Select(line => line.Function).ToList();
    var import = JavaScriptFrontend.Import("OpCodes.js", File.ReadAllText(JavaScriptFixture.OpCodesPath), imported);
    var module = import.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, import.Diagnostics));
    // An integer outside the type JSDoc states for a parameter - LFSRStepGeneric's uint32 width handed to BitMask's
    // int32 bits (#2384) - traps where node goes on with it, the deviation the import announces (ADR 0300).
    var announced = import.Caveats.Any(caveat => caveat.Id == JavaScriptFrontend.StatedInteger);
    const string overflow = "trap: integer overflow";
    // A function that grows a list (#1328) - GetPooledArray(size) - is no scalar function: a drawn size allocates without bound.
    // Nor is one that takes a list - ConcatArrays(arrays), a list of byte arrays (#1416) - for which no number is drawn.
    // Nor is one that takes a BigInt with no bound - RotL64n(value, positions) (#2383) - for which no number is drawn either.
    // The helpers of the JavaScript semantics - PlyJsInteger - are no function of the original, nor are the methods of the classes
    // its constructor functions are, which no name of OpCodes calls: only the imported functions are called.
    // Nor is one that draws random bytes - SecureRandomBytes(count) (#2687) - whose result no other run gives again.
    var named = imported.ToHashSet();
    var scalar = module.Functions.Where(function => named.Contains(function.Name) && function.Parameters.Count > 0
      && function.Parameters.All(parameter => !parameter.Type.IsArray && !parameter.Type.IsCollection && !parameter.Type.IsBigInt)
      && !Core.IR.IrTree.Nodes(function.Body).Any(node => node is Core.IR.IrCollection { Op: Core.IR.IrCollectionOp.ListAdd }
        or Core.IR.IrHost { Op: Core.IR.IrHostOp.SecureRandomBytes or Core.IR.IrHostOp.Random })).ToList();
    // A function that allocates an array of a length it is given - CreateArray(length, value) - makes
    // the original exhaust node's heap at the boundary of its parameter (new Array(4294967295) filled
    // element by element): such a call is no test of the import, so its sizes stay below 2^16.
    var allocating = scalar.Where(function => Core.IR.IrTree.Nodes(function.Body).Any(node => node is Core.IR.IrNewArray)).Select(function => function.Name).ToHashSet();
    var calls = JavaScriptCases.BoundaryCalls(scalar).Concat(JavaScriptCases.RandomCalls(scalar, 200))
      .Where(call => !allocating.Contains(call.Method) || call.Arguments.All(argument => argument is not IConvertible number || argument is bool or string or char || Math.Abs(number.ToDouble(System.Globalization.CultureInfo.InvariantCulture)) < 65536))
      .ToList();

    var output = Path.Combine(this._directory, "out");
    var (exitCode, text) = Toolchain.Polypiler(this._inProcess, this._directory, "translate", JavaScriptFixture.OpCodesPath, "--from", "javascript", "--to", "javascript", "--output", output, "--export", string.Join(',', imported));
    Assert.That(exitCode, Is.Zero, text);
    var original = Exact(this._directory, JavaScriptFixture.OpCodesPath, calls);
    var reEmitted = Exact(output, "OpCodes.mjs", calls);
    var builds = this.TranslateToCSharp(JavaScriptFixture.OpCodesPath, "OpCodes", "--export", string.Join(',', imported));
    var mismatches = new List<string>();
    var deviations = 0;
    for (var index = 0; index < calls.Count; ++index) {
      var interpreted = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      var compiled = builds.Select(build => build.Outcome(calls[index])).Distinct().ToList();
      if (announced && interpreted == overflow && reEmitted[index] == overflow && compiled is [overflow]) {
        ++deviations;
        continue;
      }

      if (interpreted != original[index] || reEmitted[index] != original[index] || compiled.Count != 1 || compiled[0] != original[index])
        mismatches.Add($"{calls[index]}: node on the original {original[index]}, interpreter {interpreted}, node on the re-emitted module {reEmitted[index]}, C# {string.Join(" and ", compiled)}");
    }

    TestContext.Out.WriteLine($"OpCodes: {scalar.Count} of {imported.Count} imported functions, {calls.Count} calls, {mismatches.Count} mismatches, {deviations} announced stated-integer traps");
    Assert.That(scalar, Has.Count.GreaterThan(20));
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  /// <summary>
  /// The outcomes the unit tests compare the interpreter with are what node does with the original
  /// source. Run with <c>POLYPILER_RECORD=1</c> to write the recordings after a fixture changed.
  /// </summary>
  [TestCaseSource(typeof(JavaScriptFixture), nameof(JavaScriptFixture.Names))]
  public void Recording_IsWhatNodeDoesWithTheOriginal(string fixture) {
    var calls = JavaScriptCases.For(fixture);
    var outcomes = Exact(this._directory, JavaScriptFixture.PathOf(fixture), calls);
    var lines = calls.Select((call, index) => JavaScriptFixture.Line(call, outcomes[index])).ToArray();
    if (Environment.GetEnvironmentVariable("POLYPILER_RECORD") == "1")
      JavaScriptFixture.Record(JavaScriptFixture.RecordingOf(fixture), lines);

    Assert.That(JavaScriptFixture.RecordedLines(fixture), Is.EqualTo(lines));
  }

  /// <summary>
  /// Test design 8 and the caveats: where JavaScript and the imported code differ on purpose, node
  /// does with the original what the tests say it does, and the JavaScript and the C# emitted from
  /// the IR do what the interpreter does.
  /// </summary>
  [Test]
  public void Differences_AreWhatNodeAndTheImportedCodeDo() {
    this._inProcess = true;
    foreach (var fixture in JavaScriptCases.Differences().GroupBy(difference => difference.Fixture)) {
      var calls = fixture.Select(difference => difference.Call).ToList();
      var original = Exact(this._directory, JavaScriptFixture.PathOf(fixture.Key), calls);
      var reEmitted = this.TranslateFixture(fixture.Key, calls);
      Assert.That(original, Is.EqualTo(fixture.Select(difference => difference.Node)), fixture.Key);
      Assert.That(reEmitted, Is.EqualTo(fixture.Select(difference => difference.Imported)), fixture.Key);
      foreach (var build in this.TranslateToCSharp(JavaScriptFixture.PathOf(fixture.Key), ClassNameOf(fixture.Key)))
        Assert.That(calls.Select(build.Outcome), Is.EqualTo(fixture.Select(difference => difference.Imported)), fixture.Key);
    }
  }

  /// <summary>Test design 15: the random part is as large as the issue asks, and reproducible.</summary>
  [Test]
  public void RandomOperatorCalls_AreAThousandPerFunctionAndReproducible() {
    var calls = JavaScriptCases.RandomOperatorCalls();
    var perFunction = calls.GroupBy(call => call.Method).ToList();
    Assert.That(perFunction, Has.Count.GreaterThan(70));
    Assert.That(perFunction.Select(group => group.Count()), Has.All.EqualTo(JavaScriptCases.RandomCallsPerOperator));
    Assert.That(JavaScriptCases.RandomOperatorCalls().Select(call => call.ToString()), Is.EqualTo(calls.Select(call => call.ToString())));
  }

  /// <summary>Translates a fixture with the real executable, or in process where the test is about the generated file, and runs the calls through node.</summary>
  private IReadOnlyList<string> TranslateFixture(string fixture, IReadOnlyList<PrototypeCall> calls) {
    var output = Path.Combine(this._directory, "out-" + Path.GetFileName(fixture));
    var watch = Stopwatch.StartNew();
    var (exitCode, text) = Toolchain.Polypiler(this._inProcess, this._directory, "translate", JavaScriptFixture.PathOf(fixture), "--from", "javascript", "--to", "javascript", "--output", output);
    TestContext.Out.WriteLine($"{fixture}: translated in {watch.ElapsedMilliseconds} ms");
    Assert.That(exitCode, Is.Zero, text);
    return Exact(output, Path.GetFileName(fixture) + ".mjs", calls);
  }

  /// <summary>
  /// Translates a JavaScript file to C# with the real executable, or in process where the test is
  /// about the generated file, and has the C# compiler build the
  /// result, once with overflow checking off and once with it on. The file is given the name the
  /// class is to have: a module is named after its file, and the C# compiler warns about a type
  /// name that is all lower case.
  /// </summary>
  private IReadOnlyList<GeneratedCSharp> TranslateToCSharp(string source, string className, params string[] further) {
    var directory = Path.Combine(this._directory, "csharp-" + className);
    Directory.CreateDirectory(directory);
    File.Copy(source, Path.Combine(directory, className + Path.GetExtension(source)), true);
    var (exitCode, text) = Toolchain.Polypiler(this._inProcess, directory, ["translate", className + Path.GetExtension(source), "--from", "javascript", "--to", "csharp", "--output", "out", .. further]);
    Assert.That(exitCode, Is.Zero, text);
    var generated = File.ReadAllText(Path.Combine(directory, "out", className + ".cs"));
    return [GeneratedCSharp.Compile(generated, false), GeneratedCSharp.Compile(generated, true)];
  }

  /// <summary>The name of the class a fixture becomes: its file name without the folder, with a capital.</summary>
  private static string ClassNameOf(string fixture) {
    var name = Path.GetFileName(fixture);
    return char.ToUpperInvariant(name[0]) + name[1..];
  }

  private (int ExitCode, string Output) TranslateText(string source) {
    File.WriteAllText(Path.Combine(this._directory, "snippet.js"), source);
    return Toolchain.RunPolypiler(this._directory, "translate", "snippet.js", "--from", "javascript", "--to", "javascript", "--output", "out");
  }

}
