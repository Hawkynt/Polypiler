using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A place that is given an operation on itself is a compound assignment (#3522). The programs are held against the
/// interpreter, with the undefined behaviour sanitizer.
/// </summary>
[TestFixture]
public sealed class CppCompoundTests {

  private static string Emitted(IrModule module, CppProfile? profile = null)
    => CppEmitter.Emit(Legalize(module, profile ?? CppProfile.Cpp20), profile ?? CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static string Emitted(string members, CppProfile? profile = null) => Emitted(ImportCSharp("public class Cell { public uint V; public int W; public uint[] Data; public Cell(uint[] data) { this.Data = data; } } public struct Pair { public uint X; public int Y; } public static class C { " + members + " }"), profile);

  /// <summary>The text of <c>f(x, y)</c>, which gives <c>x</c> of a type a value and returns it.</summary>
  private static string Given(IrType type, Func<IrExpr, IrExpr, IrExpr> value, IrType? other = null, CppProfile? profile = null) {
    var (x, y) = (L("x", type), L("y", other ?? type));
    return Emitted(new IrModule("M", [Function("f", type, [x, y], new IrAssign(x, value(R(x), R(y))), new IrReturn(R(x)))]), profile);
  }

  private static IrExpr To(IrType type, IrExpr value) => value.Type == type ? value : new IrConvert(type, value);

  [TestCase(IrBinaryOp.Add, "x += y;")]
  [TestCase(IrBinaryOp.Subtract, "x -= y;")]
  [TestCase(IrBinaryOp.Multiply, "x *= y;")]
  [TestCase(IrBinaryOp.And, "x &= y;")]
  [TestCase(IrBinaryOp.Or, "x |= y;")]
  [TestCase(IrBinaryOp.Xor, "x ^= y;")]
  public void AnUnsignedNumber(IrBinaryOp op, string expected) {
    Assert.That(Given(IrType.U32, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected}\n"));
    Assert.That(Given(IrType.U64, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected}\n"));
    Assert.That(Given(IrType.U32, (x, y) => To(IrType.U32, Bin(op, To(IrType.I32, x), y)), IrType.I32), Does.Contain($"  {expected}\n"), "through conversions that keep the bits");
    Assert.That(Given(IrType.U32, (x, y) => Bin(op, x, To(IrType.U32, y)), IrType.U8), Does.Contain($"  {expected}\n"), "a byte is widened by C++");
    Assert.That(Given(IrType.U32, (x, y) => To(IrType.U32, Bin(op, To(IrType.U64, x), y)), IrType.U64), Does.Contain($"  {expected.Replace("y;", "static_cast<std::uint32_t>(y);", StringComparison.Ordinal)}\n"), "the low bits of a wide one");
  }

  [TestCase(IrBinaryOp.Add, "x += static_cast<std::uint32_t>(y);")]
  [TestCase(IrBinaryOp.Subtract, "x -= static_cast<std::uint32_t>(y);")]
  [TestCase(IrBinaryOp.Multiply, "x *= static_cast<std::uint32_t>(y);")]
  [TestCase(IrBinaryOp.And, "x &= y;")]
  [TestCase(IrBinaryOp.Or, "x |= y;")]
  [TestCase(IrBinaryOp.Xor, "x ^= y;")]
  public void ASignedNumber_IsComputedInTheUnsignedTypeWhereItMayOverflow(IrBinaryOp op, string expected) {
    Assert.That(Given(IrType.I32, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected}\n"));
    Assert.That(Given(IrType.I64, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected.Replace("32", "64", StringComparison.Ordinal)}\n"));
  }

  [TestCase(IrBinaryOp.Add, "x += y;")]
  [TestCase(IrBinaryOp.Subtract, "x -= y;")]
  [TestCase(IrBinaryOp.Multiply, "x *= static_cast<std::uint32_t>(y);")]
  [TestCase(IrBinaryOp.Xor, "x ^= y;")]
  public void ANumberOfFewerBits(IrBinaryOp op, string expected) {
    foreach (var type in new[] { IrType.U8, IrType.I8, IrType.U16, IrType.I16 })
      Assert.That(Given(type, (x, y) => To(type, Bin(op, To(IrType.I32, x), To(IrType.I32, y)))), Does.Contain($"  {expected}\n"), type.ToString());
  }

  [Test]
  public void AConstant() => Assert.Multiple(() => {
    Assert.That(Given(IrType.U32, (x, _) => Bin(IrBinaryOp.Add, x, U(7))), Does.Contain("  x += 7u;\n"));
    Assert.That(Given(IrType.U64, (x, _) => Bin(IrBinaryOp.Xor, x, U64(7))), Does.Contain("  x ^= 7ULL;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.Add, x, I(7))), Does.Contain("  x += 7u;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.Add, x, I(-7))), Does.Contain("  x -= 7u;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.Subtract, x, I(int.MinValue))), Does.Contain("  x += 2147483648u;\n"));
    Assert.That(Given(IrType.I64, (x, _) => Bin(IrBinaryOp.Subtract, x, I64(-7))), Does.Contain("  x += 7ULL;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.And, x, I(-8))), Does.Contain("  x &= -8;\n"));
    Assert.That(Given(IrType.I64, (x, _) => Bin(IrBinaryOp.And, x, I64(-8))), Does.Contain("  x &= -8LL;\n"));
    Assert.That(Given(IrType.U8, (x, _) => To(IrType.U8, Bin(IrBinaryOp.And, To(IrType.I32, x), I(252)))), Does.Contain("  x &= 252;\n"));
    Assert.That(Given(IrType.U8, (x, _) => To(IrType.U8, Bin(IrBinaryOp.Add, To(IrType.I32, x), I(3)))), Does.Contain("  x += 3u;\n"));
    Assert.That(Given(IrType.F64, (x, _) => Bin(IrBinaryOp.Add, x, F64(8))), Does.Contain("  x += 8.0;\n"));
  });

  [Test]
  public void AStepByOne_IsTheOperatorWhereItCannotOverflow() => Assert.Multiple(() => {
    foreach (var type in new[] { IrType.U32, IrType.U64, IrType.U8, IrType.I16 }) {
      var computed = type.Bits < 32 ? IrType.I32 : type;
      Assert.That(Given(type, (x, _) => To(type, Bin(IrBinaryOp.Add, To(computed, x), C(computed, 1)))), Does.Contain("  ++x;\n"), type.ToString());
      Assert.That(Given(type, (x, _) => To(type, Bin(IrBinaryOp.Subtract, To(computed, x), C(computed, 1)))), Does.Contain("  --x;\n"), type.ToString());
    }

    Assert.That(Given(IrType.I16, (x, _) => To(IrType.I16, Bin(IrBinaryOp.Add, To(IrType.I32, x), I(-1)))), Does.Contain("  --x;\n"));
    Assert.That(Given(IrType.F64, (x, _) => Bin(IrBinaryOp.Add, x, F64(1))), Does.Contain("  ++x;\n"));
    Assert.That(Given(IrType.F32, (x, _) => Bin(IrBinaryOp.Subtract, x, F32(1))), Does.Contain("  --x;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.Add, x, I(1))), Does.Contain("  x += 1u;\n"));
  });

  [Test]
  public void AShift() => Assert.Multiple(() => {
    Assert.That(Given(IrType.U32, (x, _) => Bin(IrBinaryOp.ShiftLeft, x, I(33))), Does.Contain("  x <<= 1;\n"));
    Assert.That(Given(IrType.U32, (x, y) => Bin(IrBinaryOp.ShiftRight, x, y), IrType.I32), Does.Contain("  x >>= y & 31;\n"));
    Assert.That(Given(IrType.U64, (x, y) => Bin(IrBinaryOp.ShiftRightLogical, x, y), IrType.I32), Does.Contain("  x >>= y & 63;\n"));
    Assert.That(Given(IrType.U32, (x, _) => To(IrType.U32, Bin(IrBinaryOp.ShiftRightLogical, To(IrType.I32, x), I(3)))), Does.Contain("  x >>= 3;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.ShiftRight, x, I(3))), Does.Contain("  x >>= 3;\n"));
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.ShiftLeft, x, I(3))), Does.Contain("  x <<= 3;\n"));
    Assert.That(Given(IrType.U8, (x, _) => To(IrType.U8, Bin(IrBinaryOp.ShiftRight, To(IrType.I32, x), I(3)))), Does.Contain("  x >>= 3;\n"));
    Assert.That(Given(IrType.U16, (x, _) => To(IrType.U16, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, x), I(15)))), Does.Contain("  x <<= 15;\n"));
  });

  [Test]
  public void AShiftCppDoesNotGiveTheSame_StaysAnAssignment() => Assert.Multiple(() => {
    foreach (var op in new[] { IrBinaryOp.ShiftRight, IrBinaryOp.ShiftLeft })
      Assert.That(Given(IrType.I32, (x, _) => Bin(op, x, I(3)), profile: CppProfile.Cpp17), Does.Contain("  x = "), "C++17 leaves it open");
    Assert.That(Given(IrType.I32, (x, _) => Bin(IrBinaryOp.ShiftRightLogical, x, I(3))), Does.Contain("  x = "), "the sign would come in");
    Assert.That(Given(IrType.U32, (x, _) => To(IrType.U32, Bin(IrBinaryOp.ShiftRight, To(IrType.I32, x), I(3)))), Does.Contain("  x = "), "the sign would be lost");
    Assert.That(Given(IrType.U32, (x, _) => To(IrType.U32, Bin(IrBinaryOp.ShiftRight, To(IrType.U64, x), I(35)))), Does.Contain("  x = "), "a count of 64 bits");
    Assert.That(Given(IrType.U16, (x, _) => To(IrType.U16, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, x), I(16)))), Does.Contain("  x = "), "an int may overflow");
    Assert.That(Given(IrType.U16, (x, y) => To(IrType.U16, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, x), y)), IrType.I32), Does.Contain("  x = "), "by any count");
    Assert.That(Given(IrType.U16, (x, _) => To(IrType.U16, Bin(IrBinaryOp.ShiftLeft, To(IrType.U64, x), I(1)))), Does.Contain("  x = "), "computed in 64 bits");
    Assert.That(Given(IrType.I16, (x, _) => To(IrType.I16, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, x), I(1)))), Does.Contain("  x = "), "a negative int");
    Assert.That(Given(IrType.I8, (x, _) => To(IrType.I8, Bin(IrBinaryOp.ShiftRightLogical, To(IrType.I32, x), I(1)))), Does.Contain("  x = "));
  });

  [Test]
  public void TheOtherSide_WhereTheOrderOfTheSidesDoesNotMatter() => Assert.Multiple(() => {
    Assert.That(Given(IrType.U32, (x, y) => Bin(IrBinaryOp.Xor, y, x)), Does.Contain("  x ^= y;\n"));
    Assert.That(Given(IrType.U32, (x, y) => Bin(IrBinaryOp.Subtract, y, x)), Does.Contain("  x = y - x;\n"));
    Assert.That(Given(IrType.F64, (x, y) => Bin(IrBinaryOp.Add, y, x)), Does.Contain("  x = y + x;\n"), "which NaN comes out is open");
    Assert.That(Given(IrType.U32, (x, y) => Bin(IrBinaryOp.Add, y, U(1))), Does.Contain("  x = y + 1u;\n"));
    Assert.That(Given(IrType.U32, (x, y) => To(IrType.U32, Bin(IrBinaryOp.AddChecked, x, y))), Does.Not.Contain("+="), "a checked sum");
    Assert.That(Given(IrType.U32, (x, y) => Bin(IrBinaryOp.Divide, x, y)), Does.Not.Contain("/="), "a division throws");
  });

  [TestCase(IrBinaryOp.Add, "x += y;")]
  [TestCase(IrBinaryOp.Subtract, "x -= y;")]
  [TestCase(IrBinaryOp.Multiply, "x *= y;")]
  [TestCase(IrBinaryOp.Divide, "x /= y;")]
  public void AFloatingPointNumber(IrBinaryOp op, string expected) {
    Assert.That(Given(IrType.F64, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected}\n"));
    Assert.That(Given(IrType.F32, (x, y) => Bin(op, x, y)), Does.Contain($"  {expected}\n"));
  }

  [Test]
  public void ARemainderOfFloatingPoint_IsAFunction() => Assert.That(Given(IrType.F64, (x, y) => Bin(IrBinaryOp.Remainder, x, y)), Does.Contain("  x = std::fmod(x, y);\n"));

  [TestCase("public static void F(uint[] a, int i, uint y) { a[i + 1] = a[i + 1] ^ y; }", "  ply_at(a, static_cast<std::int32_t>(static_cast<std::uint32_t>(i) + 1u)) ^= y;\n", TestName = "an element")]
  [TestCase("public static void F(uint[] a, int i, uint y) { a[i] = a[i + 1] ^ y; }", ") ^ y;\n", TestName = "another element")]
  [TestCase("public static void F(uint[][] a, int i, uint y) { a[i][a.Length - i] += y; }", " += y;\n", TestName = "an element of an array in an array")]
  [TestCase("public static uint F(Cell c, uint y) { c.V = c.V * y; return c.V; }", "  ply_nonnull(c)->v *= y;\n", TestName = "a field")]
  [TestCase("public static uint F(Cell c, Cell d, uint y) { c.V = d.V * y; return c.V; }", "ply_nonnull(c)->v = ply_nonnull(d)->v * y;\n", TestName = "a field of another object")]
  [TestCase("public static uint F(Cell c, uint y) { c.V = (uint)c.W + y; return c.V; }", "->v = ", TestName = "another field")]
  [TestCase("public static uint F(Cell c, uint y) { c.Data[1] |= y; return c.Data[0]; }", ", 1) |= y;\n", TestName = "an element of a field")]
  [TestCase("public static uint F(uint y) { var p = new Pair(); p.X += y; return p.X; }", "  p.x += y;\n", TestName = "a field of a struct")]
  [TestCase("static uint _g = 3; public static uint F(uint y) { _g = _g + y; return _g; }", "  ply_g_g += y;\n", TestName = "a global")]
  [TestCase("static uint[] _t = new uint[4]; public static uint F(int i, uint y) { _t[i] ^= y; return _t[0]; }", "  ply_at(ply_g_t, i) ^= y;\n", TestName = "an element of a global")]
  [TestCase("public static uint F(uint y) { uint x = 1; Add(ref x, y); return x; } static void Add(ref uint x, uint y) { x += y; if (y > 9) Add(ref x, y - 9); }", "  x += y;\n", TestName = "a reference")]
  [TestCase("public static uint F(uint y) { uint x = 1; System.Action g = () => { x += y; }; g(); return x; }", "  (*x) += *ply_cell_y;\n", TestName = "a variable a closure shares")]
  [TestCase("static int _g = 1; public static uint F(uint[] a, uint y) { a[_g] = a[_g] ^ y; return a[0]; }", "  ply_at(a, ply_g_g) ^= y;\n", TestName = "an element at a global")]
  [TestCase("public static uint F(uint[] a, int i, uint y) { a[~i] = a[~i] ^ y; return a[0]; }", "  ply_at(a, ~i) ^= y;\n", TestName = "an element at a complement")]
  [TestCase("public static uint F(uint[] a, int[] i, uint y) { a[i[0]] = a[i[0]] ^ y; return a[0]; }", "  ply_at(a, ply_at(i, 0)) ^= y;\n", TestName = "an element at an element")]
  [TestCase("public static uint F(System.Collections.Generic.List<uint> l, int i, uint y) { l[i] = l[i] ^ y; return l[0]; }", "  ply_at(l, i) ^= y;\n", TestName = "an element of a list")]
  [TestCase("public static uint F(System.Collections.Generic.List<uint> l, uint y) { l[l.Count - 1] = l[l.Count - 1] ^ y; return l[0]; }", ") ^= y;\n", TestName = "the last element of a list")]
  [TestCase("public static uint F(System.Collections.Generic.List<uint> l, uint[] a, uint y) { a[l.Count] = a[l.Count] ^ y; return a[0]; }", ") ^= y;\n", TestName = "an element at the length of a list")]
  [TestCase("public static uint F(uint[] a, int i, uint y) { a[i] = a[-i] ^ y; return a[~i]; }", "  ply_at(a, i) = ", TestName = "an element at the negated index")]
  [TestCase("public static uint F(uint[] a, int i, uint y) { a[-i] = a[~i] ^ y; return a[i]; }", ") = ply_at(a, ~i) ^ y;\n", TestName = "an element at another operator")]
  [TestCase("public static uint F(uint[] a, int i, uint y) { a[i & 3] = a[i | 3] ^ y; return a[i]; }", "  ply_at(a, i & 3) = ply_at(a, i | 3) ^ y;\n", TestName = "an element at another operation")]
  [TestCase("public static uint F(uint y) { uint x = 9; while ((x = x >> 1) > y) y += 3; return x + y; }", "while ((x >>= 1) > y) {", TestName = "an assignment used as a value")]
  [TestCase("public static uint F(uint y) { uint r = 0; for (uint x = 900; x > 0; x = x >> 2) r = r ^ x ^ y; return r; }", "x >>= 2) {", TestName = "the step of a loop")]
  public void APlace(string members, string expected) => Assert.That(Emitted(members), Does.Contain(expected));

  [TestCase("s = s + \"a\";", "  s += \"a\";\n", TestName = "a constant")]
  [TestCase("s = s + t;", "  s += t;\n", TestName = "a text")]
  [TestCase("s = s + t + \"b\";", "  s += t + \"b\";\n", TestName = "two texts")]
  [TestCase("s = s + \"a\" + t + \"b\";", "  s += \"a\" + t + \"b\";\n", TestName = "three texts")]
  [TestCase("s = s + s;", "  s += s;\n", TestName = "the text itself")]
  [TestCase("s = t + s;", "  s = t + s;\n", TestName = "a text in front")]
  public void AText(string statement, string expected)
    => Assert.That(Emitted($"public static string F(int n) {{ string s = n.ToString(); string t = (n * 3).ToString(); {statement} return s + t; }}"), Does.Contain(expected));

  [Test]
  public void AnElementAtOneOfATable() {
    var table = new IrModuleConst("T", IrType.Array(IrType.I32), [2, 0, 1]);
    var (a, i) = (L("a", IrType.Array(IrType.U32)), L("i", IrType.I32));
    var element = new IrArrayLoad(R(a), new IrArrayLoad(new IrConstRef(table), R(i)));
    var module = new IrModule("M", [Function("f", IrType.Void, [a, i], new IrStore(element.Array, element.Index, Bin(IrBinaryOp.Or, element, U(4))))]) { Constants = [table] };
    Assert.That(Emitted(module), Does.Match(@"  ply_at\(a, ply_at\(\w+, i\)\) \|= 4u;\n"));
  }

  [Test]
  public void ATextThatMayBeNull_StaysAnAssignment()
    => Assert.That(Emitted(JavaScriptFrontend.Import("m.js", "/** @param {string|null} s @returns {string} */ export function f(s) { if (s === null) s = 'x'; s = s + 'a'; return s; }").Module!), Does.Contain("  s = ").And.Not.Contain("s += "));

  [Test, Category("Slow")]
  public void ATextThatIsNull_ReadsAsTheEmptyOne() {
    var (text, more) = (L("s", IrType.String), L("n", IrType.Bool));
    var module = new IrModule("M", [Function("f", IrType.I32, [more], new IrDeclare(text, new IrNull(IrType.String)), new IrIf(R(more), Block(new IrAssign(text, new IrStrConst("b"))), null),
      new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [R(text), new IrStrConst("a")])), new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(text)])))]);
    Assert.That(Emitted(module), Does.Contain("  s = s.value_or(\"\") + \"a\";\n"));
    var header = CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Path;
    Assert.That(CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, $"#include \"{header}\"\n#include <iostream>\nint main() {{ std::cout << m::f(false) << m::f(true); }}\n"), Is.EqualTo("12"));
  }

  [Test]
  public void AnOldValueTheRightSideChanges_IsReadInFront() => Assert.Multiple(() => {
    const string next = " static uint _g = 1; static uint Next() { _g = _g * 3; return _g; }";
    Assert.That(Emitted("public static uint F() { _g = _g ^ Next(); return _g; }" + next), Does.Match(@"held_\d+ = ply_g_g;\n  ply_g_g = held_\d+ \^ next\(\);"));
    Assert.That(Emitted("public static uint F() { _g = Next() ^ _g; return _g; }" + next), Does.Match(@"held_\d+ = next\(\);\n  ply_g_g \^= held_\d+;"));
    Assert.That(Emitted("public static uint F(uint x) { x = x ^ Next(); return x; }" + next), Does.Contain("  x ^= next();\n"), "a variable of the function");
    Assert.That(Emitted("public static uint F(uint[] a) { int i = 0; a[i++] = a[i++] ^ 5; return a[0]; }"), Does.Not.Contain("^="), "two different elements");
  });

  [Test]
  public void AVolatileElement_IsReadAndWritten() {
    var view = L("p", IrType.Span(IrType.U32).Volatile());
    var module = new IrModule("M", [Function("f", IrType.Void, [view], new IrStore(R(view), I(0), Bin(IrBinaryOp.Or, new IrArrayLoad(R(view), I(0)), U(4))))]);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20)[1].Content, Does.Not.Contain("|="));
  }

  [Test]
  public void AnInteger_OfAnySizeOrAnEnum_StaysAnAssignment() => Assert.Multiple(() => {
    Assert.That(Given(IrType.BigInt, (x, y) => Bin(IrBinaryOp.Multiply, x, y)), Does.Not.Contain("*="));
    Assert.That(Emitted(ImportCSharp("public enum E { A, B, C } public static class C { public static E F(E e) { e = e | E.B; return e; } }")), Does.Not.Contain("|="));
  });

  /// <summary>Every kind of place and of number, at the ends of their ranges, with right sides that write, throw and read the place.</summary>
  private const string Program = """
    using System;
    using System.Collections.Generic;
    public class Cell { public uint V; public int W; public Cell Next; public int[] Data = new int[] { 1, int.MaxValue, int.MinValue }; }
    public struct Pair { public long X; public byte B; }
    public static class C {
      static int _g;
      static int Next() { _g = _g * 7 + 3; return _g; }
      static int Throws(int n) { if (n > 2) throw new ArgumentException("n"); return n; }
      static void Add(ref int x, int y) { x += y; x ^= x >> 3; x -= int.MinValue; }
      public static int Whole(int n) { int x = int.MaxValue; x += n; x *= n; x -= 77; x ^= n; x &= -9; x |= 64; x <<= 3; x >>= 2; x += int.MinValue; x = n + x; return x; }
      public static int Wide(int n) { long x = long.MaxValue; x += n; x *= n; x -= 77; x ^= n; x &= -9; x <<= 5; x >>= 2; ulong y = 5; y += (ulong)n; y ^= (uint)n; y -= 9; y *= (ulong)x; y >>= 7; x ^= (long)y; return (int)(x ^ (x >> 32)); }
      public static int Narrow(int n) { byte b = 250; sbyte s = -128; ushort u = 65535; short h = short.MinValue; b += (byte)n; s -= (sbyte)n; u *= u; h ^= (short)(n * 999); u += b; b >>= 1; u >>= 3; u <<= 5; b &= 252; ++s; --h; h += s; b *= b; u -= 60000; return b + s * 3 + u * 5 + h * 7; }
      public static int Floats(int n) { double d = n; d += 0.5; d *= 3; d -= n; d /= 4; float f = n; f += 0.1f; f *= f; f /= 3; ++d; --f; return (int)(d * 1000) + (int)(f * 1000); }
      public static int Places(int n) { var c = new Cell(); c.Next = new Cell(); c.V += (uint)n; c.V *= 0x9E3779B9; c.Next.V ^= c.V; c.Next.Data[n & 1] += c.Data[1]; c.Data[2] -= n; Pair p = new Pair(); p.X += long.MaxValue; p.X += n; p.B -= 3; _g = n; _g += _g; Add(ref _g, n); Add(ref c.Data[0], _g); var l = new List<int> { 1, 2, n }; l[l.Count - 1] ^= 5; l[n & 1] += l[2]; return (int)(c.V ^ c.Next.V) + c.Next.Data[0] + c.Next.Data[1] + c.Data[0] + c.Data[2] + (int)p.X + p.B + _g + l[0] * 3 + l[1] * 5 + l[2]; }
      public static int Order(int n) { _g = n; _g = _g + Next(); _g = Next() ^ _g; int x = n; x = x * 3 + (x = 5); x = x ^ (x + n); int i = 0; var a = new int[] { 3, 5, 7, 9 }; a[i++] = a[i++] ^ 6; a[i] ^= a[i++]; a[i] += a[i]; return _g + x * 3 + i + a[0] * 5 + a[1] * 7 + a[2] * 11 + a[3] * 13; }
      public static int Texts(int n) { string s = ""; string t = "ab"; for (int i = 0; i < n + 3; ++i) { s += t; s = s + "c" + t; t += "\"d"; } s += s; s = t + s; int r = 0; foreach (char c in s) r = r * 31 + c; return r; }
      public static int Traps(int n) { int x = 1; var a = new int[] { 4 }; Cell none = n > 3 ? new Cell() : null; try { a[0] += Throws(n); a[n] += 3; none.V += 2; } catch (ArgumentException) { return a[0]; } catch (IndexOutOfRangeException) { return a[0] * 10; } return x; }
      public static int Values(int n) { int x = 900 + n; int r = 0; while ((x = x >> 1) > 3) r += x; uint y = 7; for (; y < 5000; y = y * 3) r ^= (int)y; Func<int> f = () => { r += 5; return r; }; r = r + f(); return r + f(); }
    }
    """;

  [Test, Category("Slow")]
  public void TheProgram_GivesWhatTheInterpreterGives([Values("cpp/cpp17", "cpp/cpp20", "cpp/cpp23")] string name) {
    var profile = AllProfiles.Single(one => one.Name == name);
    var module = ImportCSharp(Program);
    int[] numbers = [0, 1, 2, 5, -1, -7, 123456789, int.MaxValue];
    List<string> functions = ["Whole", "Wide", "Narrow", "Floats", "Places", "Order", "Values"];
    var calls = functions.SelectMany(function => (function is "Floats" ? numbers.Where(number => Math.Abs((long)number) < 1000) : numbers).Select(number => (function, number)))
      .Concat(new[] { 0, 1, 4 }.Select(number => (function: "Texts", number))).Concat(new[] { 0, 1, 2, 3 }.Select(number => (function: "Traps", number))).ToList();
    var expected = string.Concat(calls.Select(call => $"{call.function} {Outcome(module, call.function, call.number)}\n"));
    var legal = Legalize(module, profile);
    var header = CppEmitter.Emit(legal, profile).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Path;
    var driver = $"#include \"{header}\"\n#include <iostream>\n#include <exception>\nint main() {{\n"
      + string.Concat(calls.Select(call => $"  std::cout << \"{call.function} \"; try {{ std::cout << c::{call.function.ToLowerInvariant()}({call.number}) << '\\n'; }} catch (const std::exception&) {{ std::cout << \"trap\\n\"; }}\n")) + "}\n";
    Assert.That(CompileAndRun(legal, profile, driver, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]), Is.EqualTo(expected));
  }

  private static string Outcome(IrModule module, string function, int number) {
    try {
      return Eval(module, function, number)!.ToString()!;
    } catch (Exception) {
      return "trap";
    }
  }

  [Test]
  public void ARoundOfACipherInJavaScript()
    => Assert.That(Emitted(JavaScriptFrontend.Import("m.js", "/** @param {number} k @returns {number} */ export function f(k) { const s = [1, 2, 3]; s[1] = (s[1] + 7) >>> 0; s[2] = (s[2] + (k >>> 0)) >>> 0; return s[1] ^ s[2]; }").Module!),
      Does.Contain("  ply_at(s, 1) += 7u;\n").And.Contain("  ply_at(s, 2) += static_cast<std::uint32_t>(ply_to_int32(k));\n"));

}
