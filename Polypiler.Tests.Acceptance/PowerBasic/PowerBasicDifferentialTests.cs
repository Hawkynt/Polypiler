using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Runners;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The PowerBASIC backend against the pinned PB-Compiler and DOSBox-X (the basic layer, #2349): every
/// prototype fixture the backend writes builds under <c>pbc</c> in both dialects and has, call for call
/// in the emulator, the outcome the C# compiler's build of it and the IR interpreter have; a fixture
/// outside the subset is refused with a code of the PowerBASIC backend.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicDifferentialTests {

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pbdiff-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void PowerBasic35_Interpreter_AndCompiledFixture_Agree(string fixture) => this.Compare(fixture, PowerBasicProfile.Pb35);

  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void PowerBasic36_Interpreter_AndCompiledFixture_Agree(string fixture) => this.Compare(fixture, PowerBasicProfile.Pb36);

  [TestCase("powerbasic/pb35")]
  [TestCase("powerbasic/pb36")]
  public void DoubleTies_RoundOnce_AsTheCSharpBuildDoes(string profileName) {
    const string fixture = "wide/OperatorsWide";
    var profile = PowerBasicProfile.Parse(profileName);
    var calls = DoubleTies();
    var module = PrototypeFixture.Imported(fixture);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = Enumerable.Range(0, calls.Count)
      .Select(index => (Call: calls[index], Oracle: PrototypeFixture.CompiledOutcome(fixture, calls[index]), Outcome: outcomes[index]))
      .Where(result => result.Oracle != result.Outcome)
      .Select(result => $"{result.Call}: oracle {result.Oracle}, powerbasic {result.Outcome}")
      .ToList();
    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>
  /// The calls of <c>tests/fixtures/backend/powerbasic/double-ties.txt</c>: operands whose exact sum,
  /// difference, product or quotient the x87 rounds onto a tie between two doubles (#2466).
  /// </summary>
  internal static List<PrototypeCall> DoubleTies()
    => [.. File.ReadLines(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "backend", "powerbasic", "double-ties.txt"))
      .Where(line => line.Length > 0 && line[0] != '#')
      .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
      .Select(fields => new PrototypeCall(fields[0], [Bits(fields[1]), Bits(fields[2])]))];

  private static double Bits(string hex) => BitConverter.Int64BitsToDouble(unchecked((long)Convert.ToUInt64(hex, 16)));

  /// <summary>The most calls of one procedure the emulator runs; the unit tests and the interpreter cover the rest.</summary>
  internal const int CallsPerProcedure = 12;

  /// <summary>
  /// The calls the emulator runs: every call of a procedure with at most <see cref="CallsPerProcedure"/>,
  /// otherwise that many spread evenly over its calls, the first and the last among them - an emulated
  /// 8086 runs the hundred thousand calls of the operator fixture for longer than a run may take.
  /// </summary>
  internal static List<PrototypeCall> Sample(IEnumerable<PrototypeCall> calls) {
    var sampled = new List<PrototypeCall>();
    foreach (var group in calls.GroupBy(call => call.Method, StringComparer.Ordinal)) {
      var all = group.ToList();
      sampled.AddRange(all.Count <= CallsPerProcedure ? all : Enumerable.Range(0, CallsPerProcedure).Select(index => all[(int)((long)index * (all.Count - 1) / (CallsPerProcedure - 1))]));
    }

    return sampled;
  }

  /// <summary>
  /// The exception fixtures (#2414) without the functions the backend refuses - a filter that would run
  /// before a finally block, an inner exception - each call with the outcome the C# compiler's build and
  /// the interpreter give it.
  /// </summary>
  [TestCase("Regions", "RegionsDemo", "Nested", "Declined", "pb35")]
  [TestCase("Regions", "RegionsDemo", "Nested", "Declined", "pb36")]
  [TestCase("Classes", "ClassesDemo", "Chain", "DefaultMessage", "pb35")]
  [TestCase("Classes", "ClassesDemo", "Chain", "DefaultMessage", "pb36")]
  public void ExceptionFixture_Interpreter_AndCompiledFixture_Agree(string file, string className, string first, string second, string dialect) {
    var imported = ExceptionFixtures.Imported(file);
    var module = imported with { Functions = [.. imported.Functions.Where(function => function.Name != first && function.Name != second)] };
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var calls = ExceptionFixtures.Calls().Where(call => call.File == file && call.Call.Method != first && call.Call.Method != second).Select(call => call.Call).ToList();
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var oracle = PrototypeFixture.InvokedOutcome(ExceptionFixtures.Compiled(className, calls[index].Method), calls[index]);
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != oracle || reference != oracle)
        mismatches.Add($"{calls[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    Assert.That(mismatches, Is.Empty, string.Join("\n", translated.Files!.Select(generated => generated.Content)));
  }

  /// <summary>
  /// The class and dispatch fixtures (#2546): objects in pools, fields, constructors that chain,
  /// properties, identity, virtual and interface calls, type tests and casts - each call with the
  /// outcome the C# compiler's build and the interpreter give it.
  /// </summary>
  [TestCase("classes", "Counter", "CounterDemo", "pb35")]
  [TestCase("classes", "Counter", "CounterDemo", "pb36")]
  [TestCase("classes", "null", "NullDemo", "pb35")]
  [TestCase("classes", "Adler32", "Adler32Demo", "pb35")]
  [TestCase("dispatch", "Animals", "AnimalsDemo", "pb35")]
  [TestCase("dispatch", "Shapes", "ShapesDemo", "pb35")]
  [TestCase("dispatch", "Shapes", "ShapesDemo", "pb36")]
  public void ObjectFixture_Interpreter_AndCompiledFixture_Agree(string folder, string file, string className, string dialect) {
    var classes = folder == "classes";
    var module = classes ? ClassFixtures.Imported(file) : DispatchFixtures.Imported(file);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var calls = (classes ? ClassFixtures.Calls() : DispatchFixtures.Calls()).Where(call => call.File == file).Select(call => call.Call)
      .Where(call => PowerBasicDriver.Crosses(translated.Module!, call, translated.Names!)).ToList();
    Assert.That(calls, Is.Not.Empty);
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var compiled = classes ? ClassFixtures.Compiled(className, calls[index].Method) : DispatchFixtures.Compiled(className, calls[index].Method);
      var oracle = PrototypeFixture.InvokedOutcome(compiled, calls[index]);
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != oracle || reference != oracle)
        mismatches.Add($"{calls[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    Assert.That(mismatches, Is.Empty, string.Join("\n", translated.Files!.Select(generated => generated.Content)));
  }

  /// <summary>
  /// The shared arrays of the classes fixture (#2546): an array field, an array assigned from an array,
  /// a null array and its test, arrays returned from functions and an array of the caller aliased
  /// inside and a list of arrays - pooled handles inside the module, native arrays at its boundary - each call with the
  /// outcome the C# compiler's build and the interpreter give it.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void SharedArrayFixture_Interpreter_AndCompiledFixture_Agree(string dialect) {
    var module = ClassFixtures.Imported("SharedArrays");
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    PrototypeCall Call(string method, params object[] arguments) => new(method, arguments) { Returns = ClassFixtures.Compiled("SharedArraysDemo", method).ReturnType };
    List<PrototypeCall> calls = [
      Call("Field", 0), Call("Field", 3), Call("Field", 4), Call("Aliased", 2), Call("Aliased", 3), Call("NullTest", true), Call("NullTest", false),
      Call("NullRead"), Call("Returned", 1), Call("Returned", 5), Call("Rows", 1), Call("Rows", 3), Call("Rows", 0), Call("Sum", [new[] { 3, 4, 5 }]), Call("Sum", [new int[0]])
    ];
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var oracle = PrototypeFixture.InvokedOutcome(ClassFixtures.Compiled("SharedArraysDemo", calls[index].Method), calls[index]);
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != oracle || reference != oracle)
        mismatches.Add($"{calls[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    Assert.That(mismatches, Is.Empty, string.Join("\n", translated.Files!.Select(generated => generated.Content)));
  }

  /// <summary>The methods of the collections fixture that use lists alone, which the backend writes (#2546).</summary>
  private static readonly string[] ListMethods = ["ListOps", "Grow", "Element", "Write", "InsertAt", "RemoveLastOfEmpty", "Copies", "Words", "Boxes", "ModifyWhileEnumerating", "Passes", "Widened"];

  /// <summary>
  /// The lists of the collections fixture (#2546): handles into a store per element type - growth,
  /// insertion, removal, search, copies to and from arrays, lists of strings and of objects, and loops
  /// that see a change of the list - each call with the outcome the C# compiler's build and the
  /// interpreter give it.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void ListFixture_Interpreter_AndCompiledFixture_Agree(string dialect) {
    var full = CollectionFixtures.Imported("Collections");
    var pruned = PowerBasicDriver.Pruned(full, full.Functions.Where(function => ListMethods.Contains(function.Name)));
    var module = pruned with { Types = [.. pruned.Types.Where(type => type is not IrStructType)] };
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var calls = CollectionFixtures.Calls().Where(call => call.File == "Collections" && ListMethods.Contains(call.Call.Method)).Select(call => call.Call).ToList();
    Assert.That(calls, Has.Count.GreaterThan(ListMethods.Length));
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var oracle = PrototypeFixture.InvokedOutcome(CollectionFixtures.Compiled("CollectionsDemo", calls[index].Method), calls[index]);
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != oracle || reference != oracle)
        mismatches.Add($"{calls[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    Assert.That(mismatches, Is.Empty, string.Join("\n", translated.Files!.Select(generated => generated.Content)));
  }

  private void Compare(string fixture, PowerBasicProfile profile) {
    var module = PrototypeFixture.Imported(fixture);
    var calls = PrototypeFixture.Typed(fixture, PrototypeCases.For(fixture));
    var translated = PowerBasicFixtures.Translate(module, profile);
    if (translated.Files is null) {
      Assert.That(translated.Problems, Is.Not.Empty.And.All.Match(@"^error PLY12[5-8][0-9]: "), "a refusal names its construct with a code of the PowerBASIC backend");
      TestContext.Out.WriteLine($"{fixture} is refused: {string.Join("; ", translated.Problems)}");
      return;
    }

    var crossing = Sample(calls.Where(call => PowerBasicDriver.Crosses(translated.Module!, call, translated.Names!)));
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = crossing.Count == 0 ? [] : PowerBasicDriver.Outcomes(runner, translated.Files, translated.Module!, translated.Names!, crossing, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < crossing.Count; ++index) {
      var (oracle, reference) = (PrototypeFixture.CompiledOutcome(fixture, crossing[index]), PrototypeFixture.InterpretedOutcome(module, crossing[index]));
      if ((outcomes[index] != oracle || reference != oracle))
        mismatches.Add($"{crossing[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    TestContext.Out.WriteLine($"{fixture}: {crossing.Count} of {calls.Count} calls, {mismatches.Count} mismatches");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {crossing.Count} calls differ\n{string.Join("\n", translated.Files.Select(file => file.Content))}");
  }

}
