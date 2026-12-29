using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>How many low bits a read needs (#3944), a type for each value of a variable (#3945), and the counters of loops (#3946).</summary>
public sealed partial class BigWordTests {

  // ---- #3944 ----------------------------------------------------------------------------------

  [TestCase("(z >> 8n) & 0xFFn", true)]
  [TestCase("0xFFn & (z >> 8n)", true)]
  [TestCase("(z >> 0n) & M", true)]
  [TestCase("(z >> 56n) & 0xFFn", true)]
  [TestCase("(z >> 57n) & 0xFFn", false)]
  [TestCase("(z >> 63n) & 1n", true)]
  [TestCase("(z >> 64n) & 1n", false)]
  [TestCase("(z >> 4n) & (z >> 5n)", false)]
  [TestCase("(z & 0xFFn) >> 3n", true)]
  [TestCase("(z >> BigInt(n & 31)) & 0xFFFFFFFFn", true)]
  [TestCase("(z >> BigInt(n & 31)) & 0x3FFFFFFFFn", false)]
  [TestCase("(z >> BigInt(n)) & 0xFFn", false)]
  [TestCase("(z >> BigInt((n & 7) - 1 + 1)) & 0xFFn", true)]
  [TestCase("(((z >> 48n) & 0xFFFFn) >> 4n) & 0xFn", true)]
  [TestCase("(((z >> 50n) & 0xFFFFn) >> 4n) & 0xFFn", true)]
  [TestCase("(((z >> 50n) & 0xFFFFn) >> 6n) & 0xFFFn", false)]
  [TestCase("((z >> 50n) & 0xFFFFn) >> 4n", false)]
  [TestCase("((z >> 8n) + (z >> 3n) - z * (z >> 40n)) & 0xFFn", true)]
  [TestCase("(~(z >> 8n) ^ (z << 7n) | -z) & 0xFFFFn", true)]
  [TestCase("(n > 3 ? z >> 8n : z) & 0xFFn", true)]
  [TestCase("(n > 3 ? z >> 60n : z) & 0xFFn", false)]
  [TestCase("((z >> 60n) / 3n) & 0xFn", false)]
  [TestCase("xor(z >> 8n, z) & 0xFFn", true)]
  [TestCase("Number((z >> 56n) & 0xFFn)", true)]
  [TestCase("Number((z >> 57n) & 0xFFn)", false)]
  [TestCase("Number(BigInt.asUintN(32, z >> 32n))", true)]
  [TestCase("Number(BigInt.asUintN(32, z >> 33n))", false)]
  public void AShiftToTheRight_NeedsAsManyBitsMoreAsItMoves(string read, bool isWord)
    => Holds($"let z = BigInt(n) * 0x9E3779B97F4A7C15F39Cn; if (n > 2) z = z * z - 5n; return ({read}).toString();", "f.z", isWord);

  /// <summary>What an integer keeps of a number is what the number is read for.</summary>
  [TestCase("u8", 56, -1, true)]
  [TestCase("u8", 57, -1, false)]
  [TestCase("i32", 32, -1, true)]
  [TestCase("i32", 33, -1, false)]
  [TestCase("i64", 0, -1, true)]
  [TestCase("i64", 1, -1, false)]
  [TestCase("u64", 1, -1, false)]
  [TestCase("i64", 56, 255, true)]
  [TestCase("i64", 57, 255, false)]
  [TestCase("u64", 63, 1, true)]
  [TestCase("u64", 64, 0, true)]
  [TestCase("u8", 60, 15, true)]
  [TestCase("u8", 60, 31, false)]
  public void ACutToAnInteger_NeedsItsBits(string name, int count, int mask, bool isWord) {
    var type = name switch { "u8" => IrType.U8, "i32" => IrType.I32, "i64" => IrType.I64, _ => IrType.U64 };
    var (z, seen) = (L("z", IrType.BigInt), L("seen", IrType.I64));
    IrExpr cut = new IrConvert(type, Bin(IrBinaryOp.ShiftRight, R(z), I(count)));
    // The masks of an integer are of 32 bits or wider.
    if (mask >= 0)
      cut = type == IrType.U8 ? Bin(IrBinaryOp.And, new IrConvert(IrType.I32, Bin(IrBinaryOp.ShiftRight, R(z), I(count))), I(mask)) : Bin(IrBinaryOp.And, cut, C(type, mask));
    var words = Kept(new IrDeclare(z, Drawn64()), new IrDeclare(seen, new IrConvert(IrType.I64, cut)), new IrReturn(new IrConvert(IrType.BigInt, R(seen))));
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord));
  }

  /// <summary>A number that stays one of any size is cut to a word in front of the shift where that is enough.</summary>
  [Test]
  public void AShiftOfANumber_IsOneOfItsLowWord() {
    var words = Same(F("let z = BigInt(n) * 0x9E3779B97F4A7C15F39Cn; if (n > 2) z = z * z - 5n; return ((z >> 9n) & 0xFFFFn).toString() + z.toString();"));
    var shifts = IrTree.Nodes(words.Functions.Single(function => function.Name == "f").Body).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.ShiftRight).ToList();
    Assert.That(shifts, Is.Not.Empty.And.All.Matches<IrBinary>(shift => shift.Type == IrType.U64));
  }

  /// <summary>A mask that cuts nothing off a word that is there already leaves nothing to store; go vet reports what would.</summary>
  [TestCase("this._v = this._v & M;", 0)]
  [TestCase("this._v = BigInt.asUintN(64, this._v);", 0)]
  [TestCase("this._v = M & this._v;", 1)]
  [TestCase("this._v = this._v & 0xFFFFn;", 1)]
  [TestCase("this._v = this._u & M;", 1)]
  [TestCase("this._v = box._v & M;", 1)]
  [TestCase("box._v = box._v & M;", 1)]
  [TestCase("kept = kept & M;", 0)]
  [TestCase("kept = other & M;", 1)]
  public void AMaskOfAWord_StoresNothing(string statement, int stores) {
    var words = Same(Boxed("constructor(n) { /** @type {bigint} */ this._v = rotl(BigInt(n), 3); /** @type {bigint} */ this._u = 5n; } /** @param {Box} box */ cut(box) { " + statement + " } read() { return (this._v >> 1n).toString() + (this._u >> 1n).toString() + (kept >> 1n).toString(); }",
      "kept = rotl(BigInt(n), 5); other = rotl(BigInt(n), 6); box.cut(new Box(n + 1)); return box.read();", "let kept = 0n; let other = 0n;"));
    Assert.That(IrBodies.Statements(words.Functions.Single(function => function.Name.EndsWith("cut", StringComparison.Ordinal)).Body).Count(node => node is IrFieldStore or IrGlobalAssign), Is.EqualTo(stores));
  }

  /// <summary>The text of a count that is one number has no mask of it.</summary>
  [Test]
  public void AConstantCount_IsWrittenAsOne()
    => Assert.That(Text(Script("/** @param {bigint} v @param {int32} k @returns {bigint} */ function shl(v, k) { return v << BigInt(k); } /** @param {int32} n */ export function f(n) { let v = 0n; for (let i = 0; i < 8; i++) v = shl(v, 8) | BigInt((n + i) & 255); return Number(v >> 40n) | 0; }")), Does.Contain("v<<8 |").And.Not.Contain("&63").And.Not.Contain("& 63"));

  // ---- #3945 ----------------------------------------------------------------------------------

  private static string Kinds(IrModule words, string function, string name) {
    var body = words.Functions.Single(other => other.Name == function);
    return string.Join(' ', body.Parameters.Concat(body.Locals).Distinct().Where(local => local.Name == name || local.Name.StartsWith(name + "$", StringComparison.Ordinal)).Select(local => local.Type == IrType.U64 ? "word" : "number").Order());
  }

  // The first value of z has 80 bits, and all of them are read.
  [TestCase("z = (z >> 7n) & M; return (z >> 3n).toString();", "number word")]
  [TestCase("z = (z >> 7n) & M; z = z ^ (z >> 30n); z = z * 5n & M; z = xor(z, z >> 27n); return (z).toString();", "number word")]
  [TestCase("z = z & M; return (z >> 3n).toString();", "word")]
  [TestCase("z = z >> 7n; z = z * z; return (z).toString();", "number")]
  [TestCase("z = (z >> 7n) & M; z = z * z - 1n; z = (z >> 2n) & M; return (z >> 1n).toString();", "number word")]
  [TestCase("z = (z >> 7n) & M; for (let i = 0; i < 3; i++) z = xor(z, z >> 9n); return (z >> 1n).toString();", "number word")]
  [TestCase("for (let i = 0; i < 3; i++) z = (z >> 9n) & M; return (z >> 1n).toString();", "number")]
  [TestCase("if (n > 2) z = z * z; z = (z >> 7n) & M; return (z >> 1n).toString();", "number word")]
  [TestCase("if (n > 2) { z = (z >> 7n) & M; } return (z >> 1n).toString();", "number")]
  [TestCase("const s = () => z; z = (z >> 7n) & M; return (s() >> 1n).toString();", "number")]
  [TestCase("const y = z; z = 7n; return ((y / z) >> 1n).toString();", "number word")]
  public void EachValueOfAVariable_HasATypeOfItsOwn(string body, string kinds)
    => Assert.That(Kinds(Same(F($"let z = BigInt(n) * 0x9E3779B97F4A7C15F39Cn; {body}")), "f", "z"), Is.EqualTo(kinds));

  [TestCase("if (n > 2) v = v * v; v = (v >> 1n) & M; return v >> 3n;", "number word")]
  [TestCase("v = (v >> 1n) & M; return v >> 3n;", "number word")]
  [TestCase("v = v >> 1n; v = v >> 2n; return v;", "number")]
  public void EachValueOfAParameter_HasATypeOfItsOwn(string body, string kinds) {
    var words = Same(Script(Helpers + $"/** @param {{bigint}} v @param {{int32}} n @returns {{bigint}} */ function g(v, n) {{ {body} }} export function f(n) {{ return g(BigInt(n) * 0x9E3779B97F4A7C15F39Cn, n).toString(); }}"));
    Assert.That(Kinds(words, "g", "v"), Is.EqualTo(kinds));
  }

  /// <summary>What is split, by where a variable is declared and what else names it.</summary>
  [TestCase("own", true)]
  [TestCase("block value", true)]
  [TestCase("inner", true)]
  [TestCase("declared twice", false)]
  [TestCase("bound", false)]
  [TestCase("reference", false)]
  public void AVariable_IsSplitWhereItsBlockDeclaresIt(string kind, bool isSplit) {
    var (z, y, other) = (L("z", IrType.BigInt), L("y", IrType.BigInt), L("p", IrType.BigInt) with { Mode = IrLocalMode.Ref });
    IrStmt first = new IrDeclare(z, Drawn64()), kept = new IrDeclare(y, Bin(IrBinaryOp.ShiftRight, R(z), I(70)));
    IrStmt again = new IrAssign(z, Masked(Bin(IrBinaryOp.ShiftRight, R(z), I(3))));
    IrStmt end = new IrReturn(Bin(IrBinaryOp.Xor, R(y), Bin(IrBinaryOp.ShiftRight, R(z), I(1))));
    IrStmt[] body = kind switch {
      "block value" => [first, kept, again, new IrReturn(new IrBlockValue(Block(new IrAssign(z, Masked(Bin(IrBinaryOp.Add, R(z), R(y))))), Bin(IrBinaryOp.ShiftRight, R(z), I(1))))],
      "inner" => [new IrIf(Bin(IrBinaryOp.Greater, R(_count), I(-9)), Block(first, kept, again, end), null), new IrReturn(new IrBigConst(0))],
      "declared twice" => [new IrIf(Bin(IrBinaryOp.Greater, R(_count), I(2)), Block(new IrDeclare(z, new IrBigConst(-3)), new IrReturn(R(z))), null), first, kept, again, end],
      "bound" => [first, kept, new IrReturn(Bin(IrBinaryOp.Add, new IrBind(z, Masked(Bin(IrBinaryOp.ShiftRight, R(z), I(3)))), Bin(IrBinaryOp.ShiftRight, R(z), I(1))))],
      "reference" => [first, kept, new IrDeclare(other, new IrRef(R(z))), again, new IrReturn(Bin(IrBinaryOp.Xor, R(y), Bin(IrBinaryOp.ShiftRight, new IrRefLoad(other), I(1))))],
      _ => [first, kept, again, end]
    };
    Assert.That(Kinds(Kept(body), "f", "z"), Is.EqualTo(isSplit ? "number word" : "number"));
  }

  [Test]
  public void AFunctionWithoutWords_IsItself() {
    var module = F("let z = BigInt(n) * 0x9E3779B97F4A7C15F39Cn; z = z * z; z = z >> 90n; return z.toString();");
    var words = Same(module);
    Assert.That(Kinds(words, "f", "z"), Is.EqualTo("number"));
    Assert.That(words.Functions.SelectMany(function => function.Locals).Any(local => local.Name.StartsWith("z$", StringComparison.Ordinal)), Is.False);
  }

  // ---- #3946 ----------------------------------------------------------------------------------

  // Some of the bytes, no more than eight of them, are a word.
  [TestCase("for (let i = 0; i < Math.min(8, b.length); ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < Math.min(b.length, 8); ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < Math.min(9, b.length); ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", false)]
  [TestCase("for (let i = 0; i <= Math.min(7, b.length - 1); ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i <= Math.min(8, b.length - 1); ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", false)]
  [TestCase("const m = Math.min(8, b.length); for (let i = 0; i < m; ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("let m = Math.min(8, b.length); if (n > 90) m = n; for (let i = 0; i < m; ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", false)]
  [TestCase("for (let i = 0; i < b.length; ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", false)]
  [TestCase("for (let i = 0; i < 8 && i < b.length; ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < b.length && i < 8; ++i) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 7; i >= 0; --i) if (i < b.length) v = v | (BigInt(b[i]) << BigInt(i * 8));", true)]
  [TestCase("for (let i = Math.min(8, b.length) - 1; i >= 0; --i) v = v | (BigInt(b[i]) << BigInt(i * 8));", false)]
  public void BytesGatheredByACounter_AreAWord(string loop, bool isWord)
    => Holds($"const b = new Uint8Array(n % 12); for (let k = 0; k < b.length; ++k) b[k] = n * 7 + k; let v = 0n; {loop} if (n > 5) v = v ^ 3n; return (v >> 1n).toString();", "f.v", isWord);

  /// <summary>A count computed with integers from a counter the range analysis does not know.</summary>
  [TestCase(IrBinaryOp.Multiply, 8, 0, true)]
  [TestCase(IrBinaryOp.MultiplyChecked, 9, 0, true)]
  [TestCase(IrBinaryOp.Multiply, 10, 0, false)]
  [TestCase(IrBinaryOp.Add, 56, 0, true)]
  [TestCase(IrBinaryOp.AddChecked, 57, 0, false)]
  [TestCase(IrBinaryOp.Subtract, 0, 0, true)]
  [TestCase(IrBinaryOp.SubtractChecked, 1, 0, false)]
  [TestCase(IrBinaryOp.Multiply, 1, int.MaxValue, false)]
  public void ACountOfIntegers_IsKnownByTheCounter(IrBinaryOp op, int by, int more, bool isKnown) {
    var (z, i, s) = (L("z", IrType.BigInt), L("i", IrType.I32), L("s", IrType.BigInt));
    var count = Bin(op, R(i), I(by));
    if (more > 0)
      count = Bin(IrBinaryOp.Multiply, count, I(more));
    var limit = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [I(8), new IrArrayLength(R(_words))]);
    var words = Kept(Three(), new IrDeclare(z, Drawn64()), new IrDeclare(s, new IrBigConst(0)), new IrDeclare(i, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(i), limit), Block(new IrAssign(s, Bin(IrBinaryOp.Xor, R(s), Bin(IrBinaryOp.ShiftRight, Masked(R(z)), count))), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1))))),
      new IrReturn(R(s)));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => node is IrBinary { Op: IrBinaryOp.ShiftRight, Type.IsBigInt: true }), Is.EqualTo(!isKnown));
  }

  /// <summary>The values of a counter that is a <c>number</c>, and of those that are none.</summary>
  [TestCase("up", 8, true)]
  [TestCase("up", 9, false)]
  [TestCase("up to", 7, true)]
  [TestCase("up to", 8, false)]
  [TestCase("down", -1, true)]
  [TestCase("down to", 0, true)]
  [TestCase("down to", -1, false)]
  [TestCase("minimum", 8, true)]
  [TestCase("variable", 8, true)]
  [TestCase("other variable", 8, false)]
  [TestCase("both", 8, true)]
  [TestCase("for", 8, true)]
  [TestCase("twice", 8, false)]
  [TestCase("half", 8, false)]
  [TestCase("fraction", 8, false)]
  [TestCase("equal", 8, false)]
  [TestCase("written", 8, false)]
  [TestCase("behind", 8, false)]
  [TestCase("captured", 8, false)]
  public void ACounter_IsKnownByItsLoop(string kind, int limit, bool isKnown) {
    var (z, i, s, m) = (L("z", IrType.BigInt), L("i", IrType.F64), L("s", IrType.BigInt), L("m", IrType.F64));
    IrExpr Bound(double value) => Bin(kind.StartsWith("down", StringComparison.Ordinal) ? kind == "down" ? IrBinaryOp.Greater : IrBinaryOp.GreaterOrEqual : kind switch { "up to" => IrBinaryOp.LessOrEqual, "equal" => IrBinaryOp.NotEqual, _ => IrBinaryOp.Less }, R(i), F64(value));
    IrExpr open = new IrConvert(IrType.F64, R(_count)), least = new IrIntrinsic(IrIntrinsicOp.Min, IrType.F64, [open, F64(limit)]);
    var isDown = kind.StartsWith("down", StringComparison.Ordinal);
    var count = new IrConvert(IrType.I32, Bin(IrBinaryOp.Multiply, R(i), F64(8)), IrConversion.Trap);
    IrStmt gather = new IrAssign(s, Bin(IrBinaryOp.Xor, R(s), Bin(IrBinaryOp.And, Bin(IrBinaryOp.ShiftRight, R(z), count), new IrBigConst(255))));
    IrStmt step = new IrAssign(i, Bin(isDown ? IrBinaryOp.Subtract : IrBinaryOp.Add, R(i), F64(kind switch { "twice" => 2, "half" => 0.5, _ => 1 })));
    IrExpr condition = kind switch {
      "minimum" => Bin(IrBinaryOp.Less, R(i), least),
      "variable" or "other variable" => Bin(IrBinaryOp.Less, R(i), R(m)),
      "both" => Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, I(1), I(2)), Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(i), open), Bound(limit))),
      _ => Bound(limit)
    };
    IrStmt[] body = kind == "written" ? [new IrIf(Bin(IrBinaryOp.Greater, R(i), F64(90)), Block(new IrAssign(i, F64(0))), null), gather] : [gather];
    IrStmt loop = kind == "for" ? new IrFor(condition, Block(body), Block(step)) : new IrWhile(condition, Block([.. body, step]));
    IrStmt[] changed = kind == "other variable" ? [new IrIf(Bin(IrBinaryOp.Greater, R(_count), I(900)), Block(new IrAssign(m, open)), null)] : [];
    IrStmt[] start = [new IrDeclare(z, Drawn64()), new IrDeclare(s, new IrBigConst(0)), new IrDeclare(m, least), .. changed, new IrDeclare(i, F64(isDown ? 7 : kind == "fraction" ? 0.5 : 0))];
    IrStmt[] end = kind == "behind" ? [loop, gather] : [loop];
    IrStmt[] captured = kind == "captured" ? [new IrExprStmt(new IrInvoke(IrType.F64, new IrLambda(IrType.Function(IrType.F64), [i], [], [], Block(new IrReturn(R(i)))), []))] : [];
    var words = Kept([.. start, .. captured, .. end, new IrReturn(R(s))]);
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => node is IrBinary { Op: IrBinaryOp.ShiftRight, Type.IsBigInt: true }), Is.EqualTo(!isKnown));
  }

}
