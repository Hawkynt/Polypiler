using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Variables that may hold <c>-0</c> and are integers in C++ where nothing tells it from 0 (#4331). Every module is run by
/// the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppZeroSignTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _p = L("p", IrType.F64);
  private static readonly IrLocal _q = L("q", IrType.F64);

  private static readonly int[] _arguments = [int.MinValue, -65, -64, -63, -8, -1, 0, 1, 8, 31, 32, 63, 64, 65, int.MaxValue];

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrBinary Mod(IrExpr left, double right) => Bin(IrBinaryOp.Remainder, left, F64(right));

  private static IrIntrinsic Word(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrIntrinsic Of(IrIntrinsicOp op, IrExpr value) => new(op, IrType.F64, [value]);

  private static IrIf Return(IrExpr condition, IrExpr value) => new(condition, Block(new IrReturn(value)), null);

  /// <summary>A function of <c>n</c> whose <c>p</c> is <c>n % 8</c>, of which <c>-8</c> makes <c>-0</c>.</summary>
  private static IrModule Module(IrType type, params IrStmt[] body)
    => new("M", [Function("f", type, [_n], [new IrDeclare(_p, Mod(Float(R(_n)), 8)), .. body])]);

  /// <summary>A result that is a word of <c>p</c>, which alone would make it an integer.</summary>
  private static IrModule Read(params IrStmt[] body) => Module(IrType.I32, [new IrDeclare(_s, Word(R(_p))), .. body, new IrReturn(R(_s))]);

  /// <summary>Reads <c>p</c>, or what is computed of it, in an expression, and tells the sign of a zero that gives.</summary>
  private static IrModule Signed(IrExpr value) => Read(new IrDeclare(_q, value), Return(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, F64(1), R(_q)), F64(0)), I(-1)));

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The type of <c>p</c> afterwards, the module well typed and its results those of before.</summary>
  private static string TypeOf(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in _arguments)
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
    return lowered.Functions[0].Locals.Single(local => local.Name == "p").Type.ToString();
  }

  /// <summary>The rotation of a 64-bit word in two halves, as OpCodes of the Cipher corpus writes it.</summary>
  [Test]
  public void TheCountOfARotation_IsAnInteger() {
    IrExpr Shifted(IrExpr count) => Bin(IrBinaryOp.ShiftLeft, I(0x1234567), Bin(IrBinaryOp.And, Word(count), I(31)));
    var module = Module(IrType.I32,
      Return(Bin(IrBinaryOp.Equal, R(_p), F64(0)), I(1)),
      Return(Bin(IrBinaryOp.Less, R(_p), F64(4)), Shifted(Bin(IrBinaryOp.Subtract, F64(32), R(_p)))),
      new IrAssign(_p, Bin(IrBinaryOp.Subtract, R(_p), F64(4))),
      new IrReturn(Shifted(R(_p))));
    Assert.That(TypeOf(module), Is.EqualTo("i32"));
    Assert.That(IrTree.Nodes(CppWholeNumbers.Run(module).Functions[0].Body).Any(node => node.Type.IsFloat), Is.False, "no float is left");
  }

  /// <summary>Behind <c>p = p % d</c> the variable is below <c>d</c> and above <c>-d</c>, so that a step from there stays in 32 bits; any other write ends that.</summary>
  [TestCase(64.0, 0, "i32")]
  [TestCase(64.0, 1, "i32")]
  [TestCase(1.0, 0, "i32")]
  [TestCase(2147483617.0, 0, "i32")]
  [TestCase(2147483618.0, 0, "i64")]
  [TestCase(64.0, 2, "i64")]
  public void BehindARemainder_AVariableIsBelowItsDivisor(double divisor, int between, string type) {
    IrStmt[] steps = between switch {
      0 => [],
      1 => [Return(Bin(IrBinaryOp.Less, R(_p), F64(4)), I(1))],
      _ => [new IrAssign(_p, Float(R(_n)))]
    };
    IrStmt[] body = [new IrDeclare(_p, Float(R(_n))), new IrAssign(_p, Mod(R(_p), divisor)), .. steps, new IrAssign(_p, Bin(IrBinaryOp.Subtract, R(_p), F64(32))), new IrReturn(Word(R(_p)))];
    Assert.That(TypeOf(new("M", [Function("f", IrType.I32, [_n], body)])), Is.EqualTo(type));
  }

  private static IEnumerable<TestCaseData> Blind() {
    static TestCaseData Case(string name, params IrStmt[] body) => new TestCaseData(Read(body)).SetName($"NothingSeesTheZero_{name}");
    static IrAssign Sum(IrExpr value) => new(_s, Bin(IrBinaryOp.Add, R(_s), Word(value)));
    foreach (var op in new[] { IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual })
      yield return Case($"{op}", Return(Bin(op, R(_p), F64(-0.0)), I(9)));
    foreach (var op in new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply })
      yield return Case($"{op}", Sum(Bin(op, R(_p), F64(-3))), Sum(Bin(op, F64(-3), R(_p))));
    yield return Case("Conversion", new IrAssign(_s, new IrConvert(IrType.I32, R(_p), IrConversion.Trap)));
    yield return Case("ToUint32", new IrAssign(_s, new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_p)]))));
    yield return Case("Negate", Sum(new IrUnary(IrUnaryOp.Negate, R(_p))));
    yield return Case("Truncate", Sum(Of(IrIntrinsicOp.Truncate, R(_p))), Sum(Of(IrIntrinsicOp.Floor, R(_p))));
    yield return Case("AChoice", Sum(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(3)), R(_p), F64(5))));
    yield return Case("AStep", new IrExprStmt(new IrStep(R(_p), true, true, false)), Sum(R(_p)));
    yield return Case("AValueNobodyReads", new IrExprStmt(R(_p)));
    yield return Case("ABlock", Sum(new IrBlockValue(Block(new IrAssign(_p, Mod(Bin(IrBinaryOp.Add, R(_p), F64(1)), 3))), R(_p))));
    yield return Case("AnotherVariable", new IrDeclare(_q, Bin(IrBinaryOp.Multiply, R(_p), F64(2))), Sum(R(_q)));
    yield return Case("ABoundVariable", new IrDeclare(_q, null), Sum(new IrBind(_q, R(_p))), Sum(R(_q)));
  }

  [TestCaseSource(nameof(Blind))]
  public void AVariable_IsAnInteger(IrModule module) => Assert.That(TypeOf(module), Is.EqualTo("i32"));

  private static IEnumerable<TestCaseData> Seeing() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"SomethingSeesTheZero_{name}");
    yield return Case("AQuotient", Read(Return(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, F64(1), R(_p)), F64(0)), I(-1))));
    yield return Case("TheResult", Module(IrType.F64, Return(Bin(IrBinaryOp.Equal, Word(R(_p)), I(3)), F64(1)), new IrReturn(R(_p))));
    yield return Case("AnotherVariable", Signed(R(_p)));
    yield return Case("AProduct", Signed(Bin(IrBinaryOp.Multiply, R(_p), F64(2))));
    yield return Case("ADifference", Signed(Bin(IrBinaryOp.Subtract, R(_p), F64(0))));
    yield return Case("ANegation", Signed(new IrUnary(IrUnaryOp.Negate, R(_p))));
    yield return Case("ARounding", Signed(Of(IrIntrinsicOp.Truncate, R(_p))));
    yield return Case("AChoice", Signed(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(3)), R(_p), F64(5))));
    yield return Case("ABlock", Signed(new IrBlockValue(Block(), R(_p))));
    yield return Case("AStep", Signed(new IrStep(R(_p), true, true, false)));
    yield return Case("ABoundVariable", Read(new IrDeclare(_q, null), new IrAssign(_s, Word(new IrBind(_q, R(_p)))), Return(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, F64(1), R(_q)), F64(0)), I(-1))));
  }

  [TestCaseSource(nameof(Seeing))]
  public void AVariable_KeepsItsZero(IrModule module) => Assert.That(TypeOf(module), Is.EqualTo("f64"));

  /// <summary>
  /// A function that returns a pair, called with integers by one that returns it to others: the integer copy has a second one
  /// with the pair in the frame, and the calls of the module take that. Without a call that works with the pair there is none.
  /// </summary>
  [TestCase(true)]
  [TestCase(false)]
  public void AnIntegerCopy_ReturnsItsPairInTheFrame(bool isRead) {
    var pair = IrType.Array(IrType.I32);
    var r = L("r", pair);
    var turned = Function("g", pair, [_p], [new IrAssign(_p, Mod(R(_p), 64)), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, pair, [Word(R(_p)), Word(Bin(IrBinaryOp.Subtract, F64(32), R(_p)))]))]) with { IsPublic = true };
    var other = Function("h", pair, [_n], [new IrReturn(new IrCall("g", pair, [Bin(IrBinaryOp.Subtract, F64(64), Float(R(_n)))]))]) with { IsPublic = true };
    var reads = Function("f", IrType.I32, [_n], [new IrDeclare(r, new IrCall("h", pair, [R(_n)])), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(r), I(0)), new IrArrayLoad(R(r), I(1))))]) with { IsPublic = true };
    var module = new IrModule("M", isRead ? [turned, other, reads] : [turned, other]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = string.Concat(CppEmitter.Emit(CppEmitter.Legalize(module, () => throw new InvalidOperationException("no library"), CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));
    Assert.That(text, Does.Contain("static std::vector<std::int32_t> g_whole("), "the pair others get");
    Assert.That(text, isRead ? Does.Contain("static std::array<std::int32_t, 2> g_whole_frames(").And.Contain("static std::array<std::int32_t, 2> h_frames(") : Does.Not.Contain("_frames"));
  }

  /// <summary>An integer copy whose pair nobody but the module gets returns it in the frame itself; one that is also given an array of the heap gives way to its copy.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AnIntegerCopyOfTheModuleAlone_NeedsNoOther(bool isGiven) {
    var pair = IrType.Array(IrType.I32);
    var (r, a) = (L("r", pair), L("a", pair));
    IrLocal[] taken = isGiven ? [a, _p] : [_p];
    IrExpr first = isGiven ? new IrArrayLoad(R(a), I(0)) : I(3);
    var turned = Function("g", pair, taken, [new IrAssign(_p, Mod(R(_p), 64)), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, pair, [Word(R(_p)), Bin(IrBinaryOp.Add, first, Word(Bin(IrBinaryOp.Subtract, F64(32), R(_p))))]))]) with { IsPublic = true };
    IrFunction Reads(string name, IrLocal[] parameters, params IrExpr[] given) => Function(name, IrType.I32, parameters, [
      new IrDeclare(r, new IrCall("g", pair, [.. given, Bin(IrBinaryOp.Subtract, F64(64), Float(R(_n)))])), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(r), I(0)), new IrArrayLoad(R(r), I(1))))]) with { IsPublic = true };
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, pair, [R(_n), I(5)]);
    var module = new IrModule("M", isGiven ? [turned, Reads("f", [_n], made), Reads("h", [a, _n], R(a))] : [turned, Reads("f", [_n])]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = string.Concat(CppEmitter.Emit(CppEmitter.Legalize(module, () => throw new InvalidOperationException("no library"), CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));
    Assert.That(text, Does.Contain($"static std::array<std::int32_t, 2> {(isGiven ? "g_whole_frames" : "g_whole")}(").And.Not.Contain("static std::vector"));
    Assert.That(text.Contains("_frames", StringComparison.Ordinal), Is.EqualTo(isGiven));
  }

  /// <summary>A closure may do anything with what it captures.</summary>
  [Test]
  public void WhatAClosureReads_IsSeen() {
    var lambda = new IrLambda(IrType.Function(IrType.F64), [_p], [], [], Block(new IrReturn(R(_p))));
    Assert.That(CppZeroSigns.Of(Block(new IrDeclare(_p, F64(1)), new IrExprStmt(lambda))).Seen(true), Is.EquivalentTo(new[] { _p }));
  }

  /// <summary>Two variables made of one another are seen where one of them is.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void ARing_IsSeenAsAWhole(bool returned) {
    var body = Block(new IrAssign(_p, R(_q)), new IrAssign(_q, R(_p)), returned ? new IrReturn(R(_q)) : new IrReturn(Word(R(_q))));
    Assert.That(CppZeroSigns.Of(body).Seen(true), Is.EquivalentTo(returned ? new[] { _p, _q } : []));
  }

}
