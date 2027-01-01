using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The position of a block is an integer where slices and comparisons alone read it, and its loop a <c>for</c> (#4864). The
/// interpreter runs every module before and after; the C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppBlockPositionTests {

  private const string Sum = "function sum(b) { let s = b.length; for (let i = 0; i < b.length; i++) s = (s * 3 + b[i]) | 0; return s; }";

  /// <summary>A function of the number of elements and of a step, with a loop over the elements.</summary>
  private static string Source(string loop, string more = "") => $$"""
    {{Sum}} {{more}}
    export function f(n, size) { const count = n | 0, step = size | 0, d = []; for (let k = 0; k < count; k++) d.push(k * 7 & 255); let t = 0; {{loop}} return t | 0; }
    """;

  private const string Pass = "if (t > 1e8) throw new Error(\"far\"); t = t * 5 + sum(d.slice(i, i + step));";

  private static IrModule Import(string source) {
    var imported = JavaScriptFrontend.Import("Blocks.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static IrModule Legalized(IrModule module, TargetPassOptions? passes = null) => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  private static string Written(IrModule legalized) => CppEmitter.Emit(legalized).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Ran(IrModule module, int count, int step) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, count), IrValue.Of(IrType.I32, step)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The C++ of a module that gives what it gave, for blocks of some sizes and every number of elements around them.</summary>
  private static string Same(string source, params int[] steps) {
    var module = Import(source);
    var legalized = Legalized(module);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    foreach (var step in steps.Length > 0 ? steps : [1, 3, 4, int.MaxValue])
      foreach (var count in new[] { 0, 1, 2, 3, 4, 5, 7, 8, 9 })
        Assert.That(Ran(legalized, count, step), Is.EqualTo(Ran(module, count, step)), $"{count} elements, {step} a block");
    return Written(legalized);
  }

  [Test]
  public void ThePositionOfABlock_IsAnInteger() {
    var source = Same(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}"));
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("for (std::int64_t i = 0LL; i < static_cast<std::int32_t>(d.size()); i += step) {"));
      Assert.That(source, Does.Contain("(d, i, i + step)"));
      Assert.That(source, Does.Not.Contain("double i = ").And.Not.Contain("ply_float_to_int"));
    });
  }

  [Test]
  public void AWhileThatEndsWithTheStep_IsTheSameLoop()
    => Assert.That(Same(Source($"let i = 0; while (i < d.length) {{ {Pass} i += step; }}")), Does.Contain("for (std::int64_t i = 0LL; i < static_cast<std::int32_t>(d.size()); i += step) {"));

  [Test]
  public void AFieldOfTheObject_IsAStep() {
    var source = Same(Source("const c = new C(d); c.size = step; t = c.run();", "class C { constructor(d) { this.size = 0; this.data = d; } run() { let t = 0; for (let i = 0; i < this.data.length; i += this.size) { const b = this.data.slice(i, i + this.size); t = (t * 5 + sum(b)) | 0; } return t; } }"));
    Assert.That(source, Does.Contain("i += this->size) {").And.Contain(", i, i + this->size)"));
  }

  [Test]
  public void ASliceWithoutAPosition_KeepsItsBounds() {
    var source = Same(Source($"const w = []; for (let k = 0; k < count; k++) w.push(k * 70000 | 0); for (let i = 0; i < d.length; i += step) {{ {Pass} }} t += w.slice(1, 3).length + w.slice(step - 4, step).length;"));
    Assert.That(source, Does.Contain("std::int64_t, std::int64_t);").And.Contain("std::int32_t, std::int32_t);"));
  }

  [Test]
  public void WithoutASliceInTheLoop_NothingChanges() {
    var module = Import(Source("t = sum(d.slice(1, 3)); for (let i = 0; i < d.length; i += step) t++;"));
    Assert.That(CppBlockPositions.Run(module), Is.SameAs(module));
  }

  [Test]
  public void TwoPositionsOfOneName_AreTwo() {
    var source = Same(Source($"if (count > 3) {{ for (let i = 0; i < d.length; i += step) {{ {Pass} }} }} else {{ for (let i = 1; i < d.length; i += step) {{ {Pass} t++; }} }}"));
    Assert.That(source, Does.Contain("= 0LL; ").And.Contain("= 1LL; ").And.Not.Contain("static_cast<std::uint64_t>(step)"));
  }

  [Test]
  public void OtherCallsOfTheSlice_KeepTheirNumbers() {
    var source = Same(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }} t += sum(d.slice(1, 3)) + sum(d.slice(-2)) + sum(d.slice(step - 5, step)) + d.slice().length;"));
    Assert.That(source, Does.Contain("(d, 1, 3)").And.Contain("(d, -2, 2147483647)").And.Not.Contain("static_cast<std::int64_t>(step"));
    Assert.That(source, Does.Contain("d.size());"), "a slice of everything needs no clamp");
  }

  [Test]
  public void ALoopInALoop_HasAPositionOfItsOwn() {
    var source = Same(Source($"for (let i = 0; i < d.length; i += step) {{ for (let j = 0; j < d.length; j += size | 0) {{ t = (t * 5 + sum(d.slice(j, j + step))) | 0; }} for (const e of d) t = (t + e) | 0; {Pass.Replace("throw new Error(\"far\")", "return t")} }}"));
    Assert.That(source, Does.Contain("std::int64_t i = 0LL").And.Contain("std::int64_t j = 0LL"));
  }

  [Test]
  public void APositionBesideAnIntegerOfItsName_GetsANameOfItsOwn() {
    var module = Import(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}"));
    module = module with { Functions = [.. module.Functions.Select(function => function.Name == "f" ? function with { Locals = [.. function.Locals, L("i", IrType.I64)] } : function)] };
    var positions = CppBlockPositions.Run(module);
    Assert.That(positions.Functions.Single(function => function.Name == "f").Locals.Where(local => local.Name.StartsWith('i')).Select(local => $"{local.Name} {local.Type}"), Is.EquivalentTo(new[] { "i i64", "i$2 i64" }));
    Assert.That(Ran(positions, 9, 2), Is.EqualTo(Ran(module, 9, 2)));
  }

  [Test]
  public void ASliceATableIsMadeOf_KeepsItsBounds() {
    var module = Import(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}"));
    var slice = module.Functions.Single(function => CppListCopies.SliceOf(function) is not null);
    var list = new IrCollection(IrCollectionOp.ListNew, slice.ReturnType, []);
    IrModule With(IrExpr? initializer) => module with { Globals = [.. module.Globals, new IrGlobal("table", slice.ReturnType, initializer)] };
    var calling = With(new IrCall(slice.Name, slice.ReturnType, [list, I(1), I(3)]));
    Assert.That(CppBlockPositions.Run(calling), Is.SameAs(calling), "its call would keep numbers of 32 bits");
    Assert.That(CppBlockPositions.Run(With(list)).Functions.Count(CppBlockPositions.IsFar), Is.EqualTo(1));
    Assert.That(CppBlockPositions.Run(With(null)).Functions.Count(CppBlockPositions.IsFar), Is.EqualTo(1));
  }

  /// <summary>With a step below zero the loop goes on until something in it ends it, and gives the slices it gave.</summary>
  [TestCase(-1)]
  [TestCase(-3)]
  [TestCase(int.MinValue)]
  public void AStepBelowZero_GivesTheSamePasses(int step) {
    const string loop = "let passes = 0; for (let i = 0; i < d.length; i += step) { t = (t * 5 + sum(d.slice(i, i + step)) + sum(d.slice(i))) | 0; if (++passes > 20) throw new Error(\"far\"); if (t > 100000000) return t; }";
    Assert.That(Same(Source(loop), step), Does.Contain("std::int64_t i = 0LL"));
  }

  [TestCase("i <= d.length", "std::int64_t")]
  [TestCase("d.length > i", "std::int64_t")]
  [TestCase("d.length >= i", "std::int64_t")]
  [TestCase("i < d.length && t < 1000", "std::int64_t")]
  [TestCase("1000 > t && d.length > i", "std::int64_t")]
  [TestCase("1000 >= t && d.length / 2 > i", "double")]
  [TestCase("t < 1000 && i < d.length", "std::int64_t")]
  [TestCase("i + step <= d.length", "double")]
  [TestCase("i < d.length || i < 3", "double")]
  [TestCase("i != d.length && t < 1000", "double")]
  [TestCase("i < d.length / 2", "double")]
  public void OnlyAnIntegerAboveIt_BoundsAPosition(string condition, string type)
    => Assert.That(Same(Source($"for (let i = 0; {condition}; i += step) {{ {Pass} }}"), 3, 4), Does.Contain($"{type} i = 0"));

  [TestCase("-2147483648", "i64")]
  [TestCase("2147483647", "i64")]
  [TestCase("2147483648", "f64")]
  [TestCase("-2147483649", "f64")]
  [TestCase("0.5", "f64")]
  public void AStartOf32Bits_IsAPosition(string start, string type) {
    // By itself: an interval of O0030 would find some of them ahead of it.
    var module = Import(Source($"for (let i = {start}; i < d.length; i += step) {{ {Pass} }}"));
    var positions = CppBlockPositions.Run(module);
    Assert.That(IrVerifier.Verify(positions), Is.Empty);
    Assert.That(positions.Functions.Single(function => function.Name == "f").Locals.Single(local => local.Name == "i").Type.ToString(), Is.EqualTo(type));
    Assert.That(Ran(positions, 9, 1 << 30), Is.EqualTo(Ran(module, 9, 1 << 30)));
  }

  [TestCase("i + 2", "std::int64_t")]
  [TestCase("i + step + 1", "std::int64_t")]
  [TestCase("i + 0.5", "double")]
  [TestCase("i + 4294967296", "double")]
  [TestCase("i * 2", "double")]
  [TestCase("i + i", "double")]
  [TestCase("i + t", "double")]
  public void ABoundOfASlice_IsThePositionAndIntegers(string bound, string type)
    => Assert.That(Same(Source($"for (let i = 0; i < d.length; i += step) {{ if (t > 1e8) throw new Error(\"far\"); t = t * 5 + sum(d.slice(i, {bound})); }}")), Does.Contain($"{type} i = 0"));

  private static IEnumerable<TestCaseData> Others() {
    TestCaseData Case(string name, string loop) => new TestCaseData(loop).SetName($"AnotherRead_LeavesADouble({name})");
    yield return Case("a quotient", $"for (let i = 0; i < d.length; i += step) {{ {Pass} t += i / step; }}");
    yield return Case("behind the loop", $"let i = 0; for (; i < d.length; i += step) {{ {Pass} }} t += i / 2;");
    yield return Case("written twice", $"for (let i = 0; i < d.length; i += step) {{ {Pass} if (t > 1000) i += step; }}");
    yield return Case("compared with a fraction", $"for (let i = 0; i < d.length; i += step) {{ {Pass} if (i > t / 2) t++; }}");
    yield return Case("captured", $"for (let i = 0; i < d.length; i += step) {{ {Pass} const g = () => i; t += g(); }}");
    yield return Case("no slice", "t = sum(d); for (let i = 0; i < d.length; i += step) t += i / 2;");
    yield return Case("a step with a fraction", $"const half = step / 2; for (let i = 0; i < d.length; i += half) {{ {Pass} }}");
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherRead_LeavesADouble(string loop) => Assert.That(Same(Source(loop)), Does.Not.Contain("std::int64_t i"));

  [Test]
  public void AComparisonInTheLoop_ReadsThePosition()
    => Assert.That(Same(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} if (i + step >= d.length) t++; if (3 > i) t += 2; }}")), Does.Contain("i + step) >= static_cast<std::int32_t>(d.size())").And.Contain("std::int64_t i = 0LL"));

  [Test]
  public void WithoutThePass_ItStaysADouble() => Assert.Multiple(() => {
    var module = Import(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}"));
    Assert.That(Written(Legalized(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Does.Contain("double i = 0.0"));
    Assert.That(CppBlockPositions.Run(Import("export function f(n) { return n | 0; }")), Is.InstanceOf<IrModule>());
  });

  // ---- The slices -------------------------------------------------------------------------------

  private static readonly long[] _bounds = [long.MinValue, long.MinValue + 1, int.MinValue - 1L, int.MinValue, -6, -5, -4, -1, 0, 1, 4, 5, 6, int.MaxValue, int.MaxValue + 1L, long.MaxValue];

  /// <summary>A module whose slice takes positions of 64 bits, and the name of that.</summary>
  private static (IrModule Module, IrFunction Slice) Far() {
    var module = CppBlockPositions.Run(Import(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}")));
    return (module, module.Functions.Single(CppBlockPositions.IsFar));
  }

  [Test]
  public void ABoundOf64Bits_IsClampedAsTheSaturatedOne() {
    var (module, slice) = Far();
    var (d, k, s, e) = (L("d", slice.ReturnType), L("k", IrType.I32), L("s", IrType.I64), L("e", IrType.I64));
    var part = L("part", slice.ReturnType);
    // Five elements 1 to 5: what is left of them is one number.
    var calling = Function("g", IrType.I32, [s, e],
      new IrDeclare(d, new IrCollection(IrCollectionOp.ListNew, slice.ReturnType, [])),
      new IrDeclare(k, I(1)),
      new IrWhile(Bin(IrBinaryOp.LessOrEqual, R(k), I(5)), Block(
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(d), Element(R(k), slice)])), new IrAssign(k, Bin(IrBinaryOp.Add, R(k), I(1))))),
      new IrDeclare(part, new IrCall(slice.Name, slice.ReturnType, [R(d), R(s), R(e)])),
      new IrIf(Bin(IrBinaryOp.Equal, Count(part), I(0)), Block(new IrReturn(I(0))), null),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Count(part), I(10)), new IrConvert(IrType.I32, new IrCollection(IrCollectionOp.ListGet, slice.ReturnType.Element!, [R(part), I(0)]), slice.ReturnType.Element!.IsFloat ? IrConversion.Trap : IrConversion.Wrap))));
    module = module with { Functions = [.. module.Functions, calling] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    foreach (var from in _bounds)
      foreach (var to in _bounds) {
        var (first, last) = (Clamped(from), Clamped(to));
        Assert.That(IrInterpreter.Run(module, "g", [IrValue.Of(IrType.I64, from), IrValue.Of(IrType.I64, to)]).Value!.ToString(), Is.EqualTo($"{(last > first ? ((last - first) * 10) + first + 1 : 0)}"), $"slice({from}, {to})");
      }

    static long Clamped(long bound) => Math.Clamp(bound < 0 ? Math.Max(bound, int.MinValue) + 5 : bound, 0, 5);
    static IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);
    static IrExpr Element(IrExpr value, IrFunction slice) => slice.ReturnType.Element! == IrType.I32 ? value : new IrConvert(slice.ReturnType.Element!, value);
  }

  [Test]
  public void ASliceThatIsAValue_KeepsItsBounds() {
    var (_, slice) = Far();
    var module = Import(Source($"for (let i = 0; i < d.length; i += step) {{ {Pass} }}"));
    var type = IrType.Function(slice.ReturnType, slice.ReturnType, IrType.I32, IrType.I32);
    var naming = Function("g", false, type, [], new IrReturn(new IrFunctionRef(type, slice.Name)));
    module = module with { Functions = [.. module.Functions, naming] };
    Assert.That(CppBlockPositions.Run(module), Is.SameAs(module));
  }

  // ---- The for ----------------------------------------------------------------------------------

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _by = L("by", IrType.F64);

  private static string Loop(params IrStmt[] body) {
    var module = new IrModule("M", [Function("f", IrType.F64, [_n, _by], [new IrDeclare(_x, F64(0)), .. body, new IrReturn(F64(1))])]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Written(module);
  }

  private static IrAssign Step(IrExpr by) => new(_x, Bin(IrBinaryOp.Add, R(_x), by));

  private static IrExpr Below() => Bin(IrBinaryOp.Less, R(_x), F64(9));

  [Test]
  public void AStepByAVariable_StandsInTheFor() => Assert.Multiple(() => {
    var work = new IrAssign(_n, Bin(IrBinaryOp.Xor, R(_n), I(3)));
    var own = L("own", IrType.F64);
    Assert.That(Loop(new IrWhile(Below(), Block(work, Step(R(_by))))), Does.Contain("for (double x = 0.0; x < 9.0; x += by) {"));
    Assert.That(Loop(new IrFor(Below(), Block(work), Block(Step(R(_by))))), Does.Contain("for (double x = 0.0; x < 9.0; x += by) {"));
    Assert.That(Loop(new IrWhile(Below(), Block(new IrDeclare(own, new IrConvert(IrType.F64, R(_n))), work, Step(R(own))))), Does.Contain("while (x < 9.0) {"), "declared in the loop");
    Assert.That(Loop(new IrWhile(Below(), Block(new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(new IrContinue()), null), work, Step(R(_by))))), Does.Contain("while (x < 9.0) {"), "a continue");
    Assert.That(Loop(new IrWhile(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(work, Step(R(_by))))), Does.Contain("while (n < 3) {"), "another condition");
    Assert.That(Loop(new IrWhile(Below(), Block(work, Step(new IrIntrinsic(IrIntrinsicOp.Sqrt, IrType.F64, [R(_by)]))))), Does.Contain("while (x < 9.0) {"), "more than a sum");
  });

}
