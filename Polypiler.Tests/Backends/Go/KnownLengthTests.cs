using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Comparisons with the length of an array or a list whose answer is known (#3923, #3927). The packages are built, run and compared with
/// .NET in <c>tests/features/lang/go/be-go-known-lengths.feature</c>.
/// </summary>
[TestFixture]
public sealed class KnownLengthTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  private static readonly IrLocal _a = L("a", _bytes);

  private static readonly IrLocal _b = L("b", _bytes);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _i = L("i", IrType.I32);

  private static IrArrayLength Length(IrLocal array) => new(R(array));

  private static IrNewArray New(IrExpr length) => new(_bytes, length);

  private static IrConvert U32(IrExpr value) => new(IrType.U32, value);

  /// <summary><c>uint32(len(a)) &gt; uint32(index)</c>, as the JavaScript frontend asks.</summary>
  private static IrBinary Has(IrLocal array, IrExpr index) => Bin(IrBinaryOp.Greater, U32(Length(array)), U32(index));

  private static IrFunction Private(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => Function(name, result, parameters, body) with { IsPublic = false };

  private static IrStmt Eval(string function, params IrExpr[] arguments) => new IrExprStmt(new IrCall(function, IrType.Void, arguments));

  /// <summary>What a function whose last statement returns a comparison gives after the pass; <see langword="null"/> where it still compares.</summary>
  private static bool? Answer(IrFunction function, params IrFunction[] others) => Answer(new IrModule("M", [function, .. others], []));

  private static bool? Answer(IrModule module) {
    var written = GoKnownLengths.Run(module);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    var value = ((IrReturn)written.Functions[0].Body.Statements[^1]).Value;
    if (value is IrConst constant)
      return constant.Value != 0;

    Assert.That(written, Is.SameAs(module));
    return null;
  }

  private static bool? Local(IrExpr made, IrExpr comparison, params IrStmt[] between)
    => Answer(Function("f", IrType.Bool, [_n], [new IrDeclare(_a, made), .. between, new IrReturn(comparison)]));

  private static string Text(IrModule module) => string.Join("\n", GoFixtures.Translate(module).Files!.Select(file => file.Content));

  /// <summary>The text of a C# class, its methods in Go.</summary>
  private static string Sharp(string source) => Text(PrototypeFixture.Import("S.cs", source));

  // ---- In a function --------------------------------------------------------------------------

  [TestCase(0, true)]
  [TestCase(15, true)]
  [TestCase(16, false)]
  [TestCase(17, false)]
  [TestCase(-1, false)]
  public void AnArrayOfSixteen_HasTheIndexesBelow(int index, bool has) => Assert.Multiple(() => {
    Assert.That(Local(New(I(16)), Has(_a, I(index))), Is.EqualTo(has));
    Assert.That(Local(New(I(16)), Bin(IrBinaryOp.Less, U32(I(index)), U32(Length(_a)))), Is.EqualTo(has), "the other way round");
  });

  [TestCase(IrBinaryOp.Equal, 4, true)]
  [TestCase(IrBinaryOp.NotEqual, 4, false)]
  [TestCase(IrBinaryOp.Less, 4, false)]
  [TestCase(IrBinaryOp.LessOrEqual, 4, true)]
  [TestCase(IrBinaryOp.Greater, 3, true)]
  [TestCase(IrBinaryOp.GreaterOrEqual, 5, false)]
  public void EveryComparison_IsAnswered(IrBinaryOp op, int bound, bool answer) => Assert.That(Local(New(I(4)), Bin(op, Length(_a), I(bound))), Is.EqualTo(answer));

  [Test]
  public void WhatMakesTheArray_GivesItsLength() => Assert.Multiple(() => {
    Assert.That(Local(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [C(IrType.U8, 1), C(IrType.U8, 2)]), Has(_a, I(1))), Is.True, "written out");
    Assert.That(Local(New(R(_n)), Bin(IrBinaryOp.Equal, Length(_a), R(_n))), Is.True, "a variable");
    Assert.That(Local(New(new IrArrayLength(New(I(3)))), Has(_a, I(2))), Is.True, "the length of another");
    var choice = new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), New(I(4)), New(I(6)));
    Assert.That(Local(choice, Has(_a, I(3))), Is.True, "of two, the shorter");
    Assert.That(Local(choice, Has(_a, I(6))), Is.False, "of two, the longer");
    Assert.That(Local(choice, Has(_a, I(4))), Is.Null, "of two, between");
    Assert.That(Local(choice with { WhenFalse = new IrNull(_bytes) }, Has(_a, I(3))), Is.Null, "or null");
    Assert.That(Local(New(new IrConvert(IrType.I32, F64(4), IrConversion.Saturate)), Has(_a, I(3))), Is.Null, "a float");
  });

  [Test]
  public void AConstantOfTheModule_IsItsNumber() => Assert.Multiple(() => {
    var (size, table) = (new IrModuleConst("SIZE", IrType.I32, [16]), new IrModuleConst("TABLE", _bytes, [1, 2, 3]));
    IrModule With(IrExpr made, IrExpr comparison) => new("M", [Function("f", IrType.Bool, [], new IrDeclare(_a, made), new IrReturn(comparison))], [size, table]);
    Assert.That(Answer(With(New(new IrConstRef(size)), Has(_a, I(15)))), Is.True);
    Assert.That(Answer(With(New(I(16)), Bin(IrBinaryOp.Equal, Length(_a), new IrConstRef(size)))), Is.True);
    Assert.That(Answer(With(New(I(4)), Bin(IrBinaryOp.Less, new IrArrayLength(new IrConstRef(table)), I(4)))), Is.True, "a table");
  });

  [Test]
  public void AGlobal_IsItsFirstValueWhereNothingWritesIt() => Assert.Multiple(() => {
    var size = new IrGlobal("size", IrType.I32, I(16));
    var table = new IrGlobal("table", _bytes, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [C(IrType.U8, 1)]));
    var other = new IrGlobal("other", _bytes, new IrGlobalRef(table));
    IrModule With(IrExpr comparison, params IrStmt[] between)
      => new("M", [Function("f", IrType.Bool, [], [.. between, new IrDeclare(_a, New(new IrGlobalRef(size))), new IrReturn(comparison)])], []) { Globals = [size, table, other] };
    Assert.That(Answer(With(Has(_a, I(15)))), Is.True);
    Assert.That(Answer(With(Has(_a, I(15)), new IrGlobalAssign(size, I(3)))), Is.Null, "written");
    Assert.That(Answer(With(Has(_a, I(15)), new IrExprStmt(new IrStep(new IrGlobalRef(size), true, true, false)))), Is.Null, "stepped");
    Assert.That(Answer(With(Bin(IrBinaryOp.Equal, new IrArrayLength(new IrGlobalRef(table)), I(1)))), Is.True, "an array");
    Assert.That(Answer(With(Bin(IrBinaryOp.Equal, new IrArrayLength(new IrGlobalRef(other)), I(1)))), Is.Null, "the array of another global");
    size = size with { Mutability = IrGlobalMutability.ReadOnly };
    Assert.That(Answer(With(Has(_a, I(15)))), Is.True, "read only");
  });

  /// <summary>An index that is read or stored in every run was one of the array: behind it, not in front.</summary>
  [Test]
  public void BehindAnAccess_ItsIndexIsInside() => Assert.Multiple(() => {
    bool? Given(IrExpr comparison, params IrStmt[] before) => Answer(Function("f", IrType.Bool, [_a, _n], [.. before, new IrReturn(comparison)]));
    var read = new IrArrayLoad(R(_a), I(5));
    Assert.That(Given(Has(_a, I(5)), new IrExprStmt(read)), Is.True);
    Assert.That(Given(Has(_a, I(3)), new IrExprStmt(read)), Is.True, "one below");
    Assert.That(Given(Has(_a, I(6)), new IrExprStmt(read)), Is.Null, "one above");
    Assert.That(Given(Has(_a, I(5)), new IrStore(R(_a), I(5), C(IrType.U8, 1))), Is.True, "stored");
    Assert.That(Given(Has(_a, R(_n)), new IrStore(R(_a), R(_n), C(IrType.U8, 1))), Is.True, "a variable");
    Assert.That(Given(Has(_a, R(_n)), new IrStore(R(_a), R(_n), C(IrType.U8, 1)), new IrAssign(_n, I(9))), Is.Null, "a variable written since");
    Assert.That(Given(Has(_a, I(5)), new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrExprStmt(read)), null)), Is.Null, "in a branch");
    var small = Bin(IrBinaryOp.Equal, new IrConvert(IrType.I32, new IrArrayLoad(R(_a), I(5))), I(1));
    Assert.That(Given(Has(_a, I(5)), new IrIf(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_n), I(3)), small), Block(), null)), Is.Null, "behind &&");
    Assert.That(Given(Has(_a, I(5)), new IrExprStmt(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(3)), read, C(IrType.U8, 0)))), Is.Null, "in a choice");
    Assert.That(Given(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Equal, new IrConvert(IrType.I32, read), I(1)), Has(_a, I(5)))), Is.Null, "in the same statement");
  });

  [Test]
  public void BehindATest_ItsAnswerIsKnown() => Assert.Multiple(() => {
    var leaves = new IrIf(Bin(IrBinaryOp.NotEqual, Length(_a), I(4)), Block(new IrReturn(C(IrType.Bool, 0))), null);
    Assert.That(Answer(Function("f", IrType.Bool, [_a], leaves, new IrReturn(Has(_a, I(3))))), Is.True);
    Assert.That(Answer(Function("f", IrType.Bool, [_a], leaves, new IrAssign(_a, New(I(2))), new IrReturn(Has(_a, I(3))))), Is.False, "another array since");
  });

  [Test]
  public void AnArrayThatMayBeAnother_KeepsItsTest() => Assert.Multiple(() => {
    var small = new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrAssign(_a, New(I(2)))), null);
    Assert.That(Local(New(I(4)), Has(_a, I(3)), small), Is.Null, "in a branch");
    Assert.That(Local(New(I(4)), Has(_a, I(1)), small), Is.True, "both have it");
    Assert.That(Local(New(I(4)), Has(_a, I(3)), new IrTry(Block(new IrAssign(_a, New(I(2)))), [new IrCatch(IrExceptionClass.Exception, null, null, Block())], null)), Is.Null, "in try");
    var closure = new IrLambda(IrType.Function(IrType.I32, []), [_a], [], [], Block(new IrAssign(_a, New(I(1))), new IrReturn(Length(_a))));
    Assert.That(Local(New(I(4)), Has(_a, I(3)), new IrExprStmt(closure)), Is.Null, "captured");
    Assert.That(Local(New(I(4)), Has(_a, I(3)), new IrExprStmt(new IrBlockValue(Block(new IrAssign(_n, I(1))), I(1)))), Is.Null, "a block value");
    Assert.That(Answer(Function("f", IrType.Bool, [], new IrDeclare(_a, null), new IrReturn(Has(_a, I(3))))), Is.Null, "without a value");
  });

  /// <summary>The element of a loop has the name and the type of an array in front of it, and the body gives it another one.</summary>
  [Test]
  public void TheElementOfALoop_IsAnotherArray() {
    var all = L("all", IrType.List(_bytes));
    var loop = new IrForEachCollection(R(all), EnumerationMode.Live, _a, null, Block(new IrIf(Has(_a, I(3)), Block(new IrReturn(C(IrType.Bool, 1))), null), new IrAssign(_a, New(I(4)))));
    var module = new IrModule("M", [Function("f", IrType.Bool, [all], Block(new IrDeclare(_a, New(I(4)))), loop, new IrReturn(C(IrType.Bool, 0)))], []);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(GoKnownLengths.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AComparisonThatDoesMore_Stays() => Assert.Multiple(() => {
    var effect = new IrFunction("g", false, IrType.I32, [], [], Block(new IrReturn(I(1))));
    var call = new IrCall("g", IrType.I32, []);
    Assert.That(Answer(Function("f", IrType.Bool, [], new IrDeclare(_a, New(I(4))), new IrReturn(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.And, call, I(1)), Length(_a)))), effect), Is.Null, "a call");
    Assert.That(Local(New(I(4)), Bin(IrBinaryOp.Less, new IrStep(R(_n), true, true, false), Length(_a))), Is.Null, "a write");
    Assert.That(GoKnownLengths.Run(Returning(IrType.Bool, [_n], Bin(IrBinaryOp.Less, I(1), I(2)))).Functions[0].Body.Statements[0], Is.EqualTo(new IrReturn(Bin(IrBinaryOp.Less, I(1), I(2)))), "no length");
  });

  /// <summary>The condition of a loop runs again behind its body, which may have written what it reads.</summary>
  [Test]
  public void TheConditionOfALoop_Stays() {
    var loop = new IrWhile(Has(_a, R(_i)), Block(new IrIf(Has(_a, R(_i)), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))), null)));
    var body = GoKnownLengths.Run(new IrModule("M", [Function("f", IrType.Void, [_a], new IrDeclare(_i, I(0)), loop)], [])).Functions[0].Body;
    var written = (IrWhile)body.Statements[1];
    Assert.That(written.Condition, Is.EqualTo(loop.Condition));
    Assert.That(((IrIf)written.Body.Statements[0]).Condition, Is.EqualTo(C(IrType.Bool, 1)));
  }

  /// <summary>Loops in loops are walked again and again; beyond the budget nothing is answered.</summary>
  [Test]
  public void AFunctionBeyondTheBudget_KeepsItsTests() {
    bool? Behind(int depth) {
      var body = Block();
      for (var level = 0; level < depth; ++level) {
        var counter = L($"i{level}", IrType.I32);
        body = Block(new IrDeclare(counter, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(counter), I(100)), Block(body, new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), I(1))))));
      }

      return Answer(Function("f", IrType.Bool, [_n], body, new IrDeclare(_a, New(I(4))), new IrDeclare(_b, New(I(4))), new IrIf(Has(_b, R(_n)), Block(), null), new IrReturn(Has(_a, I(3)))));
    }

    Assert.That(Behind(2), Is.True);
    Assert.That(Behind(9), Is.Null);
  }

  // ---- What the calls pass and give -----------------------------------------------------------

  private static IrFunction Asking(int index) => Private("g", IrType.Bool, [_b], new IrReturn(Has(_b, I(index))));

  /// <summary>What <c>g</c> answers, called from functions with these bodies.</summary>
  private static bool? Asked(int index, params IrStmt[][] callers)
    => Answer(Asking(index), [.. callers.Select((body, number) => Function($"f{number}", IrType.Void, [_n], body))]);

  private static IrStmt Pass(IrExpr array) => new IrExprStmt(new IrCall("g", IrType.Bool, [array]));

  [Test]
  public void AParameter_HasTheLengthsTheCallsPass() => Assert.Multiple(() => {
    Assert.That(Asked(3, [Pass(New(I(4)))]), Is.True);
    Assert.That(Asked(4, [Pass(New(I(4)))]), Is.False);
    Assert.That(Asked(3, [Pass(New(I(4))), Pass(New(I(9)))], [new IrDeclare(_a, New(I(6))), Pass(R(_a))]), Is.True, "the shortest");
    Assert.That(Asked(4, [Pass(New(I(4))), Pass(New(I(9)))]), Is.Null, "between");
    Assert.That(Asked(3, [Pass(New(R(_n)))]), Is.Null, "any length");
    Assert.That(Asked(3, [Pass(New(I(4))), Pass(new IrNull(_bytes))]), Is.Null, "or null");
    Assert.That(Asked(3), Is.Null, "no call");
    Assert.That(Asked(3, [new IrReturn(null), Pass(New(I(4)))]), Is.Null, "no call that runs");
    var loop = new IrWhile(new IrCall("g", IrType.Bool, [New(I(4))]), Block());
    Assert.That(Asked(3, [loop]), Is.Null, "the condition of a loop");
    var closure = new IrLambda(IrType.Function(IrType.Bool, []), [], [], [], Block(new IrReturn(new IrCall("g", IrType.Bool, [New(I(1))]))));
    Assert.That(Asked(3, [Pass(New(I(4))), new IrExprStmt(closure)]), Is.Null, "a closure");
    Assert.That(Asked(3, [Pass(New(I(4))), new IrExprStmt(new IrBlockValue(Block(), I(1)))]), Is.Null, "a caller that is not followed");
    Assert.That(Asked(3, [Pass(New(I(4))), new IrExprStmt(new IrFunctionRef(IrType.Function(IrType.Bool, [_bytes]), "g"))]), Is.Null, "a value");
  });

  [Test]
  public void AFunctionTheCallersOfThePackageReach_TakesAnyLength() {
    var caller = Function("f", IrType.Void, [], Pass(New(I(4))));
    Assert.That(Answer(Asking(3) with { IsPublic = true }, caller), Is.Null);
  }

  [Test]
  public void Lengths_GoThroughSeveralCallsAndEndInACircle() => Assert.Multiple(() => {
    var middle = Private("h", IrType.Void, [_a], Pass(R(_a)));
    Assert.That(Answer(Asking(3), middle, Function("f", IrType.Void, [], Eval("h", New(I(4))))), Is.True, "two levels");
    var circle = Private("g", IrType.Bool, [_b], Pass(R(_b)), new IrReturn(Has(_b, I(3))));
    Assert.That(Answer(circle, Function("f", IrType.Void, [], Pass(New(I(4))))), Is.Null, "calls itself");
  });

  [Test]
  public void AResult_HasTheLengthEveryReturnGives() => Assert.Multiple(() => {
    bool? Given(params IrStmt[] body) => Answer(Function("f", IrType.Bool, [_n], new IrDeclare(_a, new IrCall("g", _bytes, [R(_n)])), new IrReturn(Has(_a, I(3)))), Private("g", _bytes, [_n], body));
    var early = new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrReturn(New(I(4)))), null);
    Assert.That(Given(new IrReturn(New(I(4)))), Is.True);
    Assert.That(Given(early, new IrDeclare(_b, New(I(4))), new IrReturn(R(_b))), Is.True, "in a variable");
    Assert.That(Given(early, new IrReturn(New(I(5)))), Is.Null, "two lengths");
    Assert.That(Given(new IrDeclare(_b, New(I(4))), new IrAssign(_b, New(I(4))), new IrReturn(R(_b))), Is.Null, "in a variable written twice");
    Assert.That(Given(new IrReturn(new IrNull(_bytes))), Is.Null, "null");
    Assert.That(Given(new IrReturn(new IrCall("g", _bytes, [I(1)]))), Is.Null, "calls itself");
    Assert.That(Given(new IrExprStmt(new IrBlockValue(Block(), I(1))), new IrReturn(New(I(4)))), Is.Null, "a block value");
  });

  // ---- Methods ----------------------------------------------------------------------------------

  /// <summary>A method that asks and what makes it one other callers may reach.</summary>
  [TestCase("public sealed class C { private int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public int F() { return this.G(new byte[4]); } }", false, "private")]
  [TestCase("public sealed class C { public int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public int F() { return this.G(new byte[4]); } }", true, "exported")]
  [TestCase("public class C { protected virtual int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public int F() { return this.G(new byte[4]); } }", true, "virtual")]
  [TestCase("public sealed class C { public int X; internal C(byte[] b) { this.X = b.Length > 3 ? 1 : 0; } public static int F() { return new C(new byte[4]).X; } }", true, "a constructor")]
  public void AMethod_IsAskedByWhoeverReachesIt(string source, bool stays, string what) => Assert.That(Sharp(source).Contains("len(", StringComparison.Ordinal), Is.EqualTo(stays), what);

  /// <summary>What a method gives, a method passed on as a value, the fields of a class: C# to Go.</summary>
  [TestCase("public sealed class C { private byte[] M() { return new byte[4]; } public int F() { var a = this.M(); return a.Length > 3 ? 1 : 0; } }", false, "the result of a method")]
  [TestCase("public sealed class C { private int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public int F(int n) { System.Func<byte[], int> f = this.G; return f(new byte[n]) + this.G(new byte[4]); } }", true, "bound")]
  [TestCase("public sealed class C { private static int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public static int F() { return G(new byte[4]); } }", false, "static")]
  [TestCase("public sealed class C { public static int N = 4; public static int F() { var a = new byte[N]; return a.Length > 3 ? 1 : 0; } }", true, "a field a caller may write")]
  [TestCase("public interface I { int G(byte[] b); } public sealed class C : I { public int G(byte[] b) { return b.Length > 3 ? 1 : 0; } public int F() { return this.G(new byte[4]); } }", true, "of an interface")]
  public void AClass_IsFollowedWhereNobodyElseReachesIt(string source, bool stays, string what) {
    var text = Sharp(source);
    Assert.That(text.Contains("len(a)", StringComparison.Ordinal) || text.Contains("len(b)", StringComparison.Ordinal), Is.EqualTo(stays), what + "\n" + text);
  }

  /// <summary>An array assigned by a statement that writes a variable as well has an open length; the write counts.</summary>
  [Test]
  public void AStatementThatWritesMore_LeavesTheLengthOpen() => Assert.Multiple(() => {
    IrExpr step = new IrStep(R(_n), true, true, false);
    Assert.That(Local(New(step), Has(_a, I(3))), Is.Null);
    Assert.That(Local(New(R(_n)), Bin(IrBinaryOp.Equal, Length(_a), R(_n)), new IrDeclare(_b, New(step))), Is.Null, "the variable of a length");
    Assert.That(Local(New(I(4)), Has(_a, I(3)), new IrDeclare(_b, null), new IrExprStmt(new IrBind(_b, New(I(2))))), Is.True, "another array bound");
  });

  /// <summary>An index below 0 or not below the length: one part is enough for no.</summary>
  [Test]
  public void AnIndexThatIsPartlyKnown_IsAnswered() => Assert.Multiple(() => {
    IrStmt Leave(IrBinaryOp op, long bound) => new IrIf(Bin(op, R(_n), I(bound)), Block(new IrReturn(C(IrType.Bool, 0))), null);
    Assert.That(Local(New(I(4)), Has(_a, R(_n)), Leave(IrBinaryOp.Less, 4)), Is.False, "4 and above");
    Assert.That(Local(New(I(4)), Has(_a, R(_n)), Leave(IrBinaryOp.GreaterOrEqual, 0)), Is.False, "below 0");
    Assert.That(Local(New(I(4)), Has(_a, R(_n)), Leave(IrBinaryOp.Less, 0)), Is.Null, "0 and above");
    Assert.That(Local(New(I(4)), Has(_a, R(_n)), Leave(IrBinaryOp.GreaterOrEqual, 4)), Is.Null, "below 4");
    Assert.That(Local(New(I(4)), Has(_a, R(_n)), Leave(IrBinaryOp.Less, 0), Leave(IrBinaryOp.GreaterOrEqual, 4)), Is.True, "both");
    Assert.That(Local(New(I(4)), Bin(IrBinaryOp.Greater, U32(Length(_a)), C(IrType.U32, 3))), Is.True, "an unsigned number");
  });

  // ---- Lists, and what fields hold (#3927) --------------------------------------------------------

  private static readonly IrType _ints = IrType.List(IrType.I32);

  private static readonly IrLocal _l = L("l", _ints);

  private static IrCollection List(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrCollection Count(IrLocal list) => List(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrBinary Holds(IrLocal list, int index) => Bin(IrBinaryOp.Greater, U32(Count(list)), U32(I(index)));

  private static IrCollection Three(IrType? type = null) => List(IrCollectionOp.ListOf, type ?? _ints, I(1), I(2), I(3));

  private static bool? Listed(IrExpr made, IrExpr comparison, params IrStmt[] between)
    => Answer(Function("f", IrType.Bool, [_n], [new IrDeclare(_l, made), .. between, new IrReturn(comparison)]));

  [TestCase(0, true)]
  [TestCase(2, true)]
  [TestCase(3, false)]
  public void AListOfThree_HasTheIndexesBelow(int index, bool has) => Assert.Multiple(() => {
    Assert.That(Listed(Three(), Holds(_l, index)), Is.EqualTo(has));
    Assert.That(Listed(Three(), Bin(IrBinaryOp.Less, U32(I(index)), U32(Count(_l)))), Is.EqualTo(has), "the other way round");
    Assert.That(Listed(List(IrCollectionOp.ListFromArray, _ints, new IrNewArray(IrType.Array(IrType.I32), I(3))), Holds(_l, index)), Is.EqualTo(has), "of an array");
    Assert.That(Listed(List(IrCollectionOp.ListNew, _ints), Holds(_l, index)), Is.False, "empty");
  });

  /// <summary>Every operation on a list: one that adds counts, one that may change the length opens it, any other leaves it.</summary>
  [Test]
  public void AnOperation_ChangesTheLengthOrDoesNot() => Assert.Multiple(() => {
    bool? Behind(int index, IrExpr operation) => Listed(Three(), Holds(_l, index), new IrExprStmt(operation));
    Assert.That(Behind(3, List(IrCollectionOp.ListAdd, IrType.Void, R(_l), I(4))), Is.True, "one more");
    Assert.That(Behind(4, List(IrCollectionOp.ListAdd, IrType.Void, R(_l), I(4))), Is.False, "and no other");
    Assert.That(Behind(3, List(IrCollectionOp.ListInsert, IrType.Void, R(_l), I(0), I(4))), Is.True, "inserted");
    Assert.That(Behind(2, List(IrCollectionOp.ListRemoveAt, IrType.Void, R(_l), I(0))), Is.Null, "removed");
    Assert.That(Behind(2, List(IrCollectionOp.ListClear, IrType.Void, R(_l))), Is.Null, "cleared");
    Assert.That(Behind(2, List(IrCollectionOp.ListSet, IrType.Void, R(_l), I(0), I(4))), Is.True, "an element");
    Assert.That(Behind(2, List(IrCollectionOp.ListGet, IrType.I32, R(_l), I(0))), Is.True, "read");
    Assert.That(Behind(2, List(IrCollectionOp.ListContains, IrType.Bool, R(_l), I(0))), Is.True, "searched");
  });

  [Test]
  public void AListOfTheSameType_MayBeTheSame() => Assert.Multiple(() => {
    var (same, other) = (L("m", _ints), L("m", IrType.List(IrType.F64)));
    IrStmt Clear(IrLocal list) => new IrExprStmt(List(IrCollectionOp.ListClear, IrType.Void, R(list)));
    Assert.That(Listed(Three(), Holds(_l, 2), new IrDeclare(same, R(_l)), Clear(same)), Is.Null, "the same type");
    Assert.That(Listed(Three(), Holds(_l, 2), new IrDeclare(same, R(_l)), new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, R(same), I(1)))), Is.Null, "one more there");
    Assert.That(Listed(Three(), Holds(_l, 2), new IrDeclare(other, List(IrCollectionOp.ListNew, IrType.List(IrType.F64))), Clear(other)), Is.True, "another type");
  });

  [Test]
  public void AListThatMayBeNull_KeepsItsTest() => Assert.Multiple(() => {
    bool? Given(IrExpr comparison, params IrStmt[] before) => Answer(Function("f", IrType.Bool, [_l, _n], [.. before, new IrReturn(comparison)]));
    Assert.That(Given(Bin(IrBinaryOp.GreaterOrEqual, Count(_l), I(0))), Is.Null, "never read");
    Assert.That(Given(Bin(IrBinaryOp.GreaterOrEqual, Count(_l), I(0)), new IrExprStmt(Count(_l))), Is.True, "read in front");
    Assert.That(Given(Holds(_l, 5), new IrExprStmt(List(IrCollectionOp.ListGet, IrType.I32, R(_l), I(5)))), Is.True, "an element read");
    Assert.That(Given(Holds(_l, 5), new IrExprStmt(List(IrCollectionOp.ListSet, IrType.Void, R(_l), I(5), I(1)))), Is.True, "an element stored");
    Assert.That(Listed(new IrNull(_ints), Bin(IrBinaryOp.LessOrEqual, Count(_l), I(3))), Is.Null, "null");
    var leaves = new IrIf(Bin(IrBinaryOp.LogicalOr, new IrIsNull(R(_a)), Bin(IrBinaryOp.Equal, Length(_a), I(0))), Block(new IrReturn(C(IrType.Bool, 0))), null);
    Assert.That(Answer(new IrModule("M", [Function("f", IrType.Bool, [_a], leaves, new IrReturn(Has(_a, I(0)))), Function("g", IrType.Bool, [], new IrReturn(new IrCall("f", IrType.Bool, [new IrNull(_bytes)])))], [])), Is.True, "behind a test for null");
  });

  /// <summary>The length a call is given counts, whatever the function called does with the list then.</summary>
  [Test]
  public void AListPassed_HasItsLengthAtTheCall() => Assert.Multiple(() => {
    var taken = L("t", _ints);
    var clears = new IrExprStmt(List(IrCollectionOp.ListClear, IrType.Void, R(taken)));
    IrStmt Call(params IrExpr[] arguments) => new IrExprStmt(new IrCall("g", IrType.Bool, arguments));
    bool? Taken(IrStmt[] body, params IrStmt[] caller) => Answer(Private("g", IrType.Bool, [taken], body), Function("f", IrType.Void, [], [new IrDeclare(_l, Three()), .. caller]));
    Assert.That(Taken([new IrReturn(Holds(taken, 2))], Call(R(_l))), Is.True);
    Assert.That(Taken([clears, new IrReturn(Holds(taken, 2))], Call(R(_l))), Is.Null, "cleared");
    Assert.That(Taken([new IrIf(Holds(taken, 2), Block(clears), null), new IrReturn(C(IrType.Bool, 1))], Call(R(_l)), Call(R(_l))), Is.True, "a constant");
    var second = Private("g", IrType.Bool, [_n, taken], new IrReturn(Holds(taken, 2)));
    var cut = Private("h", IrType.I32, [L("c", _ints)], new IrExprStmt(List(IrCollectionOp.ListClear, IrType.Void, R(L("c", _ints)))), new IrReturn(I(1)));
    Assert.That(Answer(second, cut, Function("f", IrType.Void, [], new IrDeclare(_l, Three()), Call(new IrCall("h", IrType.I32, [R(_l)]), R(_l)))), Is.Null, "cleared by an argument in front");
  });

  private const string Class = "using System; using System.Collections.Generic; public class C { public uint[] K; public byte[] B; public int N; public List<int> L; ";

  /// <summary>What stands between a store into a field and the test of its length, in C#.</summary>
  [TestCase("", false)]
  [TestCase("this.N = 3;", false, TestName = "AField_IsFollowed(another field)")]
  [TestCase("this.B = new byte[1];", false, TestName = "AField_IsFollowed(another array)")]
  [TestCase("this.K[0] = 1;", false, TestName = "AField_IsFollowed(an element)")]
  [TestCase("this.Quiet();", false, TestName = "AField_IsFollowed(a call that writes another field)")]
  [TestCase("this.Quiet(); o.Quiet();", false, TestName = "AField_IsFollowed(two calls)")]
  [TestCase("o.K = new uint[1];", true, TestName = "AField_IsForgotten(another object)")]
  [TestCase("this.Far(n);", true, TestName = "AField_IsForgotten(a call that calls)")]
  [TestCase("this.Turn();", true, TestName = "AField_IsForgotten(a virtual method)")]
  [TestCase("if (n > 2) this.K = new uint[n];", true, TestName = "AField_IsForgotten(a branch)")]
  [TestCase("Action f = () => this.N = 1; f();", true, TestName = "AField_IsForgotten(a function value)")]
  [TestCase("new C(o);", true, TestName = "AField_IsForgotten(a constructor)")]
  [TestCase("while (this.More(n)) { n--; }", true, TestName = "AField_IsForgotten(the condition of a loop)")]
  public void AField_IsFollowed(string between, bool stays) {
    var text = Sharp(Class + "public C() { } public C(C o) { o.K = new uint[1]; } public int F(int n, C o) { this.K = new uint[4]; " + between + " return this.K.Length > 3 ? 1 : 0; } "
      + "public void Quiet() { this.N += 1; } public void Far(int n) { this.Near(n); } private void Near(int n) { this.K = new uint[n]; } public virtual void Turn() { } "
      + "private bool More(int n) { this.K = new uint[n]; return n > 5; } } public sealed class D : C { public override void Turn() { this.K = new uint[1]; } }");
    Assert.That(text.Contains("> 3", StringComparison.Ordinal), Is.EqualTo(stays), text);
  }

  [TestCase("public int F(C o, C p, int n) { o.K = new uint[4]; if (n > 1) o = p; return o.K.Length > 3 ? 1 : 0; }", true, "the object replaced")]
  [TestCase("public int F(C o) { var t = o.K[3]; return o.K.Length > 3 ? 1 : 0; }", false, "an element read")]
  [TestCase("public int F(C o) { return o.K.Length >= 0 && o.K.Length > 3 ? 1 : 0; }", true, "an object that may be null")]
  [TestCase("public int F(C o) { o.K = new uint[4]; Func<int> f = () => o.K.Length > 3 ? 1 : 0; o = null; return f(); }", true, "a captured object")]
  [TestCase("public int F(C o) { var s = 0; for (var i = 0; i < o.L.Count; ++i) if (o.L.Count > i) s += o.L[i]; return s > 3 ? 1 : 0; }", true, "the sum alone")]
  public void AFieldOfAnotherObject_IsFollowed(string method, bool stays, string what) {
    var text = Sharp(Class + method + " }");
    Assert.That(text.Contains("> 3", StringComparison.Ordinal), Is.EqualTo(stays), what + "\n" + text);
    Assert.That(text, Does.Not.Contain("> i {"), what);
  }

  /// <summary>What runs code nobody sees from here, or writes through a reference, in the function itself and in one it calls.</summary>
  [TestCase("foreach (var x in All()) b.N += x;", "a sequence")]
  [TestCase("Walk(b);", "a sequence in a call")]
  [TestCase("Put(ref b.K);", "a reference")]
  [TestCase("Bind(b);", "a reference in a call")]
  [TestCase("i.Go(b);", "a method of an interface")]
  [TestCase("using (var r = new Res(b)) b.N = 1;", "a resource")]
  public void WhatIsNotKnown_ForgetsEveryField(string between, string what) {
    var module = PrototypeFixture.Import("S.cs", "using System; using System.Collections.Generic; public sealed class Box { public uint[] K; public int N; } public interface IGo { void Go(Box b); } "
      + "public sealed class Res : IDisposable { private readonly Box _b; public Res(Box b) { this._b = b; } public void Dispose() { this._b.K = new uint[1]; } } "
      + "public static class C { private static IEnumerable<int> All() { yield return 1; } private static void Walk(Box b) { foreach (var x in All()) b.N += x; } private static void Put(ref uint[] a) { a = new uint[1]; } private static void Bind(Box b) { Put(ref b.K); } "
      + "public static int F(Box b, IGo i) { b.K = new uint[4]; " + between + " return b.K.Length > 3 ? 1 : 0; } }");
    Assert.That(Lengths(GoKnownLengths.Run(module)), Is.EqualTo(Lengths(module)), what);

    static int Lengths(IrModule module) => module.Functions.Sum(function => IrTree.Nodes(function.Body).Count(node => node is IrArrayLength));
  }

  /// <summary>A constructor of an exception runs that of the library first, which writes no field of the program.</summary>
  [Test]
  public void AnExceptionWithAField_IsFollowed() {
    var text = Sharp("using System; public sealed class E : Exception { public byte[] K; public int N; public E(string m) : base(m) { this.K = new byte[4]; if (this.K.Length > 3) this.N = 1; } public static int F(int n) { if (n > 5) throw new E(\"x\"); return n; } }");
    Assert.That(text, Does.Not.Contain("> 3").And.Contain("make([]uint8, 4)"), text);
  }

  /// <summary>A function the module does not have, and an operation that is given a list, may change every one.</summary>
  [Test]
  public void AnUnknownFunctionAndOperation_ForgetEveryList() => Assert.Multiple(() => {
    IrModule With(IrExpr operation) => new("M", [Function("f", IrType.Bool, [], new IrDeclare(_l, Three()), new IrDeclare(L("m", _ints), R(_l)), new IrExprStmt(operation), new IrReturn(Holds(_l, 2)))], []);
    foreach (var operation in new IrExpr[] { new IrCall("missing", IrType.Void, []), new IrCall("missing", IrType.Void, [R(_l)]), new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [R(_l), I(0)]) }) {
      var module = With(operation);
      Assert.That(GoKnownLengths.Run(module), Is.SameAs(module), operation.ToString());
    }
  });

  /// <summary>What stands on one side of <c>??</c>, and a test for no element.</summary>
  [Test]
  public void WhatRunsInEveryCase_IsShown() => Assert.Multiple(() => {
    bool? Given(IrExpr comparison, params IrStmt[] before) => Answer(Function("f", IrType.Bool, [_a, _l], [.. before, new IrReturn(comparison)]));
    Assert.That(Given(Has(_a, I(5)), new IrExprStmt(new IrCoalesce(new IrNone(IrType.Optional(IrType.U8)), new IrArrayLoad(R(_a), I(5))))), Is.Null, "behind ??");
    Assert.That(Given(Bin(IrBinaryOp.NotEqual, Count(_l), I(0)), new IrExprStmt(List(IrCollectionOp.ListGet, IrType.I32, R(_l), I(0)))), Is.True, "an element");
    Assert.That(Listed(List(IrCollectionOp.ListNew, _ints), Bin(IrBinaryOp.NotEqual, Count(_l), I(0))), Is.False, "none");
  });

  /// <summary>Sixteen fields are followed, no seventeenth.</summary>
  [TestCase(16, false)]
  [TestCase(17, true)]
  public void ManyFields_AreFollowedUpToALimit(int count, bool stays) {
    var fields = Enumerable.Range(0, count).ToList();
    var text = Sharp($"public class C {{ {string.Concat(fields.Select(field => $"public byte[] F{field}; "))} public int F() {{ var s = 0; {string.Concat(fields.Select(field => $"this.F{field} = new byte[{field + 100}]; "))} {string.Concat(fields.Select(field => $"if (this.F{field}.Length > 5) s += {field}; "))} return s; }} }}");
    Assert.That(text.Contains("> 5", StringComparison.Ordinal), Is.EqualTo(stays), text);
  }

  /// <summary>Where the fields and lists cost too much, the arrays in variables are followed alone.</summary>
  [TestCase(1, false)]
  [TestCase(4, true)]
  public void BeyondTheBudget_TheVariablesAreFollowedAlone(int depth, bool isBeyond) {
    var body = "s++;";
    for (var level = 0; level < depth; ++level)
      body = $"for (var i{level} = 0; i{level} < n; ++i{level}) {{ {body} {string.Concat(Enumerable.Range(0, 9).Select(_ => "this.Far(n); "))} }}";

    var text = Sharp(Class + "public C Next; public int F(int n) { var s = 0; var a = new byte[4]; this.K = new uint[4]; this.B = new byte[4]; if (this.K.Length > 3) s = 1; " + body + " if (this.B.Length > 7) s = 2; return a.Length > 3 ? s : 9; } "
      + "public void Far(int n) { this.K = new uint[n]; this.B = new byte[n]; this.L = new List<int>(); } }");
    Assert.That((text.Contains("len(c.K) > 3", StringComparison.Ordinal), text.Contains("len(a)", StringComparison.Ordinal)), Is.EqualTo((isBeyond, false)), text);
  }

  /// <summary>A loop that appends has a pass where the statement in front has left without one.</summary>
  [TestCase("if (a.Length == 0) return;", false)]
  [TestCase("if (n == 3 || a.Length == 0) return;", false)]
  [TestCase("if (a.Length == 0 || n == 3) throw new Exception();", false)]
  [TestCase("if (a.Length == 1) return;", true)]
  [TestCase("if (b.Length == 0) return;", true)]
  [TestCase("if (a.Length == 0) n = 1;", true)]
  [TestCase("if (a.Length == 0) return; else n = 1;", true)]
  [TestCase("if (a.Length == 0 && n == 3) return;", true)]
  [TestCase("n = 2;", true)]
  public void AnAppendOfAWholeArray_StandsBehindATestWhereItIsNeeded(string front, bool isTested) {
    var text = Sharp("using System; using System.Collections.Generic; public class C { public List<byte> L; public int N; public void F(byte[] a, byte[] b, int n) { " + front + " for (var i = 0; i < a.Length; ++i) this.L.Add(a[i]); this.N = n; } }");
    Assert.That(text.Contains("> 0 {", StringComparison.Ordinal), Is.EqualTo(isTested), text);
    Assert.That(text, Does.Contain("append(*c.L, a...)"));
  }

  // ---- The package --------------------------------------------------------------------------------

  [Test]
  public void ARoundFunction_IndexesItsState() {
    var imported = JavaScriptFrontend.Import("m.js", "function mix(s) { const t = s[1]; s[1] = s[5]; s[5] = t; } export function f(n) { const s = new Uint8Array(16); for (let i = 0; i < 16; i++) s[i] = i * n; mix(s); return s[5]; }").Module!;
    var text = Text(imported);
    Assert.That(text, Does.Not.Contain("len(").And.Contains("s[1] = "), text);
  }

  [Test]
  public void WithoutOptimization_EveryTestStays() {
    var module = Returning(IrType.Bool, [], Bin(IrBinaryOp.Equal, new IrArrayLength(New(I(4))), I(4)));
    string Written(OptimizationLevel level) => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, new TargetPassOptions { Level = level }).Files.Select(file => file.Content));
    Assert.That(Written(OptimizationLevel.None), Does.Contain("len("));
  }

  [Test]
  public void WithoutAModule_ThePassThrows() => Assert.Throws<ArgumentNullException>(() => GoKnownLengths.Run(null!));

}
