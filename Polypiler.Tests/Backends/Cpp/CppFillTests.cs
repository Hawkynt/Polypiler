using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// New arrays that are filled as they are made (#4443): the array alone where the value is the zero it holds, else one constructor
/// with the value. The function of the frontend is told by its body; whatever is not a new array keeps the call.
/// </summary>
[TestFixture]
public sealed class CppFillTests {

  private static readonly IrType _words = IrType.Array(IrType.I32);
  private static readonly IrLocal _a = L("a", _words), _v = L("v", IrType.I32), _n = L("n", IrType.I32), _x = L("x", _words);

  private static IrIntrinsic View(IrLocal array) => new(IrIntrinsicOp.ViewOf, IrType.Span(array.Type.Element!), [R(array)]);

  private static IrStmt FillOf(IrExpr range, IrExpr value) => new IrExprStmt(new IrIntrinsic(range.Type.IsArray ? IrIntrinsicOp.ArrayFill : IrIntrinsicOp.ViewFill, IrType.Void, [range, value]));

  private static IrFunction Filler(IrStmt? fill = null, IrLocal? result = null, bool isPublic = false, IrStmt? behind = null)
    => Function("fill", isPublic, _words, [_a, _v], [fill ?? FillOf(View(_a), R(_v)), .. behind is null ? System.Array.Empty<IrStmt>() : [behind], new IrReturn(R(result ?? _a))]);

  private static IrCall Filled(IrExpr array, IrExpr value) => new("fill", _words, [array, value]);

  private static IrNewArray New(IrExpr length) => new(_words, length);

  private static IrExpr Sum(IrLocal array) => Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrArrayLength(R(array)), I(1000)),
    new IrConditional(Bin(IrBinaryOp.Greater, new IrArrayLength(R(array)), I(0)), new IrArrayLoad(R(array), I(0)), I(5)));

  private static IrModule Module(IrExpr made, IrFunction? filler = null) => new("M", [Function("f", IrType.I32, [_n], new IrDeclare(_x, made), new IrReturn(Sum(_x))), filler ?? Filler()]);

  private static string Ran(IrModule module, long n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return ran.Trap is { } trap ? $"{trap}" : $"{ran.Value}";
  }

  /// <summary>What is left of the call: <c>call</c>, <c>zeros</c> for the new array alone, <c>filled</c> for one made with its value.</summary>
  private static string Shape(IrModule module) {
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(after)), Is.Empty);
    foreach (var n in new long[] { -1, 0, 1, 3 })
      Assert.That(Ran(after, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    Assert.That(CppFills.Run(after), Is.SameAs(after), "a second run finds nothing");
    var isCalled = IrTree.Nodes(after.Functions[0].Body).OfType<IrCall>().Any(call => call.Function == "fill");
    Assert.That(ReferenceEquals(after, module), Is.EqualTo(isCalled));
    return isCalled ? "call" : CppFills.Written(after).Count == 1 ? "filled" : "zeros";
  }

  [TestCase(0L, "zeros")]
  [TestCase(1L, "filled")]
  [TestCase(-1L, "filled")]
  public void ANewArray_IsMadeWithItsValue(long value, string shape) => Assert.Multiple(() => {
    Assert.That(Shape(Module(Filled(New(R(_n)), I(value)))), Is.EqualTo(shape));
    Assert.That(Shape(Module(Filled(New(R(_n)), I(9)), Filler(FillOf(View(_a), I(value))))), Is.EqualTo(shape), "the function has the constant");
    Assert.That(Shape(Module(Filled(New(R(_n)), I(value)), Filler(FillOf(R(_a), R(_v))))), Is.EqualTo(shape), "of the array itself");
  });

  [TestCase(0.0, "zeros")]
  [TestCase(-0.0, "filled")]
  [TestCase(0.5, "filled")]
  public void AZeroOfFloats_IsToldByItsBits(double value, string shape) {
    var type = IrType.Array(IrType.F64);
    var (a, v, x) = (L("a", type), L("v", IrType.F64), L("x", type));
    var module = new IrModule("M", [
      Function("f", IrType.F64, [_n], new IrDeclare(x, new IrCall("fill", type, [new IrNewArray(type, Bin(IrBinaryOp.Add, R(_n), I(1))), F64(value)])), new IrReturn(Bin(IrBinaryOp.Divide, F64(1), new IrArrayLoad(R(x), I(0))))),
      Function("fill", false, type, [a, v], FillOf(View(a), R(v)), new IrReturn(R(a)))
    ]);
    Assert.That(Shape(module), Is.EqualTo(shape));
  }

  [Test]
  public void AVariable_IsAValueToo() => Assert.That(Shape(Module(Filled(New(I(2)), R(_n)))), Is.EqualTo("filled"));

  [Test]
  public void AValueThatMayTrap_KeepsTheCall() => Assert.That(Shape(Module(Filled(New(R(_n)), Bin(IrBinaryOp.Divide, I(8), R(_n))))), Is.EqualTo("call"));

  [Test]
  public void AnArrayThatIsNotNew_KeepsTheCall() => Assert.Multiple(() => {
    Assert.That(Shape(Module(Filled(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _words, [I(1), R(_n)]), I(0)))), Is.EqualTo("call"), "one with elements");
    var twice = CppFills.Run(Module(Filled(Filled(New(R(_n)), I(3)), I(0))));
    Assert.That(IrTree.Nodes(twice.Functions[0].Body).OfType<IrCall>().Select(call => call.Function), Is.EqualTo(new[] { "fill", "$filled0" }), "one that was filled");
    Assert.That(Ran(twice, 2), Is.EqualTo("2000"));
  });

  private static IEnumerable<TestCaseData> Others() {
    yield return new TestCaseData(Filler(isPublic: true)).SetArgDisplayNames("public");
    yield return new TestCaseData(Filler(FillOf(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [R(_a), I(0), new IrArrayLength(R(_a))]), R(_v)))).SetArgDisplayNames("a part");
    yield return new TestCaseData(Filler(FillOf(View(_a), new IrArrayLength(R(_a))))).SetArgDisplayNames("another value");
    yield return new TestCaseData(Filler(behind: new IrExprStmt(I(1)))).SetArgDisplayNames("another statement");
    yield return new TestCaseData(Filler(new IrExprStmt(I(1)))).SetArgDisplayNames("no fill");
    yield return new TestCaseData(new IrFunction("fill", false, _words, [_a, _v], [], new([FillOf(View(_a), R(_v)), new IrReturn(New(I(1)))]))).SetArgDisplayNames("another array");
    yield return new TestCaseData(Function("fill", false, _words, [_a, _v], FillOf(View(_a), R(_v)), new IrAssign(_a, New(I(1))), new IrReturn(R(_a)))).SetArgDisplayNames("a replaced parameter");
  }

  [TestCaseSource(nameof(Others))]
  public void AnotherFunction_KeepsTheCall(IrFunction filler) {
    var module = Module(Filled(New(I(3)), I(4)), filler);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(CppFills.Run(module), Is.SameAs(module));
  }

  /// <summary>A function a program has itself: it is a constructor where every argument it does not read is a constant.</summary>
  [TestCase(false, false, false, true)]
  [TestCase(true, true, false, true)]
  [TestCase(true, true, true, false)]
  [TestCase(false, true, true, false)]
  public void AFunctionThatMakesAFilledArray_IsAConstructor(bool hasLength, bool hasValue, bool isComputed, bool isWritten) {
    var (n, v, r) = (L("n", IrType.I32), L("v", IrType.I32), L("r", _words));
    var made = Function("made", false, _words, [n, v], new IrDeclare(r, New(hasLength ? I(3) : R(n))), FillOf(R(r), hasValue ? I(7) : R(v)), new IrReturn(R(r)));
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], new IrDeclare(_x, new IrCall("made", _words, [I(5), isComputed ? R(_n) : I(9)])), new IrReturn(Sum(_x))), made]);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(CppFills.Written(module), Has.Count.EqualTo(isWritten ? 1 : 0));
      Assert.That(Emitted(module), isWritten ? Does.Contain(hasLength ? "std::array<std::int32_t, 3> x{};\n  x.fill(7);" : "std::vector<std::int32_t> x(5, 9);") : Does.Contain("made("));
    });
  }

  [Test]
  public void TheFills_AreAnOptionOfTheLegalization() {
    static bool Calls(TargetPassOptions? passes) => CppEmitter.Legalize(Module(Filled(New(R(_n)), I(7))), () => throw new System.InvalidOperationException(), passes: passes).Functions.Any(function => function.Name == "fill");
    Assert.Multiple(() => {
      Assert.That(CppEmitter.Fills.Id, Is.EqualTo("O0011"));
      Assert.That(Calls(null), Is.False);
      Assert.That(Calls(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0011" } }), Is.True);
      Assert.That(Calls(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.True);
    });
  }

  [Test]
  public void ASmallArrayInAnExpression_IsMadeInTheFrame() {
    var (n, v, r) = (L("n", IrType.I32), L("v", IrType.I32), L("r", _words));
    var module = new IrModule("M", [
      Function("f", IrType.I32, [_n], new IrReturn(new IrArrayLoad(new IrCall("made", _words, [I(3), R(_n)]), I(1)))),
      Function("made", false, _words, [n, v], new IrDeclare(r, New(I(3))), FillOf(R(r), R(v)), new IrReturn(R(r)))
    ]);
    Assert.That(Emitted(module), Does.Contain("ply_filled_frame<std::array<std::int32_t, 3>>(n)"));
  }

  private static string Source(IrExpr made) => Emitted(CppFills.Run(Module(made)));

  private static string Emitted(IrModule module) => CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;

  [Test]
  public void TheValue_IsAnArgumentOfTheConstructor() => Assert.Multiple(() => {
    Assert.That(Source(Filled(New(I(3)), I(7))), Does.Contain("std::vector<std::int32_t> x(3, 7);").And.Not.Contain("fill"));
    Assert.That(Source(Filled(New(R(_n)), I(7))), Does.Contain("std::vector<std::int32_t> x = ply_filled_array<std::int32_t>(n, 7);").And.Not.Contain("ply_new_array"));
    Assert.That(Source(Filled(New(I(3)), I(0))), Does.Contain("std::array<std::int32_t, 3> x{};"));
  });

  // --- the next statement fills the array (#4710) ----------------------------------------------------

  /// <summary>What two statements become: <c>zeros</c>, <c>filled</c>, or <c>both</c> where they stay.</summary>
  private static string Joined(IrStmt made, IrStmt fill, IrType? element = null, params IrStmt[] behind) {
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], [new IrDeclare(_a, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _words, [I(8)])), made, .. behind, fill, new IrReturn(new IrArrayLength(R(element is null ? _x : L("x", IrType.Array(element)))))])]);
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(after)), Is.Empty);
    foreach (var n in new long[] { -1, 0, 1, 3 })
      Assert.That(Ran(after, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    if (IrTree.Nodes(after.Functions[0].Body).OfType<IrIntrinsic>().Any(node => node.Op is IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ViewFill)) {
      Assert.That(after, Is.SameAs(module));
      return "both";
    }

    Assert.That(CppFills.Run(after), Is.SameAs(after), "a second run finds nothing");
    return CppFills.Written(after).Count == 1 ? "filled" : "zeros";
  }

  private static IrIntrinsic Part(IrExpr start, IrExpr count) => new(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [R(_x), start, count]);

  [TestCase(0L, "zeros")]
  [TestCase(-1L, "filled")]
  public void TheNextStatement_FillsAllOfIt(long value, string shape) => Assert.Multiple(() => {
    var made = new IrDeclare(_x, New(R(_n)));
    Assert.That(Joined(made, FillOf(R(_x), I(value))), Is.EqualTo(shape), "the array");
    Assert.That(Joined(made, FillOf(View(_x), I(value))), Is.EqualTo(shape), "a view of it");
    Assert.That(Joined(made, FillOf(Part(I(0), R(_n)), I(value))), Is.EqualTo(shape), "with the length it was made with");
    Assert.That(Joined(made, FillOf(Part(I(0), new IrArrayLength(R(_x))), I(value))), Is.EqualTo(shape), "with its length");
    Assert.That(Joined(new IrDeclare(_x, New(I(2000))), FillOf(Part(I(0), I(2000)), I(value))), Is.EqualTo(shape), "with a constant length");
  });

  /// <summary>An array of up to 4096 bytes may stand in the frame, which asks for no memory; the zeros it holds are left out all the same.</summary>
  [TestCase(1, 7L, "both")]
  [TestCase(1024, 7L, "both")]
  [TestCase(1025, 7L, "filled")]
  [TestCase(1024, 0L, "zeros")]
  public void ASmallArray_IsLeftToTheFrame(int length, long value, string shape) => Assert.That(Joined(new IrDeclare(_x, New(I(length))), FillOf(R(_x), I(value))), Is.EqualTo(shape));

  [Test]
  public void ASmallArrayInTwoSteps_IsFilledInTheFrame()
    => Assert.That(Emitted(new IrModule("M", [Function("f", IrType.I32, [_n], new IrDeclare(_x, New(I(4))), FillOf(R(_x), I(7)), new IrReturn(new IrArrayLoad(R(_x), R(_n))))])), Does.Contain("std::array<std::int32_t, 4> x{};\n").And.Contain("std::fill(x.begin(), x.end(), 7);"));

  [Test]
  public void AnotherFill_StaysBehindTheArray() => Assert.Multiple(() => {
    var made = new IrDeclare(_x, New(R(_n)));
    Assert.That(Joined(new IrDeclare(_x, New(I(2000))), FillOf(Part(I(0), I(1999)), I(7))), Is.EqualTo("both"), "a part");
    Assert.That(Joined(new IrDeclare(_x, New(I(2000))), FillOf(Part(I(1), I(1999)), I(7))), Is.EqualTo("both"), "from 1 on");
    Assert.That(Joined(made, FillOf(Part(I(0), new IrArrayLength(R(_a))), I(7))), Is.EqualTo("both"), "the length of another array");
    Assert.That(Joined(made, FillOf(R(_a), I(7))), Is.EqualTo("both"), "another array");
    Assert.That(Joined(made, FillOf(View(_a), I(7))), Is.EqualTo("both"), "a view of another array");
    Assert.That(Joined(made, FillOf(R(_x), new IrArrayLength(R(_x)))), Is.EqualTo("both"), "a value that reads the array");
    Assert.That(Joined(made, FillOf(R(_x), Bin(IrBinaryOp.Divide, I(8), R(_n)))), Is.EqualTo("both"), "a value that may trap");
    Assert.That(Joined(made, FillOf(R(_x), I(7)), null, new IrAssign(_n, I(2))), Is.EqualTo("both"), "a statement in between");
    Assert.That(Joined(new IrDeclare(_x, R(_a)), FillOf(R(_x), I(7))), Is.EqualTo("both"), "no new array");
  });

  [TestCase(0.0, "zeros")]
  [TestCase(-0.0, "filled")]
  public void AZeroOfFloatsInTwoSteps_IsToldByItsBits(double value, string shape) {
    var x = L("x", IrType.Array(IrType.F64));
    Assert.That(Joined(new IrDeclare(x, new IrNewArray(x.Type, R(_n))), FillOf(R(x), F64(value)), IrType.F64), Is.EqualTo(shape));
  }

  [Test]
  public void ArraysOfTexts_AreFilledBehind() {
    var x = L("x", IrType.Array(IrType.Array(IrType.I32)));
    Assert.That(CppFills.Run(new IrModule("M", [Function("f", IrType.I32, [_a], new IrDeclare(x, new IrNewArray(x.Type, I(2))), FillOf(R(x), R(_a)), new IrReturn(I(1)))])).Functions, Has.Count.EqualTo(1));
  }

  /// <summary>Every place a new array is given to, by the source a program has.</summary>
  private const string Steps = """
    using System;
    public sealed class Finder { private int[] _head; private readonly byte[] _seen; public Finder(int n) { _head = new int[n + 4]; Array.Fill(_head, -1); _seen = new byte[8]; _seen.AsSpan().Fill(3); } public int Next(int n) { var s = _head[n] * 10 + _seen[n]; _head = new int[n + 1]; Array.Fill(_head, n); return s * 100 + _head[n] + _head.Length; } }
    public static class Steps {
      public static int Declared(int n) { var a = new int[n + 2]; Array.Fill(a, -1); a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }
      public static int Given(int n) { var a = new int[1]; var s = a[0]; if (n > 0) { a = new int[n]; Array.Fill(a, n + 1); } return s + a[0] * 10 + a.Length; }
      public static int Fields(int n) => new Finder(n).Next(n);
      public static int Truths(int n) { var a = new bool[n + 1]; Array.Fill(a, true); return a[n] ? 1 : 0; }
      public static int Measured(int n) { var a = new int[n + 2]; Array.Fill(a, a.Length); a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }
      public static int Below(int n) { try { var a = new int[n - 2]; Array.Fill(a, 6); return a.Length == 0 ? 0 : a[0]; } catch (OverflowException) { return -5; } }
    }
    """;

  [Test]
  public void EveryPlaceOfAFilledArray_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Steps, "steps", """
    Declared: 11 2 -25 -106
    Given: 1 21 32 43
    Fields: -699 -697 -695 -693
    Truths: 1 1 1 1
    Measured: 14 42 160 602
    Below: -5 -5 0 6
    """, [0, 1, 2, 3], standard);

  [Test]
  public void TheArraysOfASource_AreFilledOnce() {
    var text = CppFrameArrayTests.Source(Legalize(ImportCSharp(Steps), CppProfile.Cpp20), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(text.Split("std::fill("), Has.Length.EqualTo(2), "of the array filled with its length alone");
      Assert.That(text, Does.Not.Contain("ply_fill("));
      Assert.That(text.Split("ply_filled_array<").Length, Is.GreaterThan(4));
    });
  }

}
