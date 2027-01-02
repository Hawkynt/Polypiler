using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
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
  /// The spans in variables (#4574): every call of <c>SpanParameters.cs</c>, its methods with span parameters
  /// called with arrays, has the outcome of the C# compiler's build. Each part is a third of the methods.
  /// </summary>
  [Test]
  public void SpanParameters_AndCompiledFixture_Agree([Values("pb35", "pb36")] string dialect, [Range(0, 2)] int part) {
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(SpanParameterCalls.Imported(), profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var methods = SpanParameterCalls.All().Select(call => call.Method).Distinct().Where((_, index) => index % 3 == part).ToHashSet(StringComparer.Ordinal);
    var calls = SpanParameterCalls.All().Where(call => methods.Contains(call.Method)).ToList();
    var outcomes = PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = calls.Zip(outcomes).Where(pair => pair.Second != SpanParameterCalls.DotNet(pair.First)).Select(pair => $"{pair.First}: oracle {SpanParameterCalls.DotNet(pair.First)}, powerbasic {pair.Second}");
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
  /// #2832: ECMA-262's ToInt32 and ToUint32 of numbers on each side of every boundary - the fraction, 2^31,
  /// 2^32, 2^53, 2^84 and beyond, the subnormals, the zeros, the infinities and NaN - agree with the interpreter
  /// whose ToWord the vectors of <c>spec/intrinsics/floatmath/toint32.yaml</c> check.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void EcmaWords_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var x = new IrLocal("x", IrType.F64);
    IrFunction Word(string name, IrIntrinsicOp op, IrType type)
      => new(name, true, type, [x], [], new IrBlock([new IrReturn(new IrIntrinsic(op, type, [new IrLocalRef(x)]))]));
    var module = new IrModule("Words", [Word("ToI32", IrIntrinsicOp.ToInt32, IrType.I32), Word("ToU32", IrIntrinsicOp.ToUint32, IrType.U32)]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    double[] numbers = [
      0.0, -0.0, 1.5, -1.5, 0.9999999999999999, -0.9999999999999999, 2147483647.0, 2147483647.75, 2147483648.0, -2147483648.0, -2147483649.0,
      4294967295.0, 4294967295.5, 4294967296.0, -4294967296.0, 4294967301.0, -4294967301.0, 9007199254740993.0, 9007199254740994.0, -9007199254740994.0,
      BitConverter.Int64BitsToDouble(0x41F0000000500000), BitConverter.Int64BitsToDouble(0x43F0000000000002), 1.9342813113834067e25, 1e20, -1e20,
      double.MaxValue, double.MinValue, double.Epsilon, -double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity
    ];
    var calls = numbers.SelectMany(number => new[] { new PrototypeCall("ToI32", [number]), new PrototypeCall("ToU32", [number]) }).ToList();
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #2832: the ECMA-262 text of an integer - zero, both signs, and the ends of a byte, an INTEGER, a LONG and a
  /// QUAD - agrees with the interpreter's.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void EcmaTextOfIntegers_Interpreter_AndCompiledProgram_Agree(string dialect) {
    IrFunction Text(string name, IrType type) {
      var x = new IrLocal("x", type);
      return new(name, true, IrType.String, [x], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrLocalRef(x)]))]));
    }

    var module = new IrModule("Texts", [Text("OfByte", IrType.U8), Text("OfShort", IrType.I16), Text("OfInt", IrType.I32), Text("OfLong", IrType.I64)]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    List<PrototypeCall> calls = [
      new("OfByte", [(byte)0]), new("OfByte", [(byte)255]), new("OfShort", [(short)-32768]), new("OfShort", [(short)32767]),
      new("OfInt", [0]), new("OfInt", [-1]), new("OfInt", [7]), new("OfInt", [int.MinValue]), new("OfInt", [int.MaxValue]),
      new("OfLong", [0L]), new("OfLong", [-10L]), new("OfLong", [long.MinValue]), new("OfLong", [long.MaxValue]), new("OfLong", [999999999999999999L])
    ];
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #2836: the ECMA-262 text of doubles of every class - NaN, the infinities, both zeros, integers on both sides
  /// of 2^53, fractions, the edges of both exponent layouts (1e21, 1e-6), the subnormals, the largest double,
  /// powers of two whose neighbour below lies closer, and numbers whose shortest digits have a tie - agrees with
  /// the interpreter's.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void EcmaTextOfDoubles_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var x = new IrLocal("x", IrType.F64);
    var module = new IrModule("Texts", [new IrFunction("OfDouble", true, IrType.String, [x], [],
      new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrLocalRef(x)]))]))]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    double[] numbers = [
      double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0.0, -0.0, 1.0, -7.0, 5.0, 1.5, -1.5, 0.1, 0.2, 0.3, 1.0 / 3, 2.0 / 3, 123.456, -0.000123,
      9007199254740991.0, 9007199254740992.0, 9007199254740994.0, 18014398509481984.0, 4611686018427387904.0, 1e20, 123456789012345680000.0,
      1e21, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1e21) - 1), 1.5e300, 1e-6, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1e-6) - 1),
      1e-7, 1.2345e-7, double.Epsilon, -double.Epsilon, 2.2250738585072014e-308, 2.225073858507201e-308, double.MaxValue, double.MinValue,
      Math.Pow(2, -1022), Math.Pow(2, -1000), Math.Pow(2, 100), Math.Pow(2, 1023), 5e-324 * 3, 9.5, 0.5, 2.5e-5, 4.35, 0.000001, 100, 1e100
    ];
    var calls = numbers.Select(number => new PrototypeCall("OfDouble", [number])).ToList();
    // The subnormals expand 5^1074 in decimal digits, some seconds each under DOSBox.
    var limits = RunLimits.Default;
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName, new RunLimits(TimeSpan.FromMinutes(5), limits.MemoryBytes, limits.OutputBytes, limits.Processes));
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{numbers[index]:R}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #3587: a copy between views, one into a slice of a view, a fill of a part and an array of a part, in range,
  /// at the ends and outside them, which throws an argument out of range before anything is written, agree with
  /// the interpreter's.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void Views_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var bytes = IrType.Array(IrType.U8);
    var (a, b, s, l) = (new IrLocal("a", bytes), new IrLocal("b", bytes), new IrLocal("s", IrType.I32), new IrLocal("l", IrType.I32));
    IrExpr View(IrLocal array, params IrExpr[] bounds) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [new IrLocalRef(array), .. bounds]);
    var module = new IrModule("Views", [
      new IrFunction("CopyInto", true, IrType.Void, [a, b, s], [], new IrBlock([
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(a), View(b, new IrLocalRef(s))]))])),
      new IrFunction("CopyIntoSlice", true, IrType.Void, [a, b, s, l], [], new IrBlock([
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(a), new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [View(b, new IrLocalRef(s)), new IrLocalRef(l)])]))])),
      new IrFunction("FillPart", true, IrType.Void, [a, s, l], [], new IrBlock([
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(a, new IrLocalRef(s), new IrLocalRef(l)), new IrConst(IrType.U8, 9)]))])),
      new IrFunction("PartOf", true, bytes, [a, s], [], new IrBlock([
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, bytes, [View(a, new IrLocalRef(s))]))]))]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    byte[] Four() => [1, 2, 3, 4];
    List<PrototypeCall> calls = [
      new("CopyInto", [new byte[] { 7, 8 }, Four(), 0]), new("CopyInto", [new byte[] { 7, 8 }, Four(), 2]), new("CopyInto", [new byte[] { 7, 8 }, Four(), 3]),
      new("CopyInto", [new byte[] { 7, 8 }, Four(), 5]), new("CopyInto", [new byte[] { 7, 8 }, Four(), -1]), new("CopyInto", [Array.Empty<byte>(), Four(), 4]),
      new("CopyIntoSlice", [new byte[] { 7, 8 }, Four(), 1, 1]), new("CopyIntoSlice", [new byte[] { 7, 8 }, Four(), 1, 2]), new("CopyIntoSlice", [new byte[] { 7, 8 }, Four(), 1, 4]),
      new("CopyIntoSlice", [new byte[] { 7, 8 }, Four(), 1, -1]), new("CopyIntoSlice", [Array.Empty<byte>(), Four(), 1, 3]),
      new("FillPart", [Four(), 1, 2]), new("FillPart", [Four(), 0, 4]), new("FillPart", [Four(), 4, 0]), new("FillPart", [Four(), 3, 2]), new("FillPart", [Four(), -1, 1]), new("FillPart", [Four(), 1, -1]),
      new("PartOf", [Four(), 0]), new("PartOf", [Four(), 3]), new("PartOf", [Four(), 4]), new("PartOf", [Four(), 5])
    ];
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #3623: the texts of doubles that are integers by their form - an index plus one up to and past a
  /// <c>LONG</c>, a negated product that is a <c>QUAD</c> and a negative zero, and 2^53, the largest double
  /// whose neighbours are integers too - agree with the interpreter's, and the program has no double formatter.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void EcmaTextOfIntegralDoubles_Interpreter_AndCompiledProgram_Agree(string dialect) {
    IrConst Double(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));
    IrExpr Text(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [value]);
    IrExpr Made(IrLocal local) => new IrConvert(IrType.F64, new IrLocalRef(local));
    var (index, wide, small) = (new IrLocal("index", IrType.I32), new IrLocal("wide", IrType.U32), new IrLocal("small", IrType.U8));
    var module = new IrModule("Texts", [
      new IrFunction("Next", true, IrType.String, [index], [], new IrBlock([new IrReturn(Text(new IrBinary(IrBinaryOp.Add, Made(index), Double(1))))])),
      new IrFunction("Scaled", true, IrType.String, [wide], [], new IrBlock([
        new IrReturn(Text(new IrUnary(IrUnaryOp.Negate, new IrBinary(IrBinaryOp.Multiply, Made(wide), Double(2097152)))))])),
      new IrFunction("Edge", true, IrType.String, [small], [], new IrBlock([new IrReturn(Text(new IrBinary(IrBinaryOp.Subtract, Double(9007199254740992), Made(small))))]))]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    Assert.That(translated.Files!.Single().Content, Does.Not.Contain("PlyFmtD$"));
    List<PrototypeCall> calls = [
      new("Next", [0]), new("Next", [-1]), new("Next", [-2]), new("Next", [int.MaxValue]), new("Next", [int.MinValue]),
      new("Scaled", [0u]), new("Scaled", [1u]), new("Scaled", [uint.MaxValue]),
      new("Edge", [(byte)0]), new("Edge", [(byte)1]), new("Edge", [(byte)255])
    ];
    // What node's String(x) prints for each of them.
    string[] node = ["1", "0", "-1", "2147483648", "-2147483647", "0", "-2097152", "-9007199252643840", "9007199254740992", "9007199254740991", "9007199254740737"];
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var position = 0; position < calls.Count; ++position) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[position]);
      if (outcomes[position] != reference || reference != PrototypeFixture.Outcome(node[position], []))
        mismatches.Add($"{calls[position]}: node {node[position]}, interpreter {reference}, powerbasic {outcomes[position]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #3742: the test of a regular expression over one class and ECMA-262 <c>parseInt</c> - white space, signs,
  /// the <c>0x</c> prefix, every radix's ends, no digits, a radix outside 2 to 36 and numbers past 64 bits - agree with the interpreter.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void RegexClassAndParseInt_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var s = new IrLocal("s", IrType.String);
    IrFunction Of(string name, IrType type, IrExpr body) => new(name, true, type, [s], [], new IrBlock([new IrReturn(body)]));
    IrFunction Test(string name, string pattern) => Of(name, IrType.Bool, RegexOperations.Test(new IrLocalRef(s), pattern, ""));
    IrFunction Parse(string name, int? radix) => Of(name, IrType.F64,
      new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, radix is { } r ? [new IrLocalRef(s), new IrConst(IrType.I32, r)] : [new IrLocalRef(s)]));
    var module = new IrModule("Texts", [
      Test("Hex", "^[0-9A-Fa-f]*$"), Test("Two", "^[a-c]{2,}$"), Test("Quote", "[x\"]"), Test("Low", "^[\\x00-\\xa0]*$"),
      Parse("P", null), Parse("P2", 2), Parse("P10", 10), Parse("P16", 16), Parse("P36", 36), Parse("P1", 1), Parse("P37", 37)
    ]);
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    string[] texts = ["", "00ff", "0g", "ABCdef09", "a", "ab", "abd", "x", "say \"", "none", "42", "  -17", "+8", "\t\n 12z", "0x1F", "0X1f", "-0x10", "ff", "zz", "101", "102", "Zz", "-0", "-", "9007199254740993", "0x",
      // Past 64 bits: half a unit of the last place with and without a digit behind it, rounded once in every exact radix.
      "10000000000000800000000000", "10000000000000800000000001", "10000000000001800000000000", "90071992547409930000000000000000000", "90071992547409930000000000000000001",
      "1" + new string('0', 52) + "1" + new string('0', 20), "1" + new string('0', 52) + "1" + new string('0', 20) + "1",
      new string('z', 40), "1" + new string('0', 200)];
    var calls = texts.SelectMany(text => module.Functions.Select(function => new PrototypeCall(function.Name, [text]))).ToList();
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>#3743: strings compared by their code units - equal, a proper prefix, the empty string and units above 127, also a variable the other side writes - agree with the interpreter.</summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void StringOrder_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var a = new IrLocal("a", IrType.String);
    var b = new IrLocal("b", IrType.String);
    var held = new IrGlobal("held", IrType.String, new IrStrConst(""));
    IrIntrinsic Order(IrExpr left, IrExpr right) => new(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [left, right]);
    var write = new IrCall("Write", IrType.String, [new IrLocalRef(b)]);
    var module = new IrModule("Order", [
      new IrFunction("Cmp", true, IrType.I32, [a, b], [], new IrBlock([new IrReturn(Order(new IrLocalRef(a), new IrLocalRef(b)))])),
      new IrFunction("Write", true, IrType.String, [b], [], new IrBlock([new IrGlobalAssign(held, new IrLocalRef(b)), new IrReturn(new IrLocalRef(b))])),
      new IrFunction("WrittenRight", true, IrType.I32, [a, b], [], new IrBlock([new IrGlobalAssign(held, new IrLocalRef(a)), new IrReturn(Order(new IrGlobalRef(held), write))])),
      new IrFunction("WrittenLeft", true, IrType.I32, [a, b], [], new IrBlock([new IrGlobalAssign(held, new IrLocalRef(a)), new IrReturn(Order(write, new IrGlobalRef(held)))]))
    ]) { Globals = [held] };
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    (string, string)[] pairs = [("a", "b"), ("b", "a"), ("a", "a"), ("", ""), ("", "a"), ("a", ""), ("ab", "abc"), ("abc", "ab"), ("\u00C8", "z"), ("z", "\u00C8"), ("9", "A"), ("\u00FF", "\u0080")];
    var calls = pairs.SelectMany(pair => new[] { "Cmp", "WrittenRight", "WrittenLeft" }.Select(name => new PrototypeCall(name, [pair.Item1, pair.Item2]))).ToList();
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #3744: function values without closures - a lambda in a field that captures its object, a lambda that
  /// captures a parameter, a function of the module, a virtual method bound to its object, a lambda over a
  /// string, a lambda that makes a lambda, the call of <c>null</c>, a lambda that writes what the operand left of
  /// its call reads, one that catches in a finally block, and arrays taken and returned by a function value
  /// (#3781) - agree with the interpreter.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void FunctionValues_Interpreter_AndCompiledProgram_Agree(string dialect) {
    var imported = Core.Frontends.CSharp.CSharpFrontend.Import("Functions.cs", FunctionValueSource);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var module = imported.Module!;
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    List<PrototypeCall> calls = [
      new("Sum", [3, 4]), new("Sum", [-1, 0]), new("Values", [5, 6]), new("Values", [-2, 0]), new("Bound", [3, 2]), new("Bound", [0, 9]),
      new("Text", ["n=", "7"]), new("Text", ["", ""]), new("Nested", [1, 2]), new("Nested", [10, -3]), new("Missing", [1]), new("Missing", [0]),
      new("Held", [4]), new("Held", [0]), new("Local", [7]), new("Local", [-2]), new("Fresh", [5]), new("Returned", [9]),
      new("Read", [4]), new("Read", [0]), new("Chosen", [0]), new("Chosen", [3]), new("Row", [0]), new("Row", [1]),
      new("Order", [4]), new("Order", [-1]), new("Finally", [2]), new("Finally", [0])
    ];
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var reference = PrototypeFixture.InterpretedOutcome(module, calls[index]);
      if (outcomes[index] != reference)
        mismatches.Add($"{calls[index]}: interpreter {reference}, powerbasic {outcomes[index]}");
    }

    Assert.That(mismatches, Is.Empty, translated.Files!.Single().Content);
  }

  /// <summary>
  /// #3744: the call of a function value whose middle argument assigns a variable keeps JavaScript's order
  /// in the compiled program - the callee, the argument left of the assignment, the assignment, then the
  /// argument right of it - with the values node 22 gives.
  /// </summary>
  [TestCase("pb35")]
  [TestCase("pb36")]
  public void AnInvokeWithABlockValueArgument_KeepsNodesOrder(string dialect) {
    var imported = Core.Frontends.JavaScript.JavaScriptFrontend.Import("order.js", InvokeOrderCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var profile = PowerBasicProfile.Parse("powerbasic/" + dialect);
    var translated = PowerBasicFixtures.Translate(imported.Module!, profile);
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    var calls = InvokeOrderCases.Node.Select(row => new PrototypeCall("ordered", [row.Argument])).ToList();
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = PowerBasicDriver.Outcomes(runner, translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    Assert.That(outcomes, Is.EqualTo(InvokeOrderCases.Node.Select(row => row.Value)), translated.Files!.Single().Content);
  }

  private const string FunctionValueSource = """
    using System;
    using System.Collections.Generic;
    namespace Functions;
    public abstract class Shape { public abstract int Area(int k); }
    public sealed class Square : Shape {
      private readonly int _side;
      public Square(int side) { this._side = side; }
      public override int Area(int k) => k * this._side * this._side;
    }
    public sealed class Absorber {
      private readonly Action<int> _block;
      public Absorber(Action<int> block) { this._block = block; }
      public void Feed(int value) { this._block(value); }
    }
    public sealed class Summer {
      private int _sum;
      private readonly Absorber _absorber;
      public Summer() { this._absorber = new Absorber(value => this.Add(value)); }
      private void Add(int value) { this._sum += value; }
      public void Feed(int value) { this._absorber.Feed(value); }
      public int Total() => this._sum;
    }
    public static class Demo {
      private static int Twice(int x) => 2 * x;
      private static int Apply(Func<int, int> f, int x) => f(x);
      public static int Sum(int a, int b) { var summer = new Summer(); summer.Feed(a); summer.Feed(b); return summer.Total(); }
      public static int Values(int a, int b) { Func<int, int> add = x => x + a; Func<int, int> twice = Twice; return Apply(add, b) * 1000 + Apply(twice, b); }
      public static int Bound(int side, int k) { Shape shape = new Square(side); Func<int, int> area = shape.Area; return area(k); }
      public static string Text(string prefix, string name) { Func<string, string> label = text => prefix + text; return label(name); }
      public static int Nested(int a, int b) { Func<int, Func<int, int>> adder = x => y => x + y + a; return adder(b)(1); }
      private static int _count = 1;
      public static int Order(int a) { _count = 1; Func<int, int> add = x => { _count += x; return x; }; var first = _count + add(a); return first * 100 + _count; }
      private static int Low(int x) { if (x > 1) throw new ArgumentException("high"); if (x < 0) throw new InvalidOperationException("low"); return x; }
      public static int Finally(int a) { Func<int, int> quiet = x => { try { return Low(x); } catch (InvalidOperationException) { return -1; } }; try { return Low(a); } finally { quiet(-5); } }
      public static int Missing(int a) { Func<int, int>? none = a > 0 ? null : Twice; return none!(a); }
      private static int[] Made(int k) => new[] { k, k + 1 };
      private static void Fill(int[] a, int k) { a[0] = k; }
      public static int Held(int v) { var holder = new Holder(block => { block[0] = block[1] + 1; block[2] = block[1] * 2; }); return holder.Feed(v); }
      public static int Local(int k) { var a = new int[2]; Action<int[], int> fill = Fill; fill(a, k); return a[0]; }
      public static int Fresh(int k) { Func<int[], int> second = x => x[1]; return second(new[] { k, k * 3 }); }
      public static int Read(int k) { Func<int, int[]> make = Made; make(1); return make(k)[1] * 10 + make(k).Length; }
      public static int Chosen(int k) { Func<int, int[]> make = Made; var a = k > 1 ? make(k) : new[] { 40 }; return a[0]; }
      public static int Row(int k) { var rows = new List<int[]>(); rows.Add(new[] { 1, 2, 3 }); rows.Add(new[] { 4, 5, 6 }); var part = rows[k].AsSpan(1).ToArray(); part[0] += 70; return part[0] * 100 + rows[k][1] * 10 + part.Length; }
      public static int Returned(int k) { Func<int, int[]> make = Made; var a = make(k); return a[0] + a[1]; }
    }
    public sealed class Holder {
      private readonly int[] _held = new int[3];
      private readonly Action<int[]> _block;
      public Holder(Action<int[]> block) { this._block = block; }
      public int Feed(int value) { this._held[1] = value; this._block(this._held); return this._held[0] * 10 + this._held[2]; }
    }
    """;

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
