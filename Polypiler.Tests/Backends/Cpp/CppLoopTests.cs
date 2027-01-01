using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Loops with a counter (#3370): the counter stands in the clause of a <c>for</c>, and is stepped by the
/// operator of C++ where the condition shows that it cannot overflow.
/// </summary>
[TestFixture]
public sealed class CppLoopTests {

  private const long Max = int.MaxValue;
  private const long Min = int.MinValue;

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);

  private static IrStmt Up(IrLocal local, long amount = 1) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), C(local.Type, amount)));

  private static IrStmt Down(IrLocal local, long amount = 1) => new IrAssign(local, Bin(IrBinaryOp.Subtract, R(local), C(local.Type, amount)));

  private static IrStmt Count() => Up(_s, 3);

  private static IrFor For(IrExpr condition, IrStmt step, params IrStmt[] body) => new(condition, Block(body), Block(step));

  private static IrExpr Below(IrExpr bound) => Bin(IrBinaryOp.Less, R(_i), bound);

  [Test]
  public void AForLoop_HasItsCounterInTheClause()
    => Assert.That(Loop(Declared(_i), For(Below(R(_n)), Up(_i), Count())), Is.EqualTo("for (std::int32_t i = 0; i < n; ++i) {"));

  [Test]
  public void AWhileThatEndsWithItsStep_IsAForLoop() {
    var source = Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(Count(), Up(_i))));
    Assert.That(source, Does.Contain("  for (std::int32_t i = 0; i < n; ++i) {\n    s "));
    Assert.That(source, Does.Not.Contain("while").And.Not.Contain("static_cast<std::uint32_t>(i)"));
  }

  [Test]
  public void ABlockOfACounterAndItsLoop_IsTheLoop() {
    var source = Emitted(Block(Declared(_i), new IrWhile(Below(R(_n)), Block(Count(), Up(_i)))));
    Assert.That(source, Does.Contain("\n  for (std::int32_t i = 0; i < n; ++i) {").And.Not.Contain("\n  {\n"));
  }

  [Test]
  public void ABlockWithMoreInIt_StaysABlock()
    => Assert.That(Emitted(Block(Declared(_i), For(Below(R(_n)), Up(_i), Count()), Count())), Does.Contain("\n  {\n    for (std::int32_t i = 0; i < n; ++i) {"));

  /// <summary>The last constant that leaves room for the step, and the first that does not.</summary>
  [TestCase(IrBinaryOp.Less, Max, 1, "++i")]
  [TestCase(IrBinaryOp.LessOrEqual, Max - 1, 1, "++i")]
  [TestCase(IrBinaryOp.LessOrEqual, Max, 1, "ply_pre_inc(i)")]
  [TestCase(IrBinaryOp.Less, Max - 3, 4, "i += 4")]
  [TestCase(IrBinaryOp.Less, Max - 2, 4, "i += 4u")]
  [TestCase(IrBinaryOp.Equal, Max - 1, 1, "++i")]
  [TestCase(IrBinaryOp.Equal, Max, 1, "ply_pre_inc(i)")]
  [TestCase(IrBinaryOp.NotEqual, 9, 1, "ply_pre_inc(i)")]
  [TestCase(IrBinaryOp.Greater, 9, 1, "ply_pre_inc(i)")]
  [TestCase(IrBinaryOp.Greater, Min, -1, "--i")]
  [TestCase(IrBinaryOp.GreaterOrEqual, Min + 1, -1, "--i")]
  [TestCase(IrBinaryOp.GreaterOrEqual, Min, -1, "ply_pre_dec(i)")]
  [TestCase(IrBinaryOp.Greater, Min + 3, -4, "i -= 4")]
  [TestCase(IrBinaryOp.Greater, Min + 2, -4, "i -= 4u")]
  [TestCase(IrBinaryOp.Equal, Min + 1, -1, "--i")]
  [TestCase(IrBinaryOp.Less, 9, -1, "ply_pre_dec(i)")]
  public void AStepOfASignedCounter_IsTheOperatorWhereTheConditionLeavesRoom(IrBinaryOp op, long bound, long amount, string step) {
    var bounded = Bin(op, R(_i), I(bound));
    var turned = Bin(op switch {
      IrBinaryOp.Less => IrBinaryOp.Greater,
      IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.Greater => IrBinaryOp.Less,
      IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
      _ => op
    }, I(bound), R(_i));
    var advance = amount > 0 ? Up(_i, amount) : Down(_i, -amount);
    var other = amount > 0 ? Down(_i, -amount) : Up(_i, amount);
    foreach (var condition in new[] { bounded, turned })
      foreach (var statement in new[] { advance, other })
        Assert.That(Loop(Declared(_i), For(condition, statement, Count())), Does.EndWith($"; {step}) {{"));
  }

  [Test]
  public void ABoundThatIsNoConstant_LeavesRoomForOne() {
    Assert.That(Step(Below(R(_n)), Up(_i)), Is.EqualTo("++i"));
    Assert.That(Step(Below(R(_n)), Up(_i, 2)), Is.EqualTo("i += 2u"));
    Assert.That(Step(Bin(IrBinaryOp.LessOrEqual, R(_i), R(_n)), Up(_i)), Is.EqualTo("ply_pre_inc(i)"));
    Assert.That(Step(Bin(IrBinaryOp.Greater, R(_i), R(_n)), Down(_i)), Is.EqualTo("--i"));
    Assert.That(Step(Bin(IrBinaryOp.Less, R(_n), I(9)), Up(_i)), Is.EqualTo("ply_pre_inc(i)"), "another variable is bounded");
  }

  /// <summary>A counter of 32 bits compared as an <c>i64</c> (#3492): what the bound can be leaves room for the step, or does not.</summary>
  [Test]
  public void ABoundOf64Bits_LeavesRoomByItsRange() {
    var w = L("w", IrType.I64);
    IrExpr Wide(IrLocal local) => new IrConvert(IrType.I64, R(local));
    IrExpr From(IrType type) => new IrConvert(IrType.I64, new IrConvert(type, R(_n)));
    string Up(IrBinaryOp op, IrExpr bound, long amount = 1) => Step(Bin(op, Wide(_i), bound), CppLoopTests.Up(_i, amount));
    Assert.That(Up(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, Wide(_n), I64(1))), Is.EqualTo("++i"));
    Assert.That(Up(IrBinaryOp.LessOrEqual, Bin(IrBinaryOp.Subtract, Wide(_n), I64(1))), Is.EqualTo("++i"), "2^31 - 2 at most");
    Assert.That(Up(IrBinaryOp.Less, Bin(IrBinaryOp.Add, Wide(_n), I64(1))), Is.EqualTo("ply_pre_inc(i)"), "2^31 at most");
    Assert.That(Up(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, Wide(_n), I64(3)), 4), Is.EqualTo("i += 4"));
    Assert.That(Up(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, Wide(_n), I64(2)), 4), Is.EqualTo("i += 4u"));
    Assert.That(Up(IrBinaryOp.Less, From(IrType.U32)), Is.EqualTo("ply_pre_inc(i)"), "2^32 - 1 at most");
    Assert.That(Up(IrBinaryOp.Less, From(IrType.U64)), Is.EqualTo("ply_pre_inc(i)"), "any number of 64 bits");
    Assert.That(Step(Bin(IrBinaryOp.Greater, Bin(IrBinaryOp.Subtract, Wide(_n), I64(1)), Wide(_i)), CppLoopTests.Up(_i)), Is.EqualTo("++i"), "the counter on the right");
    Assert.That(Step(Bin(IrBinaryOp.GreaterOrEqual, Wide(_i), I64(0)), Down(_i)), Is.EqualTo("--i"));

    Assert.That(Step(w, Bin(IrBinaryOp.Less, R(w), Wide(_n)), CppLoopTests.Up(w, 2)), Is.EqualTo("w += 2LL"));
    Assert.That(Step(w, Bin(IrBinaryOp.LessOrEqual, R(w), Wide(_n)), CppLoopTests.Up(w)), Is.EqualTo("++w"));
    Assert.That(Step(w, Bin(IrBinaryOp.LessOrEqual, R(w), Bin(IrBinaryOp.Add, R(w), I64(1))), CppLoopTests.Up(w)), Is.EqualTo("ply_pre_inc(w)"));
  }

  [Test]
  public void OneOfTwoConditions_BoundsWhereBothHold() {
    var other = Bin(IrBinaryOp.Equal, R(_n), I(3));
    Assert.That(Step(Bin(IrBinaryOp.LogicalAnd, other, Below(R(_n))), Up(_i)), Is.EqualTo("++i"));
    Assert.That(Step(Bin(IrBinaryOp.LogicalAnd, Below(R(_n)), other), Up(_i)), Is.EqualTo("++i"));
    Assert.That(Step(Bin(IrBinaryOp.LogicalOr, Below(R(_n)), other), Up(_i)), Is.EqualTo("ply_pre_inc(i)"));
  }

  /// <summary>What the condition found is no longer so where the counter is written before its step.</summary>
  [Test]
  public void ACounterWrittenElsewhereInItsLoop_IsNotBounded() {
    var lambda = new IrLambda(IrType.Function(IrType.I32), [_i, _n], [], [], Block(new IrAssign(_i, R(_n)), new IrReturn(R(_i))));
    IrStmt[] writes = [
      new IrAssign(_i, R(_n)),
      new IrIf(Bin(IrBinaryOp.Greater, R(_n), I(3)), Block(new IrAssign(_i, R(_n))), null),
      new IrExprStmt(new IrStep(R(_i), true, true, false)),
      new IrAssign(_s, new IrBind(_i, R(_n))),
      new IrAssign(_s, new IrInvoke(IrType.I32, lambda, []))
    ];
    foreach (var write in writes)
      Assert.That(Step(Below(R(_n)), Up(_i), write), Is.EqualTo("ply_pre_inc(i)"), $"{write}");

    Assert.That(Step(Bin(IrBinaryOp.LogicalAnd, Below(R(_n)), Bin(IrBinaryOp.Less, new IrStep(R(_i), true, true, false), I(9))), Up(_i)), Is.EqualTo("ply_pre_inc(i)"));
    Assert.That(Step(Bin(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, Bin(IrBinaryOp.Equal, R(_n), I(3))), Below(R(_n))), Up(_i)), Is.EqualTo("++i"), "an operand that is no comparison");
    Assert.That(Step(Below(R(_n)), Up(_i), new IrExprStmt(new IrStep(R(_s), true, true, false)), new IrAssign(_s, new IrBind(_n, I(1)))), Is.EqualTo("++i"), "other variables are written");
    // Where n is 3 the counter is, too: the ranges show what the condition alone does not (#3612).
    Assert.That(Step(Below(R(_n)), Up(_i), new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(new IrAssign(_i, R(_n))), null)), Is.EqualTo("++i"), "what is written is bounded");
  }

  [Test]
  public void AStepThatCannotOverflow_NeedsNoBound() {
    foreach (var type in new[] { IrType.U32, IrType.U64, IrType.F32, IrType.F64 }) {
      var x = L("x", type);
      var one = type.IsFloat ? IrOperators.Bits(type, 1.0) : 1;
      var condition = Bin(IrBinaryOp.NotEqual, R(x), C(type, type.IsFloat ? IrOperators.Bits(type, 9.0) : 9));
      Assert.That(Step(x, condition, Up(x, one)), Is.EqualTo("++x"), $"{type}");
      Assert.That(Step(x, condition, Down(x, one)), Is.EqualTo("--x"), $"{type}");
    }

    var word = L("x", IrType.U32);
    var number = L("x", IrType.F64);
    Assert.That(Step(word, Bin(IrBinaryOp.Less, R(word), U(99)), Up(word, 4)), Is.EqualTo("x += 4u"));
    Assert.That(Step(number, Bin(IrBinaryOp.Less, R(number), F64(9)), Down(number, IrOperators.Bits(IrType.F64, 0.5))), Is.EqualTo("x -= 0.5"));
  }

  [Test]
  public void ANarrowCounter_IsSteppedInItsOwnType() {
    foreach (var type in new[] { IrType.I8, IrType.U8, IrType.I16, IrType.U16 }) {
      var x = L("x", type);
      var wide = new IrConvert(IrType.I32, R(x));
      var condition = Bin(IrBinaryOp.Less, wide, I(99));
      Assert.That(Step(x, condition, new IrAssign(x, new IrConvert(type, Bin(IrBinaryOp.Add, wide, I(1))))), Is.EqualTo("++x"), $"{type}");
      Assert.That(Step(x, condition, new IrExprStmt(new IrStep(R(x), false, true, false))), Is.EqualTo("--x"), $"{type}");
      Assert.That(Step(x, condition, new IrAssign(x, new IrConvert(type, Bin(IrBinaryOp.Add, wide, I(1)), IrConversion.Trap))), Does.StartWith("x = ply_checked_conv"), $"{type}");
    }
  }

  /// <summary>A conversion from floating point ends at the largest number of its type and does not wrap around.</summary>
  [Test]
  public void ANarrowCounterComputedInFloatingPoint_IsConverted() {
    var x = L("x", IrType.U8);
    var step = new IrAssign(x, new IrConvert(IrType.U8, Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, R(x)), F64(1)), IrConversion.Saturate));
    Assert.That(Emitted(Declared(x), For(Bin(IrBinaryOp.NotEqual, new IrConvert(IrType.I32, R(x)), I(9)), step, Count())), Does.Contain("; x = ply_float_to_int<std::uint8_t").And.Not.Contain("++x"));
  }

  [Test]
  public void ACheckedStep_IsTheOperatorOnlyWhereItCannotTrap() {
    var step = new IrAssign(_i, Bin(IrBinaryOp.AddChecked, R(_i), I(1)));
    var word = L("x", IrType.U32);
    Assert.That(Step(Below(R(_n)), step), Is.EqualTo("++i"));
    Assert.That(Step(Bin(IrBinaryOp.NotEqual, R(_i), R(_n)), step), Is.EqualTo("i = ply_checked_add<std::int32_t>(i, 1)"));
    Assert.That(Step(word, Bin(IrBinaryOp.LessOrEqual, R(word), U(uint.MaxValue)), new IrAssign(word, Bin(IrBinaryOp.AddChecked, R(word), U(1)))), Is.EqualTo("x = ply_checked_add<std::uint32_t>(x, 1u)"));
    Assert.That(Step(word, Bin(IrBinaryOp.Greater, R(word), U(0)), new IrAssign(word, Bin(IrBinaryOp.SubtractChecked, R(word), U(1)))), Is.EqualTo("--x"));
    Assert.That(Step(Bin(IrBinaryOp.NotEqual, R(_i), R(_n)), new IrExprStmt(new IrStep(R(_i), true, false, true))), Is.EqualTo("i = ply_checked_add<std::int32_t>(i, 1)"));
  }

  [Test]
  public void AStepByAShiftOrAProduct_IsTheOperator() {
    var shift = new IrAssign(_i, Bin(IrBinaryOp.ShiftRight, R(_i), I(1)));
    Assert.That(Loop(new IrDeclare(_i, I(256)), new IrWhile(Bin(IrBinaryOp.Greater, R(_i), I(0)), Block(Count(), shift))), Is.EqualTo("for (std::int32_t i = 256; i > 0; i >>= 1) {"));
    var product = new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), I(3)));
    Assert.That(Loop(new IrDeclare(_i, I(1)), new IrWhile(Below(R(_n)), Block(Count(), product))), Does.StartWith("for (std::int32_t i = 1; i < n; i *= 3u) {"));
    // The amount of the smallest number has no number of its type.
    Assert.That(Step(Below(I(0)), Up(_i, Min)), Is.EqualTo("i -= 2147483648u"));
  }

  [Test]
  public void AStepByAnotherOperation_IsNoCounter() {
    var masked = new IrAssign(_i, Bin(IrBinaryOp.And, R(_i), I(3)));
    Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(Count(), masked))), Does.Contain("while ("));
    Assert.That(Emitted(Declared(_i), For(Below(R(_n)), masked, Count())), Does.Contain("  for (; i < n; i &= 3) {"));
    Assert.That(Emitted(Declared(_i), For(Below(R(_n)), new IrAssign(_i, I(9)), Count())), Does.Contain("  for (; i < n; i = 9) {"));
    var flag = L("flag", IrType.Bool);
    Assert.That(Emitted(new IrDeclare(flag, B(true)), For(R(flag), new IrAssign(flag, B(false)), Count())), Does.Contain("  for (; flag; flag = false) {"));
  }

  [Test]
  public void ACounterWithoutAValue_StartsAtZero()
    => Assert.That(Loop(new IrDeclare(_i, null), For(Below(R(_n)), Up(_i), Count())), Is.EqualTo("for (std::int32_t i = 0; i < n; ++i) {"));

  /// <summary>A bound of 64 bits without a sign is a number above every signed one.</summary>
  [Test]
  public void ACheckedStepOfAnUnsignedCounter_IsBoundedByItsType() {
    var x = L("x", IrType.U64);
    var step = new IrAssign(x, Bin(IrBinaryOp.AddChecked, R(x), U64(1)));
    Assert.That(Step(x, Bin(IrBinaryOp.LessOrEqual, R(x), U64(ulong.MaxValue - 1)), step), Is.EqualTo("++x"));
    Assert.That(Step(x, Bin(IrBinaryOp.LessOrEqual, R(x), U64(ulong.MaxValue)), step), Is.EqualTo("x = ply_checked_add<std::uint64_t>(x, 1ULL)"));
    var narrow = L("x", IrType.I16);
    Assert.That(Step(narrow, Bin(IrBinaryOp.Less, new IrConvert(IrType.I32, R(narrow)), I(9)), new IrExprStmt(new IrStep(R(narrow), true, false, true))), Is.EqualTo("x = ply_checked_add<std::int16_t>(x, 1)"));
  }

  /// <summary>A <c>continue</c> of the loop would run the step of a <c>for</c>.</summary>
  [Test]
  public void AWhileThatIsContinued_StaysOne() {
    var skip = new IrIf(Bin(IrBinaryOp.Equal, R(_i), I(3)), Block(Up(_i, 2), new IrContinue()), null);
    var choice = new IrSwitch(R(_n), [new([1], false, Block(new IrContinue())), new([], true, Block())]);
    foreach (var stop in new IrStmt[] { skip, choice, Block(new IrContinue()) })
      Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(stop, Count(), Up(_i)))), Does.Contain("while (").And.Contain("  std::int32_t i = 0;"));

    var inner = new IrWhile(Bin(IrBinaryOp.Less, R(_s), I(3)), Block(Count(), new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(new IrContinue()), null), Count()));
    Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(inner, Up(_i)))), Does.Contain("for (std::int32_t i = 0; i < n; ++i) {").And.Contain("while ("));
    Assert.That(Loop(Declared(_i), For(Below(R(_n)), Up(_i), skip)), Is.EqualTo("for (std::int32_t i = 0; i < n; ++i) {"), "3 and 2 are no more than an int holds (#3612)");
  }

  [Test]
  public void ACounterThatIsNeededAfterItsLoop_IsDeclaredInFrontOfIt() {
    foreach (var after in new IrStmt[] { new IrAssign(_s, R(_i)), new IrAssign(_i, I(3)) })
      Assert.That(Emitted(Declared(_i), For(Below(R(_n)), Up(_i), Count()), after), Does.Contain("  std::int32_t i = 0;\n  for (; i < n; ++i) {"));

    Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(Count(), Up(_i))), new IrAssign(_s, R(_i))), Does.Contain("while ("));
  }

  [Test]
  public void ALoopWithoutACounter_IsWrittenAsBefore() {
    var added = new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), R(_n)));
    var other = new IrAssign(_i, Bin(IrBinaryOp.Add, R(_n), I(1)));
    IrStmt[] bodies = [Block(), Block(Count()), Block(Up(_i), Count()), Block(Count(), other), Block(Count(), new IrExprStmt(R(_i)))];
    foreach (var body in bodies.Cast<IrBlock>())
      Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), body)), Does.Contain("while ("));

    Assert.That(Emitted(Declared(_i), new IrWhile(Below(R(_n)), Block(Count(), added))), Does.Contain("  for (std::int32_t i = 0; i < n; i += "), "a step of another variable is one (#4864)");
    Assert.That(Emitted(Declared(_i), new IrWhile(Bin(IrBinaryOp.Less, R(_s), R(_n)), Block(Count(), Up(_i)))), Does.Contain("while ("), "the condition does not name it");
    Assert.That(Emitted(Declared(_i), Count(), new IrWhile(Below(R(_n)), Block(Count(), Up(_i)))), Does.Contain("while ("), "a statement between the two");
    Assert.That(Emitted(Declared(_i), new IrFor(Below(R(_n)), Block(Count()), Block())), Does.Contain("while ("), "no step");
    Assert.That(Emitted(Declared(_i), new IrFor(Below(R(_n)), Block(Count()), Block(Up(_i), Down(_n)))), Does.Contain("for (; i < n; [&]() {"), "two steps");
  }

  [Test]
  public void ACounterAClosureShares_StaysInItsCell() {
    var get = L("get", IrType.Function(IrType.I32));
    var lambda = new IrLambda(get.Type, [_i], [], [], Block(new IrReturn(R(_i))));
    var source = Emitted(Declared(_i), For(Below(R(_n)), Up(_i), new IrDeclare(get, lambda), new IrAssign(_s, new IrInvoke(IrType.I32, R(get), []))));
    Assert.That(source, Does.Contain("std::make_shared<std::int32_t>(0);\n  for (; ").And.Not.Contain("++"));
  }

  /// <summary>Loops at the ends of their types: how often each runs, and where its counter ends.</summary>
  [Test, Category("Slow")]
  public void LoopsAtTheEndsOfTheirType_RunAsInTheInterpreter([Values] CppStandard standard) {
    var functions = new List<IrFunction>();
    IrBinaryOp[] comparisons = [IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual, IrBinaryOp.NotEqual, IrBinaryOp.Equal];
    foreach (var type in new[] { IrType.I32, IrType.U32, IrType.I64, IrType.U64 }) {
      var (least, most) = type.IsSigned ? (-1L << (type.Bits - 1), ~(-1L << (type.Bits - 1))) : (0L, type.Bits == 64 ? -1L : uint.MaxValue);
      var (x, bound, count) = (L("x", type), L("bound", type), L("count", IrType.I32));
      foreach (var op in comparisons)
        foreach (var amount in new[] { 1, 3 })
          foreach (var isUp in new[] { true, false })
            foreach (var end in new[] { least, unchecked(least + 2), unchecked(most - 2), most })
              // gcc warns of an unsigned value compared with a literal zero.
              foreach (var isConstant in end == 0 ? [false] : new[] { true, false }) {
                var start = isUp ? unchecked(most - 4) : unchecked(least + 4);
                var condition = Bin(IrBinaryOp.LogicalAnd, Bin(op, R(x), isConstant ? C(type, end) : R(bound)), Bin(IrBinaryOp.Less, R(count), I(12)));
                IrStmt[] body = [Up(count)];
                var step = isUp ? Up(x, amount) : Down(x, amount);
                functions.Add(Function($"f{functions.Count}", IrType.I32, [],
                  new IrDeclare(count, I(0)), new IrDeclare(bound, C(type, end)), new IrDeclare(x, C(type, start)),
                  functions.Count % 2 == 0 ? new IrFor(condition, Block(body), Block(step)) : new IrWhile(condition, Block([.. body, step])),
                  new IrReturn(Bin(IrBinaryOp.Add, R(count), Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I32, R(bound)), I(0))))));
              }
    }

    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("Loops", functions), profile);
    Assert.That(CppEmitter.Emit(module, profile)[1].Content, Does.Contain("; ++x) {").And.Contain("; --x) {").And.Contain("; x += 3").And.Contain("; ply_pre_inc(x)) {"));
    var calls = string.Concat(functions.Select(function => $"  std::cout << loops::{function.Name}() << ' ';\n"));
    var output = CompileAndRun(module, profile, $"#include \"loops.hpp\"\n#include <iostream>\n\nint main() {{\n{calls}}}\n", flags: ["-O0", "-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.Split(' ', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(functions.Select(function => $"{Eval(module, function.Name)}")));
  }

  [Test, Category("Slow")]
  public void AnIndexOutOfRange_IsStillThrown() {
    var items = L("items", IrType.Array(IrType.I32));
    var module = Legalize(new("Loops", [Function("f", IrType.I32, [_n],
      new IrDeclare(items, new IrNewArray(items.Type, I(2))), new IrDeclare(_s, I(0)), new IrDeclare(_i, I(0)),
      new IrWhile(Below(R(_n)), Block(new IrAssign(_s, Bin(IrBinaryOp.Add, R(_s), new IrArrayLoad(R(items), R(_i)))), Up(_i))), new IrReturn(R(_s)))]), CppProfile.Cpp20);
    var output = CompileAndRun(module, CppProfile.Cpp20, """
      #include "loops.hpp"
      #include <iostream>
      #include <stdexcept>

      int main() {
        std::cout << loops::f(2);
        try {
          loops::f(3);
        } catch (const std::out_of_range&) {
          std::cout << "thrown";
        }
      }
      """);
    Assert.That(output, Is.EqualTo("0thrown"));
  }

  private static IrDeclare Declared(IrLocal local) => new(local, C(local.Type, 0));

  /// <summary>The C++ of a function with the statements in it.</summary>
  private static string Emitted(params IrStmt[] statements) {
    var module = new IrModule("Loops", [Function("f", IrType.I32, [_n], [new IrDeclare(_s, I(0)), .. statements, new IrReturn(R(_s))])]);
    return CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  /// <summary>The first line of the <c>for</c> loop of the statements.</summary>
  private static string Loop(params IrStmt[] statements)
    => Emitted(statements).Split('\n').Select(line => line.Trim()).Single(line => line.StartsWith("for (", StringComparison.Ordinal));

  private static string Step(IrExpr condition, IrStmt step, params IrStmt[] body) => Step(_i, condition, step, body);

  /// <summary>The step in the clause of a loop.</summary>
  private static string Step(IrLocal counter, IrExpr condition, IrStmt step, params IrStmt[] body)
    => Loop(Declared(counter), For(condition, step, body)).Split("; ")[^1][..^") {".Length];

}
