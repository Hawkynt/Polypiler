using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Infra.Ci;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The fixtures of the prototype's families through the Rust backend (#460, #462): bit operations,
/// value records, strings, enums, numbers as text, classes, dispatch, generics, function values, optional values, module state, collections, exceptions (with finally blocks since #1414), views,
/// floating-point views of bytes. Every fixture of a family that the backend writes is
/// built by the pinned toolchain and called on the family's cases with overflow checks on and off;
/// every outcome, the arrays a call was given included, must be what .NET computes of the original
/// fixture. A fixture the backend does not write is refused with a code of the backend that names
/// the construct, and must stay refused only where the list below says so.
/// </summary>
[TestFixture]
[Layer("rust")]
[Category("Slow")]
public sealed class RustFamilyDifferentialTests {

  /// <summary>One fixture of a family: its module, its calls and what .NET computes of each.</summary>
  /// <param name="Name">The fixture, as the test shows it.</param>
  /// <param name="Module">The fixture imported.</param>
  /// <param name="Calls">The calls.</param>
  /// <param name="Expected">What .NET computes of a call.</param>
  /// <param name="Matches">Whether an outcome is the expected one, where the family compares otherwise than by text.</param>
  internal sealed record Family(string Name, Func<IrModule> Module, Func<IReadOnlyList<PrototypeCall>> Calls, Func<PrototypeCall, string> Expected, Func<PrototypeCall, string, string, bool>? Matches = null) {

    /// <summary>What .NET computes of the calls run one after the other in one instance, where they share state; <see langword="null"/> where each call stands alone.</summary>
    public Func<IReadOnlyList<PrototypeCall>, IReadOnlyList<string>>? Sequenced { get; init; }

    /// <inheritdoc />
    public override string ToString() => this.Name;

  }

  /// <summary>The fixtures the backend writes, by family.</summary>
  private static IEnumerable<Family> Families() {
    foreach (var fixture in BitsFixtures.CSharp)
      yield return new($"bits/{fixture}", () => BitsFixtures.Imported(fixture), () => BitsFixtures.Calls(fixture), call => BitsFixtures.CompiledOutcome(fixture, call));

    foreach (var (file, className) in RecordFixtures.CSharp)
      yield return new($"records/{file}", () => RecordFixtures.Imported(file),
        () => [.. RecordFixtures.Calls().Where(call => call.File == file).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(RecordFixtures.Compiled(className, call.Method), call));

    foreach (var fixture in StringFixtures.CSharp)
      yield return new($"strings/{fixture}", () => PrototypeFixture.Import(fixture + ".cs", System.IO.File.ReadAllText(StringFixtures.PathOf(fixture + ".cs"))),
        () => [.. StringFixtures.CSharpCalls().Where(call => call.Class == fixture).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(StringFixtures.Compiled(fixture, call.Method), call),
        (_, expected, actual) => StringFixtures.Comparable(expected) == StringFixtures.Comparable(actual));

    foreach (var (className, file) in EnumFixtures.CSharp)
      yield return new($"enums/{file}", () => PrototypeFixture.Import(file + ".cs", System.IO.File.ReadAllText(EnumFixtures.PathOf(file + ".cs"))),
        () => [.. EnumFixtures.CSharpCalls().Where(call => call.Class == className).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(EnumFixtures.Compiled(className, call.Method), call),
        (_, expected, actual) => EnumFixtures.Normalized(expected) == EnumFixtures.Normalized(actual));

    foreach (var (className, file) in NumberTextFixtures.CSharp)
      yield return new($"numtext/{file}", () => PrototypeFixture.Import(file + ".cs", System.IO.File.ReadAllText(NumberTextFixtures.PathOf(file + ".cs"))),
        () => [.. NumberTextFixtures.CSharpCalls().Where(call => call.Class == className).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(NumberTextFixtures.Compiled(className, call.Method), call));

    foreach (var (file, className) in ClassFixtures.CSharp)
      yield return new($"classes/{file}", () => ClassFixtures.Imported(file), () => [.. ClassFixtures.Calls().Where(call => call.File == file).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(ClassFixtures.Compiled(className, call.Method), call));

    foreach (var (file, className) in DispatchFixtures.CSharp)
      yield return new($"dispatch/{file}", () => DispatchFixtures.Imported(file), () => [.. DispatchFixtures.Calls().Where(call => call.File == file).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(DispatchFixtures.Compiled(className, call.Method), call));

    foreach (var (file, className) in GenericsFixtures.CSharp)
      yield return new($"generics/{file}", () => GenericsFixtures.Imported(file), () => [.. GenericsFixtures.Calls().Where(call => call.File == file).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(GenericsFixtures.Compiled(className, call.Method), call));

    foreach (var (file, className) in FunctionsFixtures.CSharp)
      yield return new($"functions/{file}", () => FunctionsFixtures.Imported(file), () => [.. FunctionsFixtures.Calls().Where(call => call.File == file).Select(call => call.Call)],
        call => PrototypeFixture.InvokedOutcome(FunctionsFixtures.Compiled(className, call.Method), call));

    foreach (var (file, _, _) in StateFixtures.All)
      yield return new($"state/{file}", () => StateFixtures.ImportedCSharp(file), () => StateFixtures.Sequence(file), _ => "") {
        Sequenced = calls => StateFixtures.Compiled(StateFixtures.SourceOf(file + ".cs"), calls)
      };

    yield return new("collections/WordFrequency", () => CollectionFixtures.Imported("WordFrequency"),
      () => [.. CollectionFixtures.Calls().Where(call => call.File == "WordFrequency").Select(call => call.Call)],
      call => PrototypeFixture.InvokedOutcome(CollectionFixtures.Compiled("WordFrequencyDemo", call.Method), call));

    yield return new("sequences/ByteMedian", () => LinqFixtures.Imported("ByteMedian"), () => [.. LinqFixtures.Calls("ByteMedian")],
      call => PrototypeFixture.InvokedOutcome(LinqFixtures.Compiled("ByteMedian", call.Method), call));

    yield return new("sequences/Iterators (written part)", () => Written(SequenceFixtures.Imported(), WrittenIterators),
      () => [.. SequenceFixtures.Calls().Where(call => WrittenIterators.Contains(call.Method))],
      call => PrototypeFixture.InvokedOutcome(SequenceFixtures.Compiled(call.Method), call));

    yield return new("sequences/Pipelines (written part)", () => Written(LinqFixtures.Imported("Pipelines"), WrittenPipelines),
      () => [.. LinqFixtures.Calls("Pipelines").Where(call => WrittenPipelines.Contains(call.Method))],
      call => PrototypeFixture.InvokedOutcome(LinqFixtures.Compiled("Pipelines", call.Method), call));

    yield return new("collections/Collections (written part)", () => Written(CollectionFixtures.Imported("Collections"), WrittenCollections),
      () => [.. CollectionFixtures.Calls().Where(call => call.File == "Collections" && WrittenCollections.Contains(call.Call.Method)).Select(call => call.Call)],
      call => PrototypeFixture.InvokedOutcome(CollectionFixtures.Compiled("CollectionsDemo", call.Method), call));

    // The keys of RC4's published examples, and one of a single byte, each with buffers of 0, 1 and 10 bytes.
    yield return new("classes/Rc4", () => ClassFixtures.Imported("Rc4"),
      () => [.. new[] { "Key", "Wiki", "Secret", "!" }.SelectMany(key => new[] { 0, 1, 10 }.Select(length =>
        new PrototypeCall("Fill", [System.Text.Encoding.ASCII.GetBytes(key), new byte[length]]) { Returns = typeof(int) }))],
      call => PrototypeFixture.InvokedOutcome(ClassFixtures.Compiled("Rc4Demo", call.Method), call));

    yield return new("exceptions/Classes", () => ExceptionFixtures.Imported("Classes"), () => [.. ExceptionFixtures.Calls().Where(call => call.File == "Classes").Select(call => call.Call)],
      call => PrototypeFixture.InvokedOutcome(ExceptionFixtures.Compiled("ClassesDemo", call.Method), call));

    yield return new("exceptions/Regions", () => ExceptionFixtures.Imported("Regions"), () => [.. ExceptionFixtures.Calls().Where(call => call.File == "Regions").Select(call => call.Call)],
      call => PrototypeFixture.InvokedOutcome(ExceptionFixtures.Compiled("RegionsDemo", call.Method), call));

    yield return new("exceptions/order", () => ExceptionFixtures.Imported("order"), () => [new PrototypeCall("Run", []) { Returns = typeof(string) }],
      call => PrototypeFixture.InvokedOutcome(ExceptionFixtures.Compiled("OrderDemo", call.Method), call));

    yield return new("optional/Find", OptionalFixtures.Imported, () => [.. OptionalFixtures.Calls()],
      call => PrototypeFixture.InvokedOutcome(OptionalFixtures.Compiled(call.Method), call));

    yield return new("spans/Adler32Span", () => SpanFixtures.Imported("Adler32Span"),
      () => [.. new (int Offset, int Length)[] { (5, 9), (0, 20), (20, 0), (19, 2), (-1, 3), (3, -1) }
        .Select(range => new PrototypeCall("Compute", [SpanFixtures.Wikipedia, range.Offset, range.Length]) { Returns = typeof(uint) })],
      call => SpanFixtures.DotNet("Adler32Span", call));

    yield return new("spans/Spans (written part)", () => Written(SpanFixtures.Imported("Spans"), WrittenSpans),
      () => [.. SpanFixtures.Calls().Where(call => WrittenSpans.Contains(call.Method))],
      call => SpanFixtures.DotNet("Spans", call));

    // FNV-1a's published vectors: "" is 0x811C9DC5, "a" is 0xE40C292C; and the bytes 0 to 15.
    yield return new("pointers/Fnv1aPointer", () => PointerFixtures.Imported("Fnv1aPointer"),
      () => [.. new[] { Array.Empty<byte>(), System.Text.Encoding.ASCII.GetBytes("a"), System.Text.Encoding.ASCII.GetBytes("foobar"), PointerFixtures.D }.Select(bytes => new PrototypeCall("Hash", [bytes]) { Returns = typeof(uint) })],
      call => PointerFixtures.DotNet("Fnv1aPointer", call));

    yield return new("pointers/Pointers (written part)", () => Written(PointerFixtures.Imported("Pointers"), WrittenPointers),
      () => [.. PointerFixtures.Calls().Where(call => WrittenPointers.Contains(call.Method))],
      call => PointerFixtures.DotNet("Pointers", call));

    yield return new("float/FloatView", () => PrototypeFixture.Imported("float/FloatView"),
      () => [.. FloatViewCases.FixtureMethods.SelectMany(method => FloatViewCases.FixtureCalls(method, new Random(2026), 20))],
      call => PrototypeFixture.CompiledOutcome("float/FloatView", call),
      (call, expected, actual) => FloatViewCases.FixtureMatches(call.Method, call, expected, actual));
  }

  /// <summary>The functions of collections/Collections the backend writes; the others catch traps, hold objects or floating-point keys, or change a collection in a loop over it.</summary>
  private static readonly string[] WrittenCollections = ["ListOps", "Grow", "Write", "RemoveLastOfEmpty", "Search", "Copies", "Words", "Boxes", "Pairs", "Widened", "DictionaryOrder", "SetOrder", "Count", "ClearThenInsert", "MissingKey", "Values", "Tried"];

  /// <summary>
  /// The functions of sequences/Iterators the backend writes (#1391); the others write an array their
  /// iterator takes while it runs, catch a trap or loop over a collection in an iterator.
  /// </summary>
  private static readonly string[] WrittenIterators = ["Twice", "FibSum", "Guard", "Nested", "Restarted", "Taken", "FromArray", "Longs", "Floats", "Truths", "Objects", "Method", "Captured", "Widened"];

  /// <summary>
  /// The functions of sequences/Pipelines the backend writes, the LINQ chains legalization makes
  /// iterator functions of among them, and the orderings whose key closure captures the keys (#4135); the
  /// others capture a list written while the closure lives, catch a trap or take a function value of a sequence.
  /// </summary>
  private static readonly string[] WrittenPipelines = ["Deferred", "Recount", "Late", "SumOfSingles", "SumOfDoubles", "Stable", "SortedDoubles", "Descending", "Extremes", "Window", "Infinite", "TakeCalls",
    "LazyTrap", "Zipped", "Indexed", "Query", "Escaped", "IndexOfNaN", "Searches", "ContainsNaN", "FromList"];

  [TestCase("Iterators")]
  [TestCase("Pipelines")]
  public void WrittenSequences_AreEveryFunctionTheBackendWrites(string fixture) {
    var module = fixture == "Iterators" ? SequenceFixtures.Imported() : LinqFixtures.Imported(fixture);
    var written = module.Functions.Where(function => function.IsPublic && !function.Name.Contains('.') && RustCrates.Check(Written(module, [function.Name])).Count == 0).Select(function => function.Name).ToList();
    Assert.That(written, Is.EquivalentTo(fixture == "Iterators" ? WrittenIterators : WrittenPipelines), string.Join(", ", written));
  }

  /// <summary>
  /// The functions of spans/Spans the backend writes - copies between views and within one, overlays of bytes read
  /// as numbers; the others copy with TryCopyTo, compare views (of floating-point numbers too), read or write a
  /// temporary through a view or make one on the stack.
  /// </summary>
  private static readonly string[] WrittenSpans = [.. SpanFixtures.Imported("Spans").Functions
    .Where(function => function.IsPublic && function.Name is not ("TryInto" or "NaNEqual" or "ReadFrom" or "Zeroed" or "Same" or "WriteAt" or "Fixed" or "Origins" or "Singles" or "Doubles")).Select(function => function.Name)];

  [Test]
  public void WrittenSpanPart_IsEveryFunctionTheBackendWrites() {
    var module = SpanFixtures.Imported("Spans");
    var written = module.Functions.Where(function => function.IsPublic && RustCrates.Check(Written(module, [function.Name])).Count == 0).Select(function => function.Name);
    Assert.That(written, Is.EquivalentTo(WrittenSpans));
  }

  /// <summary>The functions of pointers/Pointers the backend writes; Apart and Before compare pointers into two arrays, which safe Rust has no address for.</summary>
  private static readonly string[] WrittenPointers = ["Checksum", "Word", "Distance", "Stack", "Local", "EmptyIsNull", "Bits", "At", "Origins", "Shorts", "UShorts", "Ints", "Longs", "ULongs", "Floats", "Doubles", "Store", "Wide", "Inside", "Through", "Passed"];

  [Test]
  public void WrittenPointerPart_IsEveryFunctionTheBackendWrites() {
    var module = PointerFixtures.Imported("Pointers");
    var written = module.Functions.Where(function => function.IsPublic && RustCrates.Check(Written(module, [function.Name])).Count == 0).Select(function => function.Name);
    Assert.That(written, Is.EquivalentTo(WrittenPointers));
    Assert.That(RustCrates.Check(Written(module, ["Before"])).Select(problem => problem.Message), Has.Some.Contain("'a pointer comparison across two regions'"));
  }

  /// <summary>
  /// The traps of the pointers - a read past either end, one that straddles the end, the null pointer of an empty
  /// array - which .NET leaves undefined: the crate's outcome is the interpreter's, with overflow checks on and off.
  /// </summary>
  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task PointerTraps_AreTheInterpreters() {
    var module = Written(PointerFixtures.Imported("Pointers"), WrittenPointers);
    var calls = PointerFixtures.Traps().Where(trap => WrittenPointers.Contains(trap.Call.Method))
      .Select(trap => trap.Call with { Returns = PointerFixtures.Compiled("Pointers", trap.Call.Method).ReturnType }).ToList();
    var expected = calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call)).ToList();
    foreach (var checks in new[] { OverflowChecks.Panic, OverflowChecks.Wrap })
      Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected), $"overflow checks {checks}");
  }

  /// <summary>A module with only the public functions named and every function they call.</summary>
  internal static IrModule Written(IrModule module, IReadOnlyCollection<string> names) {
    var byName = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var kept = new HashSet<string>(names, StringComparer.Ordinal);
    var pending = new Stack<string>(names);
    while (pending.Count > 0)
      foreach (var node in IrTree.Nodes(byName[pending.Pop()].Body)) {
        var callee = node switch { IrCall call => call.Function, IrFunctionRef reference => reference.Function, _ => null };
        if (callee is not null && byName.ContainsKey(callee) && kept.Add(callee))
          pending.Push(callee);
      }

    return module with { Functions = [.. module.Functions.Where(function => kept.Contains(function.Name) || !function.IsPublic && function.Name.Contains('.'))] };
  }

  [Test]
  public void WrittenPart_IsEveryFunctionTheBackendWrites() {
    var module = CollectionFixtures.Imported("Collections");
    var written = module.Functions.Where(function => function.IsPublic && RustCrates.Check(Written(module, [function.Name])).Count == 0).Select(function => function.Name);
    Assert.That(written, Is.EquivalentTo(WrittenCollections));
  }

  /// <summary>The fixtures of the families the backend refuses still, each with the construct its refusal names.</summary>
  private static IEnumerable<TestCaseData> Refusals() {
    yield return new TestCaseData("exceptions/Traps", "'a catch of a class a trap belongs to, around code that may trap'");
  }

  [TestCaseSource(nameof(Refusals))]
  public void Fixture_IsRefusedByName(string name, string construct) {
    var module = ExceptionFixtures.Imported(name["exceptions/".Length..]);
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain(construct));
  }

  private static IEnumerable<TestCaseData> Cases() => Families().Select(family => new TestCaseData(family.Name));

  [TestCaseSource(nameof(Cases))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Fixture_AgreesWithDotNet(string name) {
    var family = Families().Single(candidate => candidate.Name == name);
    var module = family.Module();
    Assert.That(RustCrates.Check(module), Is.Empty, "the fixture is written as Rust");
    var calls = family.Calls();
    var expected = family.Sequenced?.Invoke(calls) ?? [.. calls.Select(family.Expected)];
    var matches = family.Matches ?? ((_, wanted, actual) => wanted == actual);
    foreach (var checks in new[] { OverflowChecks.Panic, OverflowChecks.Wrap }) {
      var actual = await RustRun.OutcomesAsync(module, calls, checks);
      var mismatches = calls.Select((call, index) => (call, index)).Where(pair => !matches(pair.call, expected[pair.index], actual[pair.index]))
        .Select(pair => $"{pair.call}: C# {expected[pair.index]}, Rust {actual[pair.index]}").ToList();
      Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ with overflow checks {checks}");
    }
  }

  /// <summary>
  /// #1415: the fixtures whose helpers of strings and collections trap - an enum's parse, a cast, the parse
  /// of a number, a list's index - written under the trap policy <c>result</c> as well, where the helpers'
  /// forms give a trap as their value; with overflow checks on and off no call panics and every outcome is
  /// what .NET computes.
  /// </summary>
  [TestCase("enums/Big")]
  [TestCase("enums/Color")]
  [TestCase("enums/Perm")]
  [TestCase("dispatch/Shapes")]
  [TestCase("numtext/Parse")]
  [TestCase("collections/WordFrequency")]
  [TestCase("collections/Collections (written part)")]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Fixture_UnderResult_AgreesWithDotNet(string name) {
    var result = RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result);
    var family = Families().Single(candidate => candidate.Name == name);
    var module = family.Module();
    Assert.That(RustCrates.Check(module, result).Select(problem => problem.Message), Is.Empty, "the fixture is written as Rust under result");
    var calls = family.Calls();
    var expected = family.Sequenced?.Invoke(calls) ?? [.. calls.Select(family.Expected)];
    var matches = family.Matches ?? ((_, wanted, actual) => wanted == actual);
    foreach (var checks in new[] { OverflowChecks.Panic, OverflowChecks.Wrap }) {
      var actual = await RustRun.OutcomesAsync(module, calls, checks, result);
      var mismatches = calls.Select((call, index) => (call, index)).Where(pair => !matches(pair.call, expected[pair.index], actual[pair.index]))
        .Select(pair => $"{pair.call}: C# {expected[pair.index]}, Rust {actual[pair.index]}").ToList();
      Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ with overflow checks {checks}");
    }
  }

}
