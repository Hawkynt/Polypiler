using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A string that a pattern has tested to hold only ASCII is measured, indexed and cut by bytes (#3478): each of its
/// UTF-16 code units is one byte of UTF-8. What is not proven keeps the helpers, which walk the string. The packages
/// are built and run in <c>tests/features/lang/go/be-go-strings.feature</c>.
/// </summary>
[TestFixture]
public sealed class AsciiTextTests {

  private const string _HEX = "^[0-9A-Fa-f]*$";

  private static readonly IrLocal S = L("s", IrType.String);

  private static readonly IrLocal T = L("t", IrType.String);

  private static readonly IrLocal N = L("n", IrType.I32);

  private static readonly IrLocal K = L("k", IrType.I32);

  private static readonly IrLocal Q = L("q", IrType.Bool);

  private static readonly IrGlobal G = new("held", IrType.I32, I(5));

  private static readonly IrFunction Next = Function("next", IrType.I32, [N], new IrGlobalAssign(G, R(N)), new IrReturn(R(N))) with { IsPublic = false };

  private static readonly IrStmt Fails = new IrReturn(I(-1));

  private static IrExpr Hex(IrLocal text, string pattern = _HEX, string flags = "") => RegexOperations.Test(R(text), pattern, flags);

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  private static IrIntrinsic Length(IrExpr text) => new(IrIntrinsicOp.StrLength, IrType.I32, [text]);

  private static IrIntrinsic Unit(IrExpr text, IrExpr index) => new(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, index]);

  private static IrIntrinsic Part(params IrExpr[] operands) => new(IrIntrinsicOp.StrSubstring, IrType.String, operands);

  private static IrExpr Call(IrExpr argument) => new IrCall("next", IrType.I32, [argument]);

  private static string BodyOf(IrType result, IrFunction[] others, params IrStmt[] body) {
    var text = Emit(new IrModule("M", [Function("f", result, [S, T, N, K, Q], body), Next, .. others]) { Globals = [G] });
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Counts(params IrStmt[] body) => BodyOf(IrType.I32, [], body);

  /// <summary>What a value is written as behind a test of <see cref="S"/>.</summary>
  private static string Behind(IrExpr value, string pattern = _HEX, string flags = "") {
    IrStmt fails = value.Type.IsString ? new IrReturn(new IrStrConst("")) : new IrReturn(C(value.Type, 0));
    var text = BodyOf(value.Type, [], new IrIf(Not(Hex(S, pattern, flags)), Block(fails), null), new IrReturn(value));
    return text[(text.IndexOf("}\n", StringComparison.Ordinal) + 2)..];
  }

  [Test]
  public void ATestedText_IsMeasuredIndexedAndCutByBytes() => Assert.Multiple(() => {
    Assert.That(Behind(Length(R(S))), Is.EqualTo("return int32(len(s))"));
    Assert.That(Behind(Unit(R(S), R(N))), Is.EqualTo("return uint16(s[n])"));
    Assert.That(Behind(Part(R(S), R(N))), Is.EqualTo("return s[n:]"));
    Assert.That(Behind(Part(R(S), R(N), I(2))), Is.EqualTo("return s[n : n+2]"));
    Assert.That(Behind(Part(R(S), R(N), R(K))), Is.EqualTo("return s[n : n+k]"));
    Assert.That(Behind(Part(R(S), R(N), Bin(IrBinaryOp.Subtract, R(K), R(N)))), Is.EqualTo("return s[n:k]"));
    Assert.That(Behind(Part(R(S), I(0), R(K))), Is.EqualTo("return s[:k]"));
    Assert.That(Behind(Part(R(S), I(0))), Is.EqualTo("return s"));
    Assert.That(Behind(Part(R(S), I(3), I(4))), Is.EqualTo("return s[3:7]"));
    Assert.That(Behind(Part(R(S), I(3), R(K))), Is.EqualTo("return s[3 : 3+k]"));
    Assert.That(Behind(Unit(Part(R(S), R(N)), R(K))), Is.EqualTo("return uint16(s[n:][k])"), "a part of ASCII is ASCII");
  });

  [Test]
  public void AStartThatIsMoreThanAVariable_IsWrittenOnce() => Assert.Multiple(() => {
    Assert.That(Behind(Part(R(S), Call(R(N)), I(2))), Is.EqualTo("return s[next(n):][:2]"));
    Assert.That(Behind(Part(R(S), Bin(IrBinaryOp.Multiply, R(N), R(K)), R(K))), Is.EqualTo("return s[n*k:][:k]"));
    Assert.That(Behind(Part(R(S), new IrConvert(IrType.I32, new IrConvert(IrType.I64, R(N)), IrConversion.Trap), I(2))), Does.Match(@"^return s\[plyConvInt64ToInt32\(.*\):\]\[:2\]$"));
    Assert.That(Emit(new("M", [Function("f", IrType.String, [S, L("w", IrType.I64)], new IrIf(Not(Hex(S)), Block(new IrReturn(R(S))), null), new IrReturn(Part(R(S), new IrConvert(IrType.I32, R(L("w", IrType.I64)), IrConversion.Trap), I(2))))])), Does.Contain("return s[plyConvInt64ToInt32(w):][:2]"));
  });

  [Test]
  public void TheLengthOfATestedText_IsConvertedOnce()
    => Assert.That(Behind(new IrConvert(IrType.F64, Length(R(S)))), Is.EqualTo("return float64(len(s))"));

  private static string Digits(IrType type) {
    IrLocal i = L("i", type), end = L("length", IrType.I32), total = L("total", IrType.I32);
    IrExpr start = type == IrType.I32 ? R(i) : new IrConvert(IrType.I32, R(i)), limit = type == IrType.I32 ? R(end) : new IrConvert(type, R(end));
    var part = Part(R(S), start, new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [I(2), Bin(IrBinaryOp.Subtract, R(end), start)]));
    return Counts(
      new IrIf(Not(Hex(S)), Block(Fails), null),
      new IrDeclare(total, I(0)),
      new IrDeclare(end, Length(R(S))),
      new IrDeclare(i, C(type, 0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(i), limit), Block(
        new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [part, R(T)]), Block(new IrAssign(total, Bin(IrBinaryOp.Add, R(total), I(1)))), null),
        new IrAssign(i, Bin(IrBinaryOp.Add, R(i), C(type, 2))))),
      new IrReturn(R(total)));
  }

  [Test]
  public void ThePartACounterReads_EndsAtTheLengthAtMost() => Assert.Multiple(() => {
    Assert.That(Digits(IrType.I64), Does.Contain("s[i:min(i+2, int64(length))]").And.Contain("length := int32(len(s))"));
    // On 32 bits i+2 may wrap where the difference does not.
    Assert.That(Digits(IrType.I32), Does.Contain("s[i:i+min(int32(2), length-i)]"));
  });

  /// <summary>What a part is written as whose start is a counter of 64 bits from 0 to 9.</summary>
  private static string Counted(Func<IrExpr, IrExpr[]> count, int nested = 0) {
    var w = L("w", IrType.I64);
    IrExpr start = new IrConvert(IrType.I32, R(w));
    IrStmt body = new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [Part([R(S), start, .. count(start)]), I(16)]));
    // A counter settles after a few passes of its loop, each of which has the loops inside settle again.
    for (var depth = 0; depth < nested; ++depth) {
      var counter = L($"i{depth}", IrType.I32);
      body = Block(new IrDeclare(counter, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(counter), I(9)), Block(body, new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), I(1))))));
    }

    return Counts(new IrIf(Not(Hex(S)), Block(Fails), null), new IrDeclare(w, C(IrType.I64, 0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(w), C(IrType.I64, 10)), Block(body, new IrAssign(w, Bin(IrBinaryOp.Add, R(w), C(IrType.I64, 1))))), new IrReturn(I(0)));
  }

  private static IrIntrinsic AtMost(IrExpr end, IrExpr start) => new(IrIntrinsicOp.Min, IrType.I32, [I(2), Bin(IrBinaryOp.Subtract, end, start)]);

  [Test]
  public void ACounterOf64Bits_IsTheStartAsItIs() => Assert.Multiple(() => {
    Assert.That(Counted(_ => []), Does.Contain("(s[w:], 16)"));
    Assert.That(Counted(_ => [I(2)]), Does.Contain("(s[w:w+2], 16)"));
    Assert.That(Counted(start => [AtMost(Length(R(S)), start)]), Does.Contain("(s[w:min(w+2, int64(len(s)))], 16)"));
    // Only the length of a string is never negative: the difference of any other number may wrap.
    Assert.That(Counted(start => [AtMost(R(N), start)]), Does.Contain("(s[int32(w):int32(w)+min(int32(2), n-int32(w))], 16)"));
    Assert.That(Counted(start => [AtMost(Length(R(S)), R(K))]), Does.Contain("(s[int32(w):int32(w)+min("));
    Assert.That(Counted(_ => [I(2)], 7), Does.Contain("(s[int32(w):int32(w)+2], 16)"), "loops in loops, past the budget of the intervals");
  });

  [Test]
  public void AnEndThatWritesSomething_IsNotTakenOutOfItsDifference()
    => Assert.That(Behind(Part(R(S), R(N), Bin(IrBinaryOp.Subtract, Call(R(K)), R(N)))), Is.EqualTo("return s[n : n+(next(k)-n)]"));

  [Test]
  public void AFunctionWithABlockValue_IsNotLookedAt()
    => Assert.That(Problems(new("M", [Function("f", IrType.I32, [S], new IrIf(Not(Hex(S)), Block(Fails), null), new IrReturn(new IrBlockValue(Block(), Length(R(S)))))])), Is.Not.Null);

  [Test]
  public void APatternOfTooManyStates_ProvesNothing()
    => Assert.That(Problems(new("M", [Function("f", IrType.I32, [S], new IrIf(Not(Hex(S, "^(?:abcde){1000}$")), Block(Fails), null), Gives)])), Has.One.Contains("too many states"));

  [Test]
  public void ACounterThatMayLeave32Bits_KeepsItsConversion() {
    var w = L("w", IrType.I64);
    var text = Emit(new("M", [Function("f", IrType.String, [S, w], new IrIf(Not(Hex(S)), Block(new IrReturn(R(S))), null), new IrReturn(Part(R(S), new IrConvert(IrType.I32, R(w)), I(2))))]));
    Assert.That(text, Does.Contain("return s[int32(w) : int32(w)+2]"));
  }

  [TestCase(@"^[0-9A-Fa-f]*$", "", true)]
  [TestCase(@"^[0-9a-f]+$", "i", true)]
  [TestCase(@"^(?:ab|cd){2,3}$", "", true)]
  [TestCase(@"^a$|^b$", "", true)]
  [TestCase(@"^$", "", true)]
  [TestCase(@"^[\x00-\x7f]*$", "", true)]
  [TestCase(@"^[\x00-\x80]*$", "", false)]
  [TestCase(@"^a\u00e9$", "", false)]
  [TestCase(@"[0-9]", "", false)]
  [TestCase(@"^[0-9]+", "", false)]
  [TestCase(@"[0-9]+$", "", false)]
  [TestCase(@"^a|b$", "", false)]
  [TestCase(@"^a$|b$", "", false)]
  [TestCase(@"^a$|^b", "", false)]
  [TestCase(@"a^b$", "", false)]
  [TestCase(@"", "", false)]
  [TestCase(@"$", "", false)]
  [TestCase(@"^", "", false)]
  [TestCase(@"^(a$)*", "", false)]
  [TestCase(@"^(a$)+b*", "", true)]
  [TestCase(@"^^a$", "", true)]
  [TestCase(@"^(?:a*)*$", "", true)]
  public void OnlyAPatternThatPassesNothingButAscii_Proves(string pattern, string flags, bool proves)
    => Assert.That(Behind(Unit(R(S), R(N)), pattern, flags), Is.EqualTo(proves ? "return uint16(s[n])" : "return plyCodeUnitAt(s, n)"));

  private static IrStmt Gives => new IrReturn(Length(R(S)));

  private static readonly (string Name, bool Known, Func<IrStmt[]> Body)[] _flows = [
    ("in the branch", true, () => [new IrIf(Hex(S), Block(Gives), null), Fails]),
    ("in the other branch", false, () => [new IrIf(Hex(S), Block(Fails), Block(Gives))]),
    ("in the other branch of the negation", true, () => [new IrIf(Not(Hex(S)), Block(Fails), Block(Gives))]),
    ("behind a branch that stays", false, () => [new IrIf(Not(Hex(S)), Block(new IrAssign(K, I(1))), null), Gives]),
    ("behind a branch that throws", true, () => [new IrIf(Not(Hex(S)), Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 0), []))), null), Gives]),
    ("behind another branch that leaves", true, () => [new IrIf(Hex(S), Block(new IrAssign(K, I(1))), Block(Fails)), Gives]),
    ("behind two branches, both tested", true, () => [new IrIf(R(Q), Block(new IrIf(Not(Hex(S)), Block(Fails), null)), Block(new IrIf(Not(Hex(S)), Block(Fails), null))), Gives]),
    ("behind two branches, one tested", false, () => [new IrIf(R(Q), Block(new IrIf(Not(Hex(S)), Block(Fails), null)), Block(new IrAssign(K, I(1)))), Gives]),
    ("behind a conjunction", false, () => [new IrIf(Bin(IrBinaryOp.LogicalAnd, R(Q), Not(Hex(S))), Block(Fails), null), Gives]),
    ("behind a disjunction", true, () => [new IrIf(Bin(IrBinaryOp.LogicalOr, R(Q), Not(Hex(S))), Block(Fails), null), Gives]),
    ("in a conjunction", true, () => [new IrIf(Bin(IrBinaryOp.LogicalAnd, Hex(S), Bin(IrBinaryOp.Greater, Length(R(S)), I(3))), Block(Fails), null), new IrReturn(I(0))]),
    ("in a disjunction", true, () => [new IrIf(Bin(IrBinaryOp.LogicalOr, Not(Hex(S)), Bin(IrBinaryOp.Greater, Length(R(S)), I(3))), Block(Fails), null), new IrReturn(I(0))]),
    ("in a disjunction of the test", false, () => [new IrIf(Bin(IrBinaryOp.LogicalOr, Hex(S), Bin(IrBinaryOp.Greater, Length(R(S)), I(3))), Block(Fails), null), new IrReturn(I(0))]),
    ("in a choice", true, () => [new IrReturn(new IrConditional(Hex(S), Length(R(S)), I(0)))]),
    ("in the other side of a choice", false, () => [new IrReturn(new IrConditional(Hex(S), I(0), Length(R(S))))]),
    ("behind branches in a branch that all leave", true, () => [new IrIf(Not(Hex(S)), Block(new IrIf(R(Q), Block(Block(Fails)), Block(Fails))), null), Gives]),
    ("behind branches in a branch one of which leaves", false, () => [new IrIf(Not(Hex(S)), Block(new IrIf(R(Q), Block(Fails), Block(new IrAssign(K, I(1))))), null), Gives]),
    ("behind an empty branch", false, () => [new IrIf(Not(Hex(S)), Block(), null), Gives]),
    ("in a block", true, () => [Block(new IrIf(Not(Hex(S)), Block(Fails), null)), Gives]),
    ("the test of another text", false, () => [new IrIf(Not(Hex(T)), Block(Fails), null), Gives]),
    ("the test of a part", false, () => [new IrIf(Not(RegexOperations.Test(Part(R(S), I(1)), _HEX, "")), Block(Fails), null), Gives]),
    ("behind an assignment", false, () => [new IrIf(Not(Hex(S)), Block(Fails), null), new IrAssign(S, R(T)), Gives]),
    ("behind an assignment in a branch", false, () => [new IrIf(Not(Hex(S)), Block(Fails), null), new IrIf(R(Q), Block(new IrAssign(S, R(T))), null), Gives]),
    ("behind an assignment of another text", true, () => [new IrIf(Not(Hex(S)), Block(Fails), null), new IrAssign(T, R(S)), Gives]),
    ("in a loop that writes it further down", false, () => [new IrIf(Not(Hex(S)), Block(Fails), null), new IrWhile(R(Q), Block(new IrAssign(K, Length(R(S))), new IrAssign(S, R(T)))), new IrReturn(R(K))]),
    ("in a loop that reads it", true, () => [new IrIf(Not(Hex(S)), Block(Fails), null), new IrWhile(R(Q), Block(new IrAssign(K, Length(R(S))))), new IrReturn(R(K))]),
    ("behind a loop a test in it leaves", false, () => [new IrWhile(R(Q), Block(new IrIf(Not(Hex(S)), Block(new IrBreak()), null))), Gives]),
    ("in a loop behind a test that goes on", true, () => [new IrWhile(R(Q), Block(new IrIf(Not(Hex(S)), Block(new IrContinue()), null), Gives)), Fails])
  ];

  private static string[] Flows => [.. _flows.Select(flow => flow.Name)];

  [TestCaseSource(nameof(Flows))]
  public void TheProof_HoldsWhereTheTestWasTrue(string name) {
    var (_, known, body) = _flows.Single(flow => flow.Name == name);
    var text = Counts(body());
    Assert.That(text, known ? Does.Contain("len(s)").And.Not.Contain("plyUTF16Len(s)") : Does.Contain("plyUTF16Len(s)").And.Not.Contain(" len(s)"));
  }

  [Test]
  public void ATextAClosureCaptures_IsNotKnown() {
    var c = L("c", IrType.Function(IrType.I32));
    var read = new IrLambda(c.Type, [S], [], [], Block(new IrReturn(Length(R(S)))));
    Assert.That(Counts(new IrIf(Not(Hex(S)), Block(Fails), null), new IrDeclare(c, read), new IrReturn(Length(R(S)))), Does.Contain("return plyUTF16Len(s)").And.Not.Contain("len(s))"));
  }

  [Test]
  public void ATextAReferenceIsBoundTo_IsNotKnown() {
    var place = L("place", IrType.String) with { Mode = IrLocalMode.Ref };
    var clear = Function("clear", IrType.Void, [place], new IrRefStore(place, new IrStrConst("é")));
    var text = Emit(new("M", [clear, Function("f", IrType.I32, [S], new IrIf(Not(Hex(S)), Block(Fails), null), new IrExprStmt(new IrCall("clear", IrType.Void, [new IrRef(R(S))])), Gives)]));
    Assert.That(text, Does.Contain("return plyUTF16Len(s)").And.Not.Contain("int32(len(s))"));
  }

  [Test]
  public void AModuleThatAsksForAClass_KeepsTheHelpersThatPanic() {
    var tries = new IrTry(Block(new IrReturn(Unit(R(S), R(N)))), [new IrCatch(IrExceptionClass.IndexOutOfRangeException, null, null, Block(new IrReturn(C(IrType.U16, 0))))], null);
    var text = Emit(new("M", [Function("f", IrType.U16, [S, N], new IrIf(Not(Hex(S)), Block(new IrReturn(C(IrType.U16, 1))), null), tries), Function("g", IrType.I32, [S], new IrIf(Not(Hex(S)), Block(Fails), null), Gives)]));
    Assert.That(text, Does.Contain("plyCodeUnitAt(s, n)").And.Contain("return int32(len(s))"));
  }

  [Test]
  public void AConstantGoRefuses_KeepsTheHelper() => Assert.Multiple(() => {
    Assert.That(Behind(Unit(R(S), I(-1))), Is.EqualTo("return plyCodeUnitAt(s, -1)"));
    Assert.That(Behind(Unit(R(S), I(0))), Is.EqualTo("return uint16(s[0])"));
    Assert.That(Behind(Part(R(S), I(-1))), Is.EqualTo("return plySubstringFrom(s, -1)"));
    Assert.That(Behind(Part(R(S), R(N), I(-1))), Is.EqualTo("return plySubstring(s, n, -1)"));
    Assert.That(Behind(Part(R(S), I(1), I(int.MaxValue))), Does.StartWith("return plySubstring(s, 1, "));
    Assert.That(Behind(Part(R(S), I(1), I(int.MaxValue - 1))), Is.EqualTo("return s[1:2147483647]"));
    Assert.That(Behind(Part(R(S), new IrConvert(IrType.I32, C(IrType.I64, 5)), R(K))), Does.StartWith("return plySubstring(s, "));
  });

  [Test]
  public void AnAsciiLiteral_IsIndexedAndCutByBytes() => Assert.Multiple(() => {
    static string Value(IrExpr value) => BodyOf(value.Type, [], new IrReturn(value));
    var text = new IrStrConst("0123");
    Assert.That(Value(Unit(text, R(N))), Is.EqualTo("return uint16(\"0123\"[n])"));
    Assert.That(Value(Unit(text, I(3))), Is.EqualTo("return uint16(\"0123\"[3])"));
    Assert.That(Value(Unit(text, I(4))), Is.EqualTo("return plyCodeUnitAt(\"0123\", 4)"));
    Assert.That(Value(Part(text, R(N), R(K))), Is.EqualTo("return \"0123\"[n : n+k]"));
    Assert.That(Value(Part(text, I(1), I(3))), Is.EqualTo("return \"0123\"[1:4]"));
    Assert.That(Value(Part(text, I(2), I(3))), Is.EqualTo("return plySubstring(\"0123\", 2, 3)"));
    Assert.That(Value(Part(text, I(5))), Is.EqualTo("return plySubstringFrom(\"0123\", 5)"));
    Assert.That(Value(Part(text, R(N), I(5))), Is.EqualTo("return plySubstring(\"0123\", n, 5)"));
    Assert.That(Value(Unit(new IrStrConst("é1"), R(N))), Is.EqualTo("return plyCodeUnitAt(\"é1\", n)"));
  });

  [Test]
  public void AUnitInFrontOfACallThatWrites_IsReadFirst() {
    var sum = Bin(IrBinaryOp.Add, new IrConvert(IrType.I32, Unit(R(S), R(N))), Call(R(K)));
    Assert.That(Behind(sum), Does.Match(@"^(\w+) := int32\((uint16\()?s\[n\]\)+\nreturn \1 \+ next\(k\)$"));
  }

  [Test]
  public void APartNobodyReads_IsStillAStatementOfGo()
    => Assert.That(Counts(new IrIf(Not(Hex(S)), Block(Fails), null), new IrExprStmt(Part(R(S), R(N))), new IrReturn(I(0))), Does.Contain("_ = s[n:]"));

}
