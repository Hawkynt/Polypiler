using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lengths of strings a loop asks for are taken in front of it (#3335), and minima and maxima whose answer is known
/// are their operand (#3334). The packages are built and run in <c>tests/features/lang/go/be-go-float-counters.feature</c>.
/// </summary>
[TestFixture]
public sealed class KnownBoundTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  private static readonly IrLocal _t = L("t", IrType.String);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _i = L("i", IrType.I32);

  private static readonly IrLocal _length = L("length", IrType.I32);

  private static readonly IrLocal _length2 = L("length$2", IrType.I32);

  private static readonly IrExpr _call = new IrCall("g", IrType.I32, []);

  private static IrIntrinsic Length(IrExpr text) => new(IrIntrinsicOp.StrLength, IrType.I32, [text]);

  private static IrIntrinsic Length(IrLocal text) => Length(R(text));

  private static IrIntrinsic Min(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Min, left.Type, [left, right]);

  private static IrIntrinsic Max(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Max, left.Type, [left, right]);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrAssign Step(IrLocal local, long by = 1) => new(local, Bin(IrBinaryOp.Add, R(local), C(local.Type, by)));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_s, _t, _n, _x], [.. body, new IrReturn(R(_x))]), new IrFunction("g", false, IrType.I32, [], [], Block(new IrReturn(I(1))))]);

  /// <summary>A loop that adds a value to <c>x</c> while <c>i</c> is below a bound.</summary>
  private static IrStmt[] Loop(IrExpr bound, params IrStmt[] body)
    => [new IrDeclare(_i, I(0)), new IrFor(Less(R(_i), bound), Block(body), Block(Step(_i)))];

  private static IrModule Taken(params IrStmt[] body) => GoLoopLengths.Run(Module(body));

  private static bool IsLeft(params IrStmt[] body) {
    var module = Module(body);
    return ReferenceEquals(GoLoopLengths.Run(module), module);
  }

  private static IrLambda Closure(IrLocal[] captures, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] body)
    => new(IrType.Function(IrType.I32, [.. parameters.Select(parameter => parameter.Type)]), captures, parameters, locals, Block(body));

  private static IrStmt Add(IrExpr value) => new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), value));

  /// <summary>A node in words: lists of operands are equal by their elements then.</summary>
  private static string Show(IrExpr node) => IrTree.Operands(node) is { Count: > 0 } operands
    ? $"{(node is IrIntrinsic intrinsic ? intrinsic.Op : node is IrBinary binary ? binary.Op : node.GetType().Name)}.{node.Type}({string.Join(", ", operands.Select(Show))})"
    : node is IrLocalRef read ? read.Local.Name : node.ToString();

  private static string Show(IrStmt statement) {
    var target = statement switch { IrDeclare declaration => declaration.Local.Name, IrAssign assignment => assignment.Local.Name, _ => "" };
    return $"{statement.GetType().Name} {target}({string.Join(", ", IrTree.Expressions(statement).Select(Show))}){{{string.Join("; ", IrTree.Blocks(statement).Select(block => string.Join("; ", block.Statements.Select(Show))))}}}";
  }

  private static IEnumerable<string> Show(IEnumerable<IrStmt> statements) => statements.Select(Show);

  // ---- Lengths --------------------------------------------------------------------------------

  [Test]
  public void TheLengthALoopAsksFor_IsTakenInFrontOfItsCounter() => Assert.Multiple(() => {
    var module = Taken(Loop(Length(_s), Add(Length(_s))));
    var function = module.Functions[0];
    Assert.That(Show(function.Body.Statements.Take(3)), Is.EqualTo(Show([new IrDeclare(_length, Length(_s)), .. Loop(R(_length), Add(R(_length)))])));
    Assert.That(function.Locals, Does.Contain(_length));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Emit(module), Does.Contain("\tlength := plyUTF16Len(s)\n\tfor i := int32(0); i < length; i++ {\n\t\tx += length\n"));
  });

  [Test]
  public void AWhile_IsALoopToo() {
    var body = Taken(new IrWhile(Less(R(_x), Length(_s)), Block(Step(_x)))).Functions[0].Body.Statements;
    Assert.That(Show(body.Take(2)), Is.EqualTo(Show([new IrDeclare(_length, Length(_s)), new IrWhile(Less(R(_x), R(_length)), Block(Step(_x)))])));
  }

  /// <summary>What stands in front of the loop: the counter, a write of the string, something else.</summary>
  [Test]
  public void TheDeclaration_StandsBehindAWriteOfTheString() => Assert.Multiple(() => {
    IrStmt loop = new IrWhile(Less(R(_x), Length(_s)), Block(Step(_x)));
    int At(params IrStmt[] before) => Taken([.. before, loop]).Functions[0].Body.Statements.ToList().FindIndex(statement => statement is IrDeclare { Local.Name: "length" });
    Assert.That(At(), Is.Zero);
    Assert.That(At(new IrAssign(_x, I(0))), Is.Zero, "the counter");
    Assert.That(At(new IrAssign(_s, R(_t))), Is.EqualTo(1), "the string");
    Assert.That(At(new IrExprStmt(_call)), Is.EqualTo(1), "another statement");
  });

  /// <summary>JavaScript's <c>for (let …)</c> is a block around the counter and the loop, which Go's clause of the loop makes needless.</summary>
  [Test]
  public void ABlockAroundTheLoop_GetsNoBraces() => Assert.Multiple(() => {
    var module = Taken(Block(Loop(Length(_s), Block(Add(Length(_s))))));
    Assert.That(Show(module.Functions[0].Body.Statements.Take(2)), Is.EqualTo(Show([new IrDeclare(_length, Length(_s)), Block(Loop(R(_length), Block(Add(R(_length)))))])));
    Assert.That(Emit(module), Does.Contain("\n\tlength := plyUTF16Len(s)\n\tfor i := int32(0); i < length; i++ {\n"));
    var behind = Taken(Block([new IrAssign(_s, R(_t)), .. Loop(Length(_s))]));
    Assert.That(behind.Functions[0].Body.Statements[0], Is.InstanceOf<IrBlock>(), "behind a write of the string");
  });

  [Test]
  public void EveryStringAndLoop_HasALengthOfItsOwn() => Assert.Multiple(() => {
    var both = Bin(IrBinaryOp.LogicalAnd, Less(R(_x), Length(_s)), Less(R(_x), Length(_t)));
    var two = Taken(new IrWhile(both, Block(Step(_x))));
    Assert.That(two.Functions[0].Locals, Is.EqualTo(new[] { _length, _length2 }));
    Assert.That(IrTree.Nodes(two.Functions[0].Body).Count(node => node is IrIntrinsic), Is.EqualTo(2));

    var inner = Taken(Loop(Length(_s), new IrWhile(Less(R(_x), Length(_t)), Block(Add(Length(_s)))))).Functions[0];
    var outer = (IrFor)inner.Body.Statements[2];
    Assert.That(Show(outer.Body.Statements), Is.EqualTo(Show([new IrDeclare(_length2, Length(_t)), new IrWhile(Less(R(_x), R(_length2)), Block(Add(R(_length))))])));

    var branch = Taken(new IrIf(Less(R(_x), I(3)), Block(Block(Loop(Length(_s)))), null));
    Assert.That(branch.Functions[0].Locals, Does.Contain(_length), "in a branch");
  });

  [Test]
  public void AName_TheFunctionHas_IsNotTaken() {
    var closure = Closure([], [], [_length], new IrDeclare(_length, I(1)), new IrReturn(R(_length)));
    var module = Taken([new IrExprStmt(closure), .. Loop(Length(_s))]);
    Assert.That(module.Functions[0].Locals, Does.Contain(_length2).And.Not.Contain(_length));
  }

  [Test]
  public void AStringThatChanges_IsAskedEveryTime() => Assert.Multiple(() => {
    IrStmt write = new IrAssign(_s, R(_t));
    Assert.That(IsLeft(Loop(Length(_s), write)), "in the body");
    Assert.That(IsLeft(Loop(Length(_s), new IrIf(Less(R(_x), I(3)), Block(write), null))), "in a branch");
    Assert.That(IsLeft(new IrFor(Less(R(_x), Length(_s)), Block(Step(_x)), Block(write))), "in the step");
    var closure = Closure([_s], [], [], new IrReturn(Length(_s)));
    Assert.That(IsLeft([new IrExprStmt(closure), .. Loop(Length(_s))]), "captured");
  });

  /// <summary>The length of <c>null</c> traps: in front of <c>s !== null &amp;&amp; i &lt; s.length</c> it would where the loop does not.</summary>
  [Test]
  public void AStringThatMayBeNull_IsAskedBehindItsTest() => Assert.Multiple(() => {
    var present = new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(R(_s)));
    Assert.That(IsLeft(new IrWhile(Bin(IrBinaryOp.LogicalAnd, present, Less(R(_x), Length(_s))), Block(Step(_x)))), "tested");
    var given = L("u", IrType.String);
    Assert.That(IsLeft([new IrDeclare(given, new IrNull(IrType.String)), .. Loop(Length(given))]), "given null");
    Assert.That(Left(new IrDeclare(given, new IrNull(IrType.String)), Add(Min(I(0), Length(given)))), Is.EqualTo(1), "a bound");
    Assert.That(Left(new IrDeclare(given, new IrNull(IrType.String)), Add(Max(Length(given), I(0)))), Is.Zero, "a bound that keeps it");
  });

  [Test]
  public void OtherLengths_AreLeft() => Assert.Multiple(() => {
    var list = L("a", IrType.Array(IrType.U8));
    Assert.That(IsLeft(Loop(R(_n), Add(Length(_s)))), "only the body asks");
    Assert.That(IsLeft(Loop(Length(new IrStrConst("abc")))), "a literal");
    Assert.That(IsLeft([new IrDeclare(list, new IrNewArray(IrType.U8, I(3))), .. Loop(new IrArrayLength(R(list)))]), "an array");
    Assert.That(IsLeft(new IrDoWhile(Block(Step(_x)), Less(R(_x), Length(_s)))), "do while");
    Assert.That(IsLeft([new IrExprStmt(new IrBlockValue(Block(new IrAssign(_s, R(_t))), I(1))), .. Loop(Length(_s))]), "a block value");
  });

  [Test]
  public void AStringPassedByReference_IsAskedEveryTime() {
    var text = _s with { Mode = IrLocalMode.Ref };
    var module = new IrModule("M", [Function("f", IrType.I32, [_s, _n], [new IrExprStmt(new IrCall("g", IrType.I32, [new IrRef(R(_s))])), .. Loop(Length(_s)), new IrReturn(R(_n))]), Function("g", IrType.I32, [text], new IrReturn(I(1)))]);
    Assert.That(GoLoopLengths.Run(module), Is.SameAs(module));
  }

  // ---- Bounds by their intervals --------------------------------------------------------------

  /// <summary>What a value returned by <c>f</c> becomes.</summary>
  private static IrExpr Known(IrExpr value) => ((IrReturn)GoKnownBounds.Run(Returning(value.Type, [_s, _t, _n, _x], value)).Functions[0].Body.Statements[0]).Value!;

  private static void AssertKnown(IrExpr value, IrExpr expected, string? what = null) => Assert.That(Show(Known(value)), Is.EqualTo(Show(expected)), what ?? Show(value));

  [Test]
  public void OperandsApartOrTouching_AreDecided() => Assert.Multiple(() => {
    var length = Length(_s);
    foreach (var (value, lower) in new (IrExpr, IrExpr?)[] {
      (I(0), I(0)), (I(-1), I(-1)), (I(int.MinValue), I(int.MinValue)), (I(int.MaxValue), length), (I(1), null), (I(int.MaxValue - 1), null), (R(_n), null)
    }) {
      var higher = lower is null ? null : ReferenceEquals(lower, length) ? value : length;
      AssertKnown(Min(value, length), lower ?? Min(value, length), $"min({value}, length)");
      AssertKnown(Min(length, value), lower ?? Min(length, value), $"min(length, {value})");
      AssertKnown(Max(value, length), higher ?? Max(value, length), $"max({value}, length)");
      AssertKnown(Max(length, value), higher ?? Max(length, value), $"max(length, {value})");
    }

    AssertKnown(Max(I(2), I(0)), I(2));
    AssertKnown(Min(I(2), I(2)), I(2));
  });

  [Test]
  public void TheIntervalsOfArithmeticAndConversions_AreKnown() => Assert.Multiple(() => {
    IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value);
    IrExpr Narrow(IrExpr value) => new IrConvert(IrType.I32, value);
    var length = Length(_s);
    IrExpr open = R(_n);
    IrExpr zero = C(IrType.I64, 0), mask = Bin(IrBinaryOp.And, open, I(7));
    AssertKnown(Max(Wide(length), zero), Wide(length), "a conversion that keeps it");
    AssertKnown(Max(Wide(open), zero), Max(Wide(open), zero), "a variable");
    AssertKnown(Max(Narrow(Wide(length)), I(0)), Narrow(Wide(length)), "there and back");
    Assert.That(Known(Max(Narrow(Bin(IrBinaryOp.Add, Wide(length), C(IrType.I64, 1))), I(0))), Is.InstanceOf<IrIntrinsic>(), "2^31 wraps");
    Assert.That(Known(Max(Bin(IrBinaryOp.Add, Wide(length), C(IrType.I64, 1)), C(IrType.I64, 1))), Is.InstanceOf<IrBinary>(), "a sum");
    Assert.That(Known(Max(Bin(IrBinaryOp.Subtract, Wide(length), C(IrType.I64, 1)), zero)), Is.InstanceOf<IrIntrinsic>(), "a difference below");
    Assert.That(Known(Max(Bin(IrBinaryOp.Subtract, I(5), I(3)), I(1))), Is.InstanceOf<IrBinary>(), "a difference above");
    Assert.That(Known(Max(Bin(IrBinaryOp.Add, length, I(1)), I(0))), Is.InstanceOf<IrIntrinsic>(), "a sum that wraps");
    AssertKnown(Max(mask, I(0)), mask, "a mask");
    AssertKnown(Min(Min(mask, open), I(7)), Min(mask, open), "a minimum of one that is bounded");
    AssertKnown(Max(Max(open, I(3)), I(3)), Max(open, I(3)), "a maximum");
    AssertKnown(Max(C(IrType.U64, -1), C(IrType.U64, 1)), C(IrType.U64, -1), "unsigned");
    var (list, view) = (R(L("l", IrType.List(IrType.I32))), R(L("v", IrType.Span(IrType.U8))));
    foreach (var count in new IrExpr[] { new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]), new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]), new IrArrayLength(R(L("a", IrType.Array(IrType.U8)))) })
      AssertKnown(Max(count, I(0)), count, "a length");

    AssertKnown(Max(F64(1), F64(0)), Max(F64(1), F64(0)), "floats");
  });

  [Test]
  public void AnOperandThatCallsOrMayTrap_IsEvaluated() => Assert.Multiple(() => {
    var trap = Bin(IrBinaryOp.And, Bin(IrBinaryOp.Divide, I(9), R(_x)), I(7));
    var effect = Bin(IrBinaryOp.And, _call, I(7));
    foreach (var value in new[] { trap, effect })
      foreach (var bound in new[] { Min(I(-1), value), Min(value, I(-1)), Max(I(8), value), Max(value, I(8)) })
        Assert.That(((IrReturn)GoKnownBounds.Run(Module(new IrReturn(bound))).Functions[0].Body.Statements[0]).Value, Is.EqualTo(bound));

    // It stays where it is the answer.
    Assert.That(((IrReturn)GoKnownBounds.Run(Module(new IrReturn(Max(effect, I(-1))))).Functions[0].Body.Statements[0]).Value, Is.EqualTo(effect));
  });

  // ---- Bounds by what holds in front ----------------------------------------------------------

  /// <summary>How many bounds are left of the statements of <c>f</c>.</summary>
  private static int Left(params IrStmt[] body) {
    var module = Module(body);
    var known = GoKnownBounds.Run(module);
    Assert.That(IrVerifier.Verify(known), Is.Empty);
    var left = IrTree.Nodes(known.Functions[0].Body).Count(node => node is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max });
    Assert.That(ReferenceEquals(known, module), Is.EqualTo(left == IrTree.Nodes(module.Functions[0].Body).Count(node => node is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max })));
    return left;
  }

  private static readonly IrIntrinsic _least = Min(R(_i), R(_n));

  [Test]
  public void WhatALoopHasTested_IsNotClamped() => Assert.Multiple(() => {
    Assert.That(Left(Loop(R(_n), Add(_least))), Is.Zero);
    Assert.That(Left(Loop(R(_n), Add(Max(R(_i), R(_n))))), Is.Zero);
    Assert.That(Left([new IrDeclare(_length, Length(_s)), .. Loop(R(_length), Add(Min(R(_i), R(_length))), Add(Max(R(_length), I(0))))]), Is.Zero);
    Assert.That(Left([.. Loop(R(_n)), Add(_least)]), Is.Zero, "behind the loop i is n or above");
  });

  [Test]
  public void ACounterOf64Bits_IsReadThroughItsConversion() => Assert.Multiple(() => {
    var i = L("i", IrType.I64);
    IrExpr narrow = new IrConvert(IrType.I32, R(i));
    IrStmt[] Counted(IrExpr first) => [new IrDeclare(i, first), new IrFor(Less(R(i), new IrConvert(IrType.I64, R(_n))), Block(Add(Min(narrow, R(_n)))), Block(Step(i, 2)))];
    Assert.That(Left(Counted(C(IrType.I64, 0))), Is.Zero);
    Assert.That(Left(Counted(C(IrType.I64, (long)int.MinValue - 1))), Is.EqualTo(1), "below an i32");
  });

  [TestCase(IrBinaryOp.Less, 0, 0)]
  [TestCase(IrBinaryOp.LessOrEqual, 0, 0)]
  [TestCase(IrBinaryOp.Greater, 0, 0)]
  [TestCase(IrBinaryOp.GreaterOrEqual, 0, 0)]
  [TestCase(IrBinaryOp.Equal, 0, 1)]
  [TestCase(IrBinaryOp.NotEqual, 1, 0)]
  public void ABranch_KnowsItsTest(IrBinaryOp op, int then, int otherwise) => Assert.Multiple(() => {
    IrStmt[] Tested(IrStmt[] yes, IrStmt[] no) => [new IrDeclare(_i, _call), new IrIf(Bin(op, R(_i), R(_n)), Block(yes), Block(no))];
    Assert.That(Left(Tested([Add(_least)], [])), Is.EqualTo(then), "then");
    Assert.That(Left(Tested([], [Add(_least)])), Is.EqualTo(otherwise), "else");
    Assert.That(Left([.. Tested([], []), Add(_least)]), Is.EqualTo(1), "behind it");
  });

  [Test]
  public void WhatIsWrittenBetween_IsClamped() => Assert.Multiple(() => {
    Assert.That(Left(Loop(R(_n), Step(_i), Add(_least))), Is.EqualTo(1), "the counter");
    Assert.That(Left(Loop(R(_n), new IrAssign(_n, _call), Add(_least))), Is.EqualTo(1), "the bound");
    var step = new IrStep(R(_i), true, false, false);
    Assert.That(Left(Loop(R(_n), Add(Bin(IrBinaryOp.Add, step, _least)))), Is.EqualTo(1), "the statement itself");
    var closure = Closure([_i, _n], [], [], new IrAssign(_n, I(0)), new IrReturn(_least));
    Assert.That(Left(Loop(R(_n), new IrExprStmt(closure), Add(_least))), Is.EqualTo(2), "a closure, and in it");
    Assert.That(Left([.. Loop(R(_n), new IrExprStmt(new IrBlockValue(Block(new IrAssign(_n, I(0))), I(1))), Add(_least))]), Is.EqualTo(1), "a block value");
  });

  [Test]
  public void AVariableAReferenceNames_IsClamped() {
    var module = new IrModule("M", [
      Function("f", IrType.I32, [_n, _x], [.. Loop(R(_n), new IrExprStmt(new IrCall("g", IrType.I32, [new IrRef(R(_n))])), Add(_least)), new IrReturn(R(_x))]),
      Function("g", IrType.I32, [_n with { Mode = IrLocalMode.Ref }], new IrReturn(I(1)))
    ]);
    Assert.That(GoKnownBounds.Run(module), Is.SameAs(module));
  }

  /// <summary>A condition of a loop and a filter run where nothing in front of the statement need hold any more; an interval holds there too.</summary>
  [Test]
  public void WhereAStatementRunsAgain_OnlyIntervalsCount() => Assert.Multiple(() => {
    IrStmt[] Below(params IrStmt[] body) => [new IrDeclare(_i, _call), new IrIf(Less(R(_i), R(_n)), Block(body), null)];
    var test = Less(_least, I(9));
    var known = Less(Min(I(0), Length(_s)), R(_x));
    Assert.That(Left(Below(new IrWhile(test, Block(Step(_i))))), Is.EqualTo(1));
    Assert.That(Left(Below(new IrFor(test, Block(), Block(Step(_i))))), Is.EqualTo(1));
    Assert.That(Left(Below(new IrDoWhile(Block(Step(_i)), test))), Is.EqualTo(1));
    Assert.That(Left(new IrWhile(known, Block(Step(_x)))), Is.Zero);
    Assert.That(Left(Below(new IrIf(test, Block(Add(I(1))), null))), Is.Zero, "a branch runs once");
    Assert.That(Left(Below(Block(Add(_least)))), Is.Zero, "a block");
    var closure = Closure([_s], [], [], new IrReturn(Min(I(0), Length(_s))));
    Assert.That(Left(new IrExprStmt(closure)), Is.Zero, "a closure");
  });

  /// <summary>A variable that holds a length, one written again, and one a closure has a namesake of.</summary>
  [Test]
  public void AVariableThatHoldsALength_IsNeverNegative() => Assert.Multiple(() => {
    IrStmt declared = new IrDeclare(_length, Length(_s));
    var bound = Max(R(_length), I(0));
    Assert.That(Left(declared, Add(bound)), Is.Zero);
    Assert.That(Left(declared, new IrAssign(_length, _call), Add(bound)), Is.EqualTo(1));
    var closure = Closure([], [_length], [], new IrReturn(bound));
    Assert.That(Left(declared, new IrExprStmt(closure)), Is.EqualTo(1));
  });

  [Test]
  public void ABlockThatStandsTwice_HasNoPointOfItsOwn() {
    var shared = Block(Add(_least));
    Assert.That(Left(Loop(R(_n), new IrIf(Less(R(_x), I(3)), shared, shared))), Is.EqualTo(2));
  }

  /// <summary>The analyses give up on loops too deep in each other; the intervals of the operands do not need them.</summary>
  [Test]
  public void AFunctionPastTheBudget_KeepsWhatTheTestsWouldTell() {
    // A counter settles after a few passes of its loop, each of which has the loops inside settle again.
    IrStmt[] body = [Add(_least), Add(Max(I(2), I(0)))];
    for (var depth = 0; depth < 6; ++depth) {
      var counter = L($"i{depth}", IrType.I32);
      body = [new IrDeclare(counter, I(0)), new IrWhile(Less(R(counter), I(9)), Block([.. body, Step(counter)]))];
    }

    Assert.That(Left([new IrDeclare(_i, _call), new IrIf(Less(R(_i), R(_n)), Block(body), null)]), Is.EqualTo(1));
  }

  /// <summary>A u64 may lie outside an i64, on which operands are compared.</summary>
  [Test]
  public void EveryWidth_IsComparedOn64Bits() => Assert.Multiple(() => {
    foreach (var (type, left) in new[] { (IrType.I32, 0), (IrType.U32, 0), (IrType.U8, 0), (IrType.I64, 0), (IrType.U64, 1) }) {
      var (a, b, r) = (L("a", type), L("b", type), L("r", type));
      var module = new IrModule("M", [Function("f", type, [a, b], new IrIf(Less(R(a), R(b)), Block(new IrReturn(Min(R(a), R(b)))), null), new IrReturn(R(b)))]);
      Assert.That(IrTree.Nodes(GoKnownBounds.Run(module).Functions[0].Body).Count(node => node is IrIntrinsic), Is.EqualTo(left), type.ToString());
    }
  });

  // ---- The switches ---------------------------------------------------------------------------

  [Test]
  public void TheSwitches_LeaveTheModuleAsItIs() => Assert.Multiple(() => {
    var module = Module(Loop(Length(_s), Add(Min(R(_i), Length(_s)))));
    string Text(TargetPassOptions passes) => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Select(file => file.Content));
    TargetPassOptions Without(string id) => new() { Disabled = new HashSet<string> { id } };
    Assert.That(Text(TargetPassOptions.Default), Does.Contain("x += i\n").And.Contain("i < length;"));
    Assert.That(Text(TargetPassOptions.None), Does.Contain("min(i, plyUTF16Len(s))").And.Contain("i < plyUTF16Len(s);"));
    Assert.That(Text(Without(GoEmitter.KnownBounds.Id)), Does.Contain("min(i, length)"));
    Assert.That(Text(Without(GoEmitter.LoopLengths.Id)), Does.Contain("min(i, plyUTF16Len(s))"));
    Assert.That(new[] { GoEmitter.KnownBounds.Id, GoEmitter.LoopLengths.Id }, Is.EqualTo(new[] { "O0008", "O0012" }));
    Assert.Throws<ArgumentNullException>(() => GoKnownBounds.Run(null!));
    Assert.Throws<ArgumentNullException>(() => GoLoopLengths.Run(null!));
  });

}
