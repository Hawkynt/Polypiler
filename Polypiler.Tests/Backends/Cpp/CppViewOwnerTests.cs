using System;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The arrays views are made of (#3870): what nothing else keeps stands in a variable beside the view, a table is a
/// static one, and a returned view of an array of the function is refused.
/// </summary>
[TestFixture]
public sealed class CppViewOwnerTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _view = IrType.ReadOnlySpan(IrType.U8);

  private const string Helpers = "static byte[] Make(int n) { var r = new byte[n]; r[0] = 1; return r; } static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; } sealed class Box { public byte[] Buf = new byte[] { 1, 2 }; } ";

  private static IrModule Import(string members) => ImportCSharp("using System; using System.Collections.Generic; public static class C { " + Helpers + members + " }");

  private static string Emitted(string members)
    => CppEmitter.Emit(Legalize(Import(members), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string[] Refusals(IrModule module) => [.. CppEmitter.Check(module, CppProfile.Cpp20).Select(problem => problem.Message)];

  private static IrModule One(IrType result, IrLocal[] parameters, params IrStmt[] body) => new("M", [Function("F", result, parameters, body)]);

  private static IrIntrinsic View(IrExpr array) => new(IrIntrinsicOp.ViewOf, _view, [array]);

  [TestCase("public static int F(int n) { Span<byte> p = new byte[n]; p[0] = 2; return Sum(p); }", "std::vector<std::uint8_t> p_array = ply_new_array<std::uint8_t>(n);", TestName = "a new array")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = Make(n); return Sum(p); }", "p_array = make(n);", TestName = "what a call returns")]
  [TestCase("public static int F(int n) { var p = Make(n).AsSpan(1); return Sum(p); }", "p = ply_view_of<std::span<std::uint8_t>>(p_array, 1);", TestName = "a part of it")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = new byte[] { (byte)n, 2 }; return Sum(p); }", "p_array = {static_cast<std::uint8_t>(n), 2u};", TestName = "elements")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = default; if (n > 1) { var a = Make(n); p = a; } return Sum(p); }", "p_array = a;", TestName = "a variable of an inner block")]
  [TestCase("public static int F(int n) { var a = Make(n); Span<byte> p = a; a = Make(3); return Sum(p) + a[0]; }", "p_array = a;", TestName = "a variable written later")]
  [TestCase("public static int F(byte[] a) { Span<byte> p = a; a = Make(3); return Sum(p) + a[0]; }", "p_array = a;", TestName = "a parameter written later")]
  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; b.Buf = Make(n); return Sum(p) + Sum(b.Buf); }", "p_array = ", TestName = "a field written later")]
  [TestCase("public static int F(int n) { var a = new[] { Make(n), Make(2) }; Span<byte> p = a[0]; a[0] = Make(4); return Sum(p) + Sum(a[0]); }", "p_array = ", TestName = "an element written later")]
  [TestCase("public static int F(int n) { var a = new List<byte[]> { Make(n) }; Span<byte> p = a[0]; a.Clear(); return Sum(p) + a.Count; }", "p_array = ", TestName = "an element of a list cleared later")]
  [TestCase("public static int F(int n) { Span<byte> p = Make(n); var q = p.Slice(1); p = Make(3); return Sum(q) + Sum(p); }", "q_array = p_array;", TestName = "a view of a view given another array")]
  [TestCase("public static int F(int n) { Memory<byte> p = Make(n); return Sum(p.Span); }", "p_array = make(n);", TestName = "a memory")]
  [TestCase("public static int F(int n) { Span<byte> p = n < 9 ? stackalloc byte[n] : new byte[n]; return p.Length; }", "p_array = ply_new_array<std::uint8_t>(n);", TestName = "the stack or a new array")]
  [TestCase("public static int F(int n) { Func<int, int> f = k => { Span<byte> p = Make(k); p[0] = 3; return Sum(p) + n; }; return f(n); }", "p_array = make(k);", TestName = "in a closure")]
  [TestCase("public static int F(int n) { var a = Make(n); Span<byte> p = a; Action f = () => { a = Make(3); }; f(); return Sum(p) + Sum(a); }", "p_array = ", TestName = "a variable a closure writes")]
  [TestCase("public static int F(ref byte[] a) { Span<byte> p = a; a = Make(3); return Sum(p) + Sum(a); }", "p_array = ", TestName = "a parameter by reference written later")]
  [TestCase("public static int F(int n) { try { ReadOnlySpan<byte> p = Make(n); return Sum(p); } catch (ArgumentException e) { ReadOnlySpan<byte> q = Make(2); return Sum(q) + e.Message.Length; } }", "q_array = make(2);", TestName = "in a handler")]
  [TestCase("static ReadOnlySpan<byte> Of(ReadOnlySpan<byte> a, int n) => a.Slice(n); public static int F(int n) { ReadOnlySpan<byte> p = Make(n); p = n > 4 ? Of(p, 1) : Of(Make(3), p.Length > 2 ? 1 : 0); return Sum(p); }", "p_array_next", TestName = "a new array beside a use of the view")]
  [TestCase("static ReadOnlySpan<byte> Of(byte[] a, int n) => a.AsSpan(n); public static int F(int n) { ReadOnlySpan<byte> p = Of(Make(n), 1); return Sum(p); }", "p_array = make(n)", TestName = "an array a call makes a view of")]
  [TestCase("public static int F(byte[]? a, int n) { ReadOnlySpan<byte> p = a ?? Make(n); return Sum(p); }", "p_array = ", TestName = "a parameter or a new array")]
  [TestCase("private static Box _box = new Box(); public static int F(int n) { Span<byte> p = _box.Buf; _box = new Box(); return Sum(p) + Sum(_box.Buf) + n; }", "p_array = ", TestName = "a static object written later")]
  public void AnArrayNothingKeeps_StandsBesideItsView(string member, string held) => Assert.That(Emitted(member), Does.Contain(held));

  [TestCase("public static int F(byte[] a) { ReadOnlySpan<byte> p = a; return Sum(p.Slice(1)); }", TestName = "a parameter")]
  [TestCase("public static int F(ReadOnlySpan<byte> a) { var p = a.Slice(1); a = a.Slice(2); return Sum(p) + Sum(a); }", TestName = "a view given by the caller")]
  [TestCase("public static int F(int n) { var a = Make(n); Span<byte> p = a; p[0] = 4; return Sum(a); }", TestName = "a variable")]
  [TestCase("public static int F(int n) { var a = Make(n); a = Make(3); { Span<byte> p = a; p[0] = 4; } return Sum(a); }", TestName = "a variable written before")]
  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; p[0] = 4; return Sum(b.Buf); }", TestName = "a field")]
  [TestCase("public static int F(int n) { var a = new[] { Make(n), Make(2) }; Span<byte> p = a[1]; return Sum(p); }", TestName = "an element")]
  [TestCase("public static int F(int n) { var a = new List<byte[]> { Make(n) }; Span<byte> p = a[0]; a.Add(Make(3)); return Sum(p); }", TestName = "an element of a list that grows")]
  [TestCase("public static int F(int n) { var a = Make(n); var b = Make(2); ReadOnlySpan<byte> p = n > 3 ? a : b; return Sum(p); }", TestName = "either of two variables")]
  [TestCase("public static int F(int n) { var s = 0; var rows = new List<byte[]> { Make(n) }; foreach (var row in rows) { Span<byte> p = row; s += Sum(p); } return s; }", TestName = "the element of a loop")]
  [TestCase("public static int F(int n) { Span<byte> p = stackalloc byte[4]; Span<byte> q = stackalloc byte[4]; for (var i = 0; i < n; ++i) { var t = p; p[0]++; } return Sum(p) + Sum(q); }", TestName = "the stack")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = default; return p.Length + n; }", TestName = "no element")]
  [TestCase("public static int F(int n) => Sum(Make(n));", TestName = "an argument")]
  [TestCase("static IEnumerable<byte[]> Rows(int n) { for (var i = 1; i < n; ++i) yield return Make(i); } public static int F(int n) { var s = 0; foreach (var row in Rows(n)) { ReadOnlySpan<byte> p = row; s += Sum(p); } return s; }", TestName = "the element of a sequence")]
  [TestCase("public static int F(ref byte[] a) { Span<byte> p = a; p[0] = 3; return Sum(a); }", TestName = "a parameter by reference")]
  [TestCase("private static readonly byte[] _t = Make(5); public static int F(int n) { ReadOnlySpan<byte> p = _t; return Sum(p) + n; }", TestName = "a static array")]
  [TestCase("public static int F(byte[]? a) { if (a == null) return 0; Span<byte> p = a!; p[0] = 2; return Sum(p); }", TestName = "an array that may be null")]
  [TestCase("private static readonly byte[] _t = { 1, 2, 3 }; public static int F(int n) { ReadOnlySpan<byte> p = _t; return p[n] + _t[0]; }", TestName = "a static table")]
  [TestCase("private static Box _box = new Box(); public static int F(int n) { Span<byte> p = _box.Buf; p[0] = 3; return Sum(p) + n; }", TestName = "a static object")]
  [TestCase("class Old { } sealed class Young : Old { public byte[] Buf = new byte[] { 1, 2 }; } static int G(Old o) { Span<byte> p = ((Young)o).Buf; p[0] = 3; return Sum(p); } public static int F(int n) => G(new Young()) + n;", TestName = "a field of an object of a derived class")]
  [TestCase("sealed class Res : IDisposable { public byte[] Buf = new byte[] { 1, 2 }; public void Dispose() { this.Buf[0] = 0; } } public static int F(int n) { using (var r = new Res()) { Span<byte> p = r.Buf; p[0] = 3; return Sum(p) + n; } }", TestName = "a field of a resource")]
  public void AnArrayThatIsKept_GetsNoVariable(string member) => Assert.That(Emitted(member), Does.Not.Contain("_array ").And.Not.Contain("_array)"));

  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = new byte[] { 1, 2, 3 }; return p[n]; }", "static constexpr std::array<std::uint8_t, 3> p_table = {1u, 2u, 3u};", TestName = "declared")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = n > 1 ? new byte[] { 1, 2 } : new byte[] { 3, 4 }; return p[n & 1]; }", "static constexpr std::array<std::uint8_t, 2> p_table2 = {3u, 4u};", TestName = "chosen")]
  [TestCase("public static int F(int n) { ReadOnlySpan<byte> p = default; if (n > 1) p = new byte[] { 1, 2 }; return p.Length; }", "static constexpr std::array<std::uint8_t, 2> p_table = {1u, 2u};", TestName = "assigned")]
  [TestCase("static ReadOnlySpan<byte> T(int n) { if (n > 1) return new byte[] { 1, 2 }; return new byte[] { 3 }; } public static int F(int n) => Sum(T(n));", "static constexpr std::array<std::uint8_t, 1> result_table2 = {3u};", TestName = "returned")]
  public void ATableThatIsOnlyRead_IsAStaticOne(string member, string table) => Assert.That(Emitted(member), Does.Contain(table).And.Not.Contain("_array "));

  [TestCase("public static ReadOnlySpan<byte> F(int n) => new byte[n];", TestName = "a new array")]
  [TestCase("public static ReadOnlySpan<byte> F(int n) { var r = new byte[n]; return r.AsSpan(1); }", TestName = "a part of a variable")]
  [TestCase("public static ReadOnlySpan<byte> F(byte[] a) { a = a.AsSpan(1).ToArray(); return a; }", TestName = "a parameter given a new array")]
  [TestCase("public static ReadOnlySpan<byte> F(int n) => Make(n);", TestName = "what a call makes")]
  [TestCase("public static ReadOnlySpan<byte> F(int n) { ReadOnlySpan<byte> r = default; if (n > 1) r = new byte[n]; return r; }", TestName = "a view of a new array")]
  [TestCase("static ReadOnlySpan<byte> S(ReadOnlySpan<byte> x) => x.Slice(1); public static ReadOnlySpan<byte> F(int n) => S(new byte[n]);", TestName = "a view a call returns")]
  [TestCase("static byte[] M(byte[] a, int n) => n > 3 ? a : new byte[n]; public static ReadOnlySpan<byte> F(byte[] a, int n) => M(a, n);", TestName = "what a call may make")]
  [TestCase("static byte[] M(byte[] a) => a; public static ReadOnlySpan<byte> F(int n) => M(new byte[n]);", TestName = "an array a call gives back")]
  [TestCase("public static ReadOnlySpan<byte> F(int n) { var b = new Box(); return b.Buf; }", TestName = "a field of a new object")]
  public void AReturnedViewOfAnArrayOfTheFunction_IsRefused(string member)
    => Assert.That(Refusals(Legalize(Import(member), CppProfile.Cpp20)), Has.One.Contain("'a returned view of an array made in the function'"));

  [TestCase("public static ReadOnlySpan<byte> F(byte[] a, int n) => a.AsSpan(n);", TestName = "a parameter")]
  [TestCase("public static ReadOnlySpan<byte> F(byte[] a, int n) { var b = a; return b.AsSpan(n); }", TestName = "a second name of a parameter")]
  [TestCase("public static ReadOnlySpan<byte> F(byte[][] a, int n) => n < 2 ? a[n] : default;", TestName = "an element or nothing")]
  [TestCase("public static ReadOnlySpan<byte> F(ReadOnlySpan<byte> a, int n) { while (n-- > 0) a = a.Slice(1); return a; }", TestName = "a view given by the caller")]
  [TestCase("static byte[] M(byte[] a, byte[] b, int n) => n > 3 ? a : n > 1 ? M(b, a, n - 1) : b; public static ReadOnlySpan<byte> F(byte[] a, byte[] b, int n) => M(a, b, n);", TestName = "what a call gives back")]
  [TestCase("public static ReadOnlySpan<byte> F(List<byte[]> a, int n) => a[n];", TestName = "an element of a list")]
  [TestCase("public static ReadOnlySpan<byte> F(byte[]? a) => a!;", TestName = "an array that may be null")]
  [TestCase("public static ReadOnlySpan<byte> F(byte[] a, byte[] b, int n) { var c = n > 1 ? a : b; return c; }", TestName = "either of two parameters")]
  [TestCase("private static readonly byte[] _t = Make(5); public static ReadOnlySpan<byte> F(int n) => _t.AsSpan(n);", TestName = "a static array")]
  [TestCase("private static readonly byte[] _t = { 1, 2, 3 }; public static ReadOnlySpan<byte> F(int n) => _t.AsSpan(n);", TestName = "a static table")]
  [TestCase("class Old { } sealed class Young : Old { public byte[] Buf = new byte[] { 1, 2 }; } static ReadOnlySpan<byte> G(Old o) => ((Young)o).Buf; public static int F(int n) => Sum(G(new Young())) + n;", TestName = "a field of an object of a derived class")]
  [TestCase("public static ReadOnlySpan<byte> F(ref byte[] a, int n) => a.AsSpan(n);", TestName = "a parameter by reference")]
  public void AReturnedViewOfWhatTheCallerHas_IsWritten(string member) => Assert.That(Refusals(Legalize(Import(member), CppProfile.Cpp20)), Is.Empty);

  [Test]
  public void AViewOfAnArrayOrNone_IsChosenItself()
    => Assert.That(Emitted("public static ReadOnlySpan<byte> F(byte[][] a, int n) => n < 2 ? a[n] : default;"), Does.Not.Contain(": std::vector"));

  [Test]
  public void AReturnedViewOfAField_IsWritten()
    => Assert.That(Refusals(Legalize(ImportCSharp("using System; public sealed class C { private readonly byte[] _a = new byte[4]; private byte[]? _late; private byte[] Late() { if (this._late == null) this._late = new byte[3]; return this._late!; } private byte[] Plane(int n) => n > 1 ? this._a : this.Late(); public Span<byte> Row(int n) => this.Plane(n).AsSpan(1); }"), CppProfile.Cpp20)), Is.Empty);

  [Test]
  public void AViewAssignedInsideAnExpression_HoldsItsArrayThere() {
    var (n, p) = (L("n", IrType.I32), L("p", _view));
    var bound = new IrBind(p, View(new IrNewArray(_bytes, R(n))));
    var module = One(IrType.I32, [n], new IrDeclare(p, null), new IrReturn(Bin(IrBinaryOp.Add, new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [bound]), new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(p)]))));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"m.hpp\"\n#include <iostream>\nint main() { std::cout << m::f(4); }\n"), Is.EqualTo("8"));
  }

  [Test]
  public void AViewAssignedInsideAnExpression_TakesOverNoOther() {
    var (n, p, q) = (L("n", IrType.I32), L("p", _view), L("q", _view));
    var module = One(IrType.I32, [n], new IrDeclare(p, null), new IrDeclare(q, View(new IrNewArray(_bytes, R(n)))),
      new IrExprStmt(new IrBind(p, R(q))), new IrAssign(q, View(new IrNewArray(_bytes, I(1)))), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(p)])));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Refusals(module), Has.One.Contain("'a view assigned inside an expression'"));
  }

  private static IrIntrinsic Length(IrExpr view) => new(IrIntrinsicOp.ViewLength, IrType.I32, [view]);

  private static string Run(IrModule module, int n, params IrLocal[] inner) {
    module = module with { Functions = [.. module.Functions.Select(function => function with { Locals = [.. function.Locals, .. inner] })] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, $"#include \"m.hpp\"\n#include <iostream>\nint main() {{ std::cout << m::f({n}); }}\n");
  }

  [Test]
  public void AViewInTheBlockOfAValue_HoldsItsArrayThere() {
    var (n, p) = (L("n", IrType.I32), L("p", _view));
    var inner = new IrBlockValue(Block(new IrDeclare(p, View(new IrNewArray(_bytes, R(n))))), Length(R(p)));
    Assert.That(Run(One(IrType.I32, [n], new IrReturn(Bin(IrBinaryOp.Add, inner, I(1)))), 4, p), Is.EqualTo("5"));
  }

  [TestCase(1, "3"), TestCase(6, "6")]
  public void AViewThatIsTheValueOfABlock_HoldsItsArray(int n, string length) {
    var (count, p, k) = (L("n", IrType.I32), L("p", _view), L("k", IrType.I32));
    var made = new IrBlockValue(Block(new IrDeclare(k, R(count)), new IrIf(Bin(IrBinaryOp.Less, R(k), I(3)), Block(new IrAssign(k, I(3))), null)), View(new IrNewArray(_bytes, R(k))));
    Assert.That(Run(One(IrType.I32, [count], new IrDeclare(p, made), new IrReturn(Length(R(p)))), n, k), Is.EqualTo(length));
  }

  [TestCase(1, "4"), TestCase(6, "12")]
  public void AChoiceAssignedInsideAnExpression_HoldsTheArrayOfItsSide(int n, string length) {
    var (count, p) = (L("n", IrType.I32), L("p", _view));
    var bound = new IrBind(p, new IrConditional(Bin(IrBinaryOp.Less, R(count), I(3)), View(new IrNewArray(_bytes, I(2))), View(new IrNewArray(_bytes, R(count)))));
    Assert.That(Run(One(IrType.I32, [count], new IrDeclare(p, null), new IrReturn(Bin(IrBinaryOp.Add, Length(bound), Length(R(p))))), n), Is.EqualTo(length));
  }

  [Test]
  public void AViewOfAViewAssignedInTheSameExpression_IsHeldByBoth() {
    var (n, p, q) = (L("n", IrType.I32), L("p", _view), L("q", _view));
    var module = One(IrType.I32, [n], new IrDeclare(p, null), new IrDeclare(q, new IrBind(p, View(new IrNewArray(_bytes, R(n))))), new IrAssign(p, View(new IrNewArray(_bytes, I(1)))), new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Length(R(q)), I(10)), Length(R(p)))));
    Assert.That(Run(module, 4), Is.EqualTo("41"));
  }

  [Test]
  public void AViewACallMakesOfTwoNewArrays_IsRefused()
    => Assert.That(Refusals(Legalize(Import("static ReadOnlySpan<byte> Either(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, int n) => n > 1 ? x : y; public static int F(int n) { var p = Either(Make(n), Make(3), n); return Sum(p); }"), CppProfile.Cpp20)),
      Has.One.Contain("'a view a call makes of several arrays'"));

  [Test]
  public void AModuleWithoutAViewToHold_IsTheSameOne() {
    var module = Import("public static int F(byte[] a, int n) { Span<byte> p = a; while (n > 0) { p[0] += (byte)n; --n; } Func<int, int> next = k => k + 1; return Sum(p) + next(n); }");
    Assert.That(CppViewOwners.Hold(module, (_, construct) => Assert.Fail(construct)), Is.SameAs(module));
  }

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Owners {
      private sealed class Box { public byte[] Buf = new byte[] { 1, 2, 3, 4 }; public byte[][] Many = new byte[][] { new byte[] { 5, 6 }, new byte[] { 7, 8 } }; public void Renew() { Buf = new byte[] { 9, 9, 9, 9 }; } public ReadOnlySpan<byte> Tail(int n) => Buf.AsSpan(n); }
      private static readonly byte[] Table = { 3, 1, 4, 1, 5 };
      private static int Calls;
      public static void Reset() { Calls = 0; }
      private static byte[] Make(int n) { ++Calls; var r = new byte[n]; for (var i = 0; i < n; ++i) r[i] = (byte)(i + n + Calls % 3); return r; }
      private static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; }
      private static int Sum2(ReadOnlySpan<byte> x, int k) => Sum(x) * 7 + k;
      private static int Sum3(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) => Sum(x) * 7 + Sum(y);
      private static Span<byte> Skip(Span<byte> x, int n) => x.Slice(n);
      private static ReadOnlySpan<byte> Pick(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, int n) => n % 2 == 0 ? x : y;
      private static ReadOnlySpan<byte> OfArray(byte[] x, int n) => x.AsSpan(n);
      private static int Eat(ReadOnlySpan<byte> x) { var s = 0; while (x.Length > 1) { s = s * 5 + x[0]; x = x.Slice(1); } return s; }
      private static int EatFresh(ReadOnlySpan<byte> x, int n) { var s = 0; for (var i = 0; i < 4; ++i) { s = s * 5 + Sum(x); x = Make(n + i); } return s; }
      public static int Field(int n) { var b = new Box(); Span<byte> p = b.Buf; p[1] = (byte)n; b.Buf = new byte[] { 8, 8, 8 }; p[2] = 5; return Sum(p) + Sum(b.Buf); }
      public static int FieldSeen(int n) { var b = new Box(); Span<byte> p = b.Buf; p[1] = (byte)n; return Sum(p) * 2 + Sum(b.Buf); }
      public static int FieldTail(int n) { var b = new Box(); var p = b.Tail(n % 4); return Sum(p); }
      public static int Jagged(int n) { var rows = new byte[3][]; for (var i = 0; i < 3; ++i) rows[i] = Make(n + i); Span<byte> p = rows[1]; p[0] = 77; rows[1] = Make(2); return Sum(p) + Sum(rows[1]) + Sum(rows[0]); }
      public static int JaggedSeen(int n) { var rows = new byte[3][]; for (var i = 0; i < 3; ++i) rows[i] = Make(n + i); var s = 0; for (var i = 0; i < 3; ++i) { Span<byte> p = rows[i]; p[0] = 77; s = s * 3 + Sum(p); } return s + rows[2][0]; }
      public static int Constant(int n) { ReadOnlySpan<byte> p = Table; return Sum(p.Slice(n % 5)); }
      public static int Skipped(int n) { var p = Skip(Make(n + 3), 2); p[0]++; return Sum(p); }
      public static int SkippedArray(int n) { var p = OfArray(Make(n + 3), 2); return Sum(p); }
      public static int Picked(int n) { var a = Make(n); var p = Pick(a, Make(n + 1), n); return Sum(p); }
      public static int SelfRead(int n) { Span<byte> p = Make(n); for (var i = 0; i < 5; ++i) p = Make(n + 9).AsSpan(p[0] % 3); return Sum(p); }
      public static int SelfMade(int n) { Span<byte> p = Make(n + 4); for (var i = 0; i < 3; ++i) p = p.Slice(1).ToArray(); return Sum(p); }
      public static int SelfSkip(int n) { Span<byte> p = Make(n + 9); for (var i = 0; i < 5; ++i) { p = Skip(Make(n + 9), p[1] % 3); p = Skip(p, 1); } return Sum(p); }
      public static int Order(int n) => Sum2(Make(n), Make(n + 1)[0]) + Sum3(Make(n).AsSpan(1), Make(n + 2));
      public static int OrderIf(int n) => n > 8 && Sum2(Make(n), Make(n + 1)[0]) > 30 ? Sum3(Make(n), Make(n + 2)) : 4;
      public static int Eaten(int n) => Eat(Make(n)) + EatFresh(Table, n);
      public static int Listed(int n) { var l = new List<byte[]>(); for (var i = 0; i < 4; ++i) l.Add(Make(n + i)); ReadOnlySpan<byte> p = l[1]; l.RemoveAt(1); l.Add(Make(3)); return Sum(p) + Sum(l[1]); }
      public static int Each(int n) { var l = new List<byte[]> { Make(n), Make(n + 1) }; var s = 0; foreach (var row in l) { Span<byte> p = row; p[1] = 9; s = s * 7 + Sum(p); } return s + l[0][1]; }
      public static int Memories(int n) { Memory<byte> m = Make(n); m.Span[0] = 6; ReadOnlyMemory<byte> r = m.Slice(1); m = Make(n + 1); return Sum(r.Span) + Sum(m.Span); }
      public static int Nested(int n) { Span<byte> p = n > 9 ? n > 20 ? Make(3) : Table.AsSpan(1).ToArray() : stackalloc byte[4]; p[0]++; return Sum(p); }
      public static int StackSwap(int n) { Span<byte> a = stackalloc byte[4]; Span<byte> b = stackalloc byte[4]; Span<byte> t = stackalloc byte[1]; for (var i = 1; i < n; ++i) { if (i == 3) b = new byte[4]; for (var j = 0; j < 4; ++j) b[j] = (byte)(a[j] * 3 + i + j); t = a; a = b; b = t; } return Sum(a) + Sum(b); }
      public static int Tried(int n) { Span<byte> p = new byte[1]; try { p = Make(n); if (n > 9) throw new InvalidOperationException("x"); } catch (InvalidOperationException) { p[0]++; } finally { p[1]++; } return Sum(p); }
      public static int Switched(int n) { ReadOnlySpan<byte> p; switch (n % 3) { case 0: p = Make(4); break; case 1: { var a = new byte[] { 1, 2, (byte)n }; p = a.AsSpan(1); break; } default: p = Table; break; } return Sum(p); }
      public static int Words(int n) { Span<int> w = new int[] { n, 2, 3 }; Span<int> q = w.Slice(1); w = new int[n]; w[0] = 4; return q[0] * 100 + q[1] * 10 + w[0]; }
      public static int Closed(int n) { var a = Make(n); Func<int> renew = () => { a = Make(n + 1); return a[0]; }; Span<byte> p = a; var s = renew(); return Sum(p) + s + Sum(a); }
      public static int Loops(int n) { ReadOnlySpan<byte> p = Table; var s = 0; do { s += Sum(p); var a = Make(n); p = a.AsSpan(1); } while ((s & 7) != 0 && s < 1 << 20); return s + Sum(p); }
      public static int Given(int n) { var a = Make(n); a[0] = 3; Span<byte> p = a; Span<byte> q = p.Slice(1); q[0] = 200; return Sum(a); }
      public static int Plain(int n) { Span<byte> p = new byte[n]; p[0] = 7; return Sum(p) + p.Length; }
      public static int Made(int n) { ReadOnlySpan<byte> p = Make(n); return Sum(p); }
      public static int Chosen(int n) { var other = new byte[] { 1, 2, 3 }; ReadOnlySpan<byte> p = n > 5 ? other : Make(n); return Sum(p); }
      public static int Assigned(int n) { Span<byte> p = new byte[2]; p[1] = 3; var s = 0; for (var i = 1; i < n; ++i) { s += Sum(p); p = new byte[i]; p[0] = (byte)i; } return s + Sum(p); }
      public static int Rows(int n) { Span<byte> prev = new byte[4]; for (var i = 1; i < n; ++i) { Span<byte> cur = new byte[4]; for (var j = 0; j < 4; ++j) cur[j] = (byte)(prev[j] * 3 + i + j); prev = cur; } return Sum(prev); }
      public static int Swapped(int n) { Span<byte> a = new byte[4]; Span<byte> b = new byte[4]; for (var i = 1; i < n; ++i) { for (var j = 0; j < 4; ++j) b[j] = (byte)(a[j] * 3 + i + j); var t = a; a = b; b = t; } return Sum(a) + Sum(b); }
      public static int Kept(int n) { Span<byte> p = Make(n); var q = p.Slice(1); p = Make(n + 1); return Sum(q) + Sum(p); }
      public static int Replaced(int n) { var a = Make(n); Span<byte> p = a; a = Make(n + 3); return Sum(p) + Sum(a); }
      public static int ReplacedInLoop(int n) { var a = Make(4); Span<byte> p = a; for (var i = 0; i < n; ++i) { a = Make(4); p[1] += a[1]; } return Sum(p); }
      public static int FromBlock(int n) { ReadOnlySpan<byte> p = default; if (n > 0) { var a = Make(n); p = a; } return Sum(p); }
      public static int Sliced(int n) { var p = Make(n).AsSpan(1); return Sum(p); }
      public static int SlicedArg(int n) => Sum(Make(n).AsSpan(1));
      public static int SliceOfSlice(int n) { ReadOnlySpan<byte> p = Make(n).AsSpan(1).Slice(1); return Sum(p); }
      public static int Literal(int n) { ReadOnlySpan<int> p = new int[] { n, 2, 3 }; return p[0] * p[1] + p[2]; }
      public static int Copied(int n) { ReadOnlySpan<byte> a = Make(n); ReadOnlySpan<byte> p = a.ToArray(); return Sum(p); }
      public static int Stack(int n) { Span<int> p = stackalloc int[n]; p[0] = 7; return p[0] + p.Length; }
      public static int StackAssigned(int n) { Span<int> p = stackalloc int[4]; if (n > 4) p = new int[n]; p[0] = 7; return p[0] + p.Length; }
    }
    """;

  private static readonly int[] _numbers = [2, 5, 8, 11, 14, 29];

  /// <summary>What .NET 10 gives for the functions of the program and <see cref="_numbers"/>.</summary>
  private const string DotNet = """
    Field: 168 195 222 249 276 411
    FieldSeen: 174 255 336 417 498 903
    FieldTail: 13 31 58 4 13 31
    Jagged: 744 20655 577362 16120365 449599068 -910395545
    JaggedSeen: 6495 177690 4886262 134321631 -603711091 -1266586898
    Constant: 44 314 8 71 5 5
    Skipped: 118 4426 149251 4827241 151859248 -1802675130
    SkippedArray: 109 4183 142690 4650094 147076279 1397350067
    Picked: 13 3091 31156 3852934 37067995 -1382405729
    SelfRead: 369045 12355989 398182152 -390591138 -2129076453 -847428679
    SelfMade: 135 4911 162372 5181534 161425185 387209067
    SelfSkip: 132849 4384374 139901826 63513185 225517139 -1974994462
    Order: 335 16589 630284 21892256 722626697 -1487625639
    OrderIf: 4 4 4 18688916 619394369 457630168
    Eaten: 40116 83951 1887756 88006019 -2016798848 -1695937369
    Listed: 248 11285 423164 14614601 480688352 280555941
    Each: 214 8966 319604 10697624 344639378 1272971982
    Memories: 74 3389 124640 4251503 138706070 -1002668859
    Nested: 27 27 27 98 98 66
    StackSwap: 58 3994 7914 13450 17562 11866
    Tried: 14 811 31885 1185889 39193759 -2023540272
    Switched: 314 314 314 314 314 314
    Words: 234 234 234 234 234 234
    Closed: 88 3883 144334 4960105 162620932 1356817571
    Loops: 1048583 1506 80625 1196021 27103775 1657792286
    Given: 209 5752 156544 4256437 115721263 1037640492
    Plain: 23 572 15317 413354 11160275 -308446604
    Made: 13 784 31156 1107157 37067995 -1555744028
    Chosen: 13 784 18 18 18 18
    Assigned: 4 145 7111 280486 9964522 1081431269
    Rows: 58 3040 4986 8144 8186 4896
    Swapped: 58 3994 7914 13450 17562 11866
    Kept: 74 3389 124640 4251503 138706070 -1002668859
    Replaced: 918 35220 1226886 40566636 1296184566 -1613827852
    ReplacedInLoop: 326 488 650 812 974 1784
    FromBlock: 13 784 31156 1107157 37067995 -1555744028
    Sliced: 4 298 11473 398569 13153150 379736870
    SlicedArg: 4 298 11473 398569 13153150 379736870
    SliceOfSlice: 0 109 4183 142690 4650094 1857674113
    Literal: 7 13 19 25 31 61
    Copied: 13 784 31156 1107157 37067995 -1555744028
    Stack: 9 12 15 18 21 36
    StackAssigned: 11 12 15 18 21 36
    """;

  /// <summary>Every function by the interpreter and by C++, whose use of freed storage AddressSanitizer reports.</summary>
  [Test, Category("Slow")]
  public void EveryView_GivesTheValuesOfDotNet([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(Program), profile);
    var (calls, interpreted) = (new StringBuilder(), new StringBuilder());
    foreach (var name in DotNet.ReplaceLineEndings("\n").Split('\n').Select(line => line.Split(':')[0])) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{name}\", owners::{CppNaming.Snake(name)});\n");
      interpreted.Append(name).Append(':');
      foreach (var n in _numbers)
        interpreted.Append(' ').Append(Eval(module, name, n));
      interpreted.Append('\n');
    }

    var output = CompileAndRun(module, profile, $$"""
      #include "owners.hpp"
      #include <iostream>

      void show(const char* name, std::int32_t (*call)(std::int32_t)) {
        std::cout << name << ':';
        for (std::int32_t n : {{{string.Join(", ", _numbers)}}}) {
          owners::reset();
          std::cout << ' ' << call(n);
        }
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.Multiple(() => {
      Assert.That(interpreted.ToString().TrimEnd(), Is.EqualTo(DotNet.ReplaceLineEndings("\n")));
      Assert.That(output.TrimEnd(), Is.EqualTo(DotNet.ReplaceLineEndings("\n")));
    });
  }

}
