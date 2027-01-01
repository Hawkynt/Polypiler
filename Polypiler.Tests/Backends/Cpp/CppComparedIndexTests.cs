using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Elements of arrays and lists at an index something ahead of them shows to be inside (#4522): a subscript of C++, and
/// <c>ply_at</c>, which tests the index, wherever that is not known.
/// </summary>
[TestFixture]
public sealed class CppComparedIndexTests {

  private static string Text(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  /// <summary>The C++ behind the helpers, where there are any, of a class with the members given.</summary>
  private static string Text(string members) {
    var text = Text(ImportCSharp($"using System; using System.Collections.Generic; public static class Indexed {{ {members} }}"));
    return text[int.Max(0, text.LastIndexOf("} // namespace\n", StringComparison.Ordinal))..];
  }

  private static TestCaseData Row(string name, string members) => new TestCaseData(members).SetArgDisplayNames(name);

  private static string F(string body) => $"public static int F(int[] a, int[] b, List<int> l, int n) {{ var s = 0; {body} return s; }}";

  /// <summary>The same with views.</summary>
  private static string V(string body) => $"public static int F(ReadOnlySpan<int> a, ReadOnlySpan<int> b, int n) {{ var s = 0; {body} return s; }}";

  private const string Table = "private static readonly int[] T = { 3, 1, 4, 1, 5 };";

  /// <summary>A loop over an array in a field, with a statement in front of the access.</summary>
  private static string Held(string first) => $"public class Holder {{ public int[] K = new int[3]; public void G() {{ this.K = new int[1]; }} public int H() {{ var s = 0; for (var i = 0; i < this.K.Length; i++) {{ {first} s += this.K[i] * i; }} return s; }} }}";

  private static IEnumerable<TestCaseData> Proven() {
    yield return Row("an array in a field", Held("s++;"));
    yield return Row("a loop to the length", F("for (var i = 0; i < a.Length; i++) s += a[i] * i;"));
    yield return Row("the length on the left", F("for (var i = 0; a.Length > i; i++) s += a[i] * i;"));
    yield return Row("a loop to the count of a list", F("for (var i = 0; i < l.Count; i++) s += l[i] * i;"));
    yield return Row("a loop to one less than the length", F("for (var i = 0; i < a.Length - 1; i++) s += a[i] * i;"));
    yield return Row("a loop to a variable with the length", F("var m = a.Length; for (var i = 0; i < m; i++) s += a[i] * i;"));
    yield return Row("a loop to the smaller of two lengths", F("var m = Math.Min(a.Length, b.Length); for (var i = 0; i < m; i++) s += a[i] * b[i];"));
    yield return Row("a loop that is left at the length", F("for (var i = 0; ; i++) { if (i >= a.Length) break; s += a[i] * i; }"));
    yield return Row("a comparison without a sign", F("if ((uint)n < (uint)a.Length) s = a[n];"));
    yield return Row("a comparison of 64 bits", F("if (n >= 0 && (long)n < a.Length) s = a[n];"));
    yield return Row("a comparison of doubles", F("if (n >= 0 && (double)n < a.Length) s = a[n];"));
    yield return Row("the first part of a condition", F("if (n >= 0 && n < a.Length) { if (n > 0) s = a[n]; }"));
    yield return Row("a choice", F("s = (uint)n < (uint)a.Length ? a[n] : 7;"));
    yield return Row("a constant", F("if (a.Length > 3) s = a[3] * 5 + a[0];"));
    yield return Row("a list and one less than its count", F("for (var i = 0; i < l.Count - 1; i++) s += l[i] * i;"));
    yield return Row("a double less a number", F("if (n >= 0 && n < a.Length - 1.0) s = a[n];"));
    yield return Row("a variable of 64 bits with the length", F("long m = a.Length; if (n >= 0 && n < m) s = a[n];"));
    yield return Row("an array behind a call of a function value", "public static int F(int[] a, Func<int, int> g) { var s = 0; for (var i = 0; i < a.Length; i++) { s += g(i); s += a[i] * i; } return s; }");
    yield return Row("an element that is written", F("for (var i = 0; i < a.Length; i++) a[i] = i * n;"));
    yield return Row("an element that is stepped", F("for (var i = 0; i < a.Length; i++) a[i]++;"));
    yield return Row("an array made with the length of another one", F("var r = new int[a.Length]; for (var i = 0; i < a.Length; i++) r[i] = a[i] * i; s = r.Length;"));
    yield return Row("an array made with a number", F("if (n > 0) { var r = new int[n]; for (var i = 0; i < n; i++) r[i] = i * i; s = r.Length; }"));
    yield return Row("an array a called function cannot change", $"static int k = 3; static void G() {{ k++; }} {F("for (var i = 0; i < a.Length; i++) { G(); s += a[i] * i; }")}");
    yield return Row("a list that gets longer", F("for (var i = 0; i < l.Count; i++) { if (n > 5) l.Add(n); s += l[i] * i; }"));
    yield return Row("a variable of the loop that is copied", F("for (var i = 0; i < a.Length; i++) { var j = i; s += a[j] * i; }"));
    yield return Row("a view", V("for (var i = 0; i < a.Length; i++) s += a[i] * i;"));
    yield return Row("a view that is written", "public static void F(Span<int> a, int n) { for (var i = 0; i < a.Length; i++) a[i] = i * n; }");
    yield return Row("a view behind a call", V("for (var i = 0; i < a.Length; i++) { s += Math.Max(b.Length, n); s += a[i] * i; }"));
    yield return Row("two views", V("var m = Math.Min(a.Length, b.Length); for (var i = 0; i < m; i++) s += a[i] * b[i];"));
    yield return Row("a table", $"{Table} public static int F(int n) {{ var s = 0; for (var i = 0; i < T.Length; i++) s += T[i] * n; return s; }}");
    yield return Row("a view behind a call of a function value", "public static int F(ReadOnlySpan<int> v, Func<int, int> g) { var s = 0; for (var i = 0; i < v.Length; i++) { s += g(i); s += v[i]; } return s; }");
    yield return Row("a table a property gives", "private static ReadOnlySpan<int> P => new int[] { 3, 1, 4 }; public static int F(Func<int, int> g) { var s = 0; for (var i = 0; i < P.Length; i++) { s += g(i); s += P[i]; } return s; }");
    yield return Row("a table a field holds, behind a call of a function value", "private sealed class Box { private readonly int[] _k = new int[] { 3, 1, 4 }; public int Of(Func<int, int> g) { var s = 0; for (var i = 0; i < this._k.Length; i++) { s += g(i); s += this._k[i]; } return s; } } public static int F(Func<int, int> g) { return new Box().Of(g); }");
    yield return Row("a table behind a call of a function value", $"{Table} public static int F(Func<int, int> g) {{ var s = 0; for (var i = 0; i < T.Length; i++) {{ s += g(i); s += T[i]; }} return s; }}");
    yield return Row("a table a function is given", $"{Table} private static int Sum(int[] t, int n) {{ var s = 0; for (var i = 0; i < t.Length; i++) s += t[i] * n; return s; }} public static int F(int n) => Sum(T, n) + Sum(T, 3);");
    yield return Row("the loop in a pass", F("for (var i = 0; i < a.Length; i++) for (var j = 0; j < n; j++) s += a[i] * j;"));
    yield return Row("a do loop", F("var i = 0; if (a.Length > 0) do { if (i >= 0 && i < a.Length) s += a[i] * i; } while (++i < n);"));
    yield return Row("the statements of a switch", F("for (var i = 0; i < a.Length; i++) switch (n) { case 1: s += a[i] * i; break; default: s -= a[i]; break; }"));
  }

  [TestCaseSource(nameof(Proven))]
  public void AnIndexKnownToBeInside_IsASubscript(string members) => Assert.That(Text(members), Does.Not.Contain("ply_at(").And.Match(@"\[\w+\]"));

  /// <summary>A test of the low 32 bits tells nothing of the number they were taken from: it is the converted index that is inside.</summary>
  [TestCase("a[(int)n] = 5; a[(int)n] = 1;", "long", TestName = "AnIndexCutTo32Bits_IsCutInTheSubscript(an access)")]
  [TestCase("if ((uint)(int)n < (uint)a.Length) a[(int)n] = 1;", "long", TestName = "AnIndexCutTo32Bits_IsCutInTheSubscript(a comparison)")]
  [TestCase("a[(int)n] = 5; a[(int)n] = 1;", "ulong", TestName = "AnIndexCutTo32Bits_IsCutInTheSubscript(without a sign)")]
  public void AnIndexCutTo32Bits_IsCutInTheSubscript(string body, string type)
    => Assert.That(Text($"public static void F(int[] a, {type} n) {{ {body} }}"), Does.Contain("a[static_cast<std::int32_t>(n)] ").And.Not.Contain("a[n]"));

  [TestCase("a[(int)n] = 5; a[(int)n] = 1;", "uint", TestName = "AnIndexWhoseConversionKeepsIt_IsASubscriptWithoutIt(32 bits)")]
  [TestCase("if (n > -9 && n < 9) { a[(int)n] = 5; a[(int)n] = 1; }", "long", TestName = "AnIndexWhoseConversionKeepsIt_IsASubscriptWithoutIt(a range of 32 bits)")]
  [TestCase("if (n < 9) { a[(int)n] = 5; a[(int)n] = 1; }", "ulong", TestName = "AnIndexWhoseConversionKeepsIt_IsASubscriptWithoutIt(a range without a sign)")]
  [TestCase("a[checked((int)n)] = 5; a[checked((int)n)] = 1;", "long", TestName = "AnIndexWhoseConversionKeepsIt_IsASubscriptWithoutIt(one that traps)")]
  public void AnIndexWhoseConversionKeepsIt_IsASubscriptWithoutIt(string body, string type)
    => Assert.That(Text($"public static void F(int[] a, {type} n) {{ {body} }}"), Does.Contain("a[n] = 1;"));

  private static IEnumerable<TestCaseData> Open() {
    yield return Row("a loop up to the length", F("for (var i = 0; i <= a.Length; i++) s += a[i] * i;"));
    yield return Row("an index that may be below zero", F("if (n < a.Length) s = a[n];"));
    yield return Row("an index below zero", F("for (var i = -1; i < a.Length; i++) s += a[i] * i;"));
    yield return Row("the length of another array", F("for (var i = 0; i < a.Length; i++) s += b[i] * i;"));
    yield return Row("the larger of two lengths", F("var m = Math.Max(a.Length, b.Length); for (var i = 0; i < m; i++) s += a[i] * i;"));
    yield return Row("one more than the length", F("for (var i = 0; i < a.Length + 1; i++) s += a[i] * i;"));
    yield return Row("the length less a number", F("for (var i = 0; i < a.Length - n; i++) s += a[i] * i;"));
    yield return Row("one less without a sign", F("if ((uint)n < (uint)(a.Length - 1)) s = a[n];"));
    yield return Row("a view up to the length", V("for (var i = 0; i <= a.Length; i++) s += a[i] * i;"));
    yield return Row("the length of another view", V("for (var i = 0; i < a.Length; i++) s += b[i] * i;"));
    yield return Row("a view that is assigned", V("for (var i = 0; i < a.Length; i++) { if (n > 5) a = b; s += a[i] * i; }"));
    yield return Row("a part of the view", V("var c = a.Slice(1); for (var i = 0; i < a.Length; i++) s += c[i] * i;"));
    yield return Row("a table up to its length", $"{Table} public static int F(int n) {{ var s = 0; for (var i = 0; i <= T.Length; i++) s += T[i] * n; return s; }}");
    yield return Row("a static list behind a call of a function value", "private static List<int> _l = new List<int>(); public static int F(Func<int, int> g) { var s = 0; for (var i = 0; i < _l.Count; i++) { s += g(i); s += _l[i]; } return s; }");
    yield return Row("an index that is written", F("for (var i = 0; i < a.Length; i++) { i += n; s += a[i] * i; }"));
    yield return Row("an array that is written", F("for (var i = 0; i < a.Length; i++) { if (n > 5) a = b; s += a[i] * i; }"));
    yield return Row("a variable with the length that is written", F("var m = a.Length; if (n > 5) m = n; for (var i = 0; i < m; i++) s += a[i] * i;"));
    yield return Row("a list that gets shorter", F("for (var i = 0; i < l.Count; i++) { if (n > 5) l.RemoveAt(0); s += l[i] * i; }"));
    yield return Row("a list a function makes shorter", $"static void G(List<int> l) {{ l.Clear(); }} {F("for (var i = 0; i < l.Count; i++) { G(l); s += l[i] * i; }")}");
    yield return Row("a field a function writes", Held("this.G();"));
    yield return Row("the other side of a condition", F("if ((uint)n < (uint)a.Length) s = 1; else s = a[n];"));
    yield return Row("one side of an or", F("if ((uint)n < (uint)a.Length || n == 9) s = a[n];"));
    yield return Row("an index behind the condition", F("if ((uint)n < (uint)a.Length) s = 1; s += a[n];"));
    yield return Row("a larger constant", F("if (a.Length > 3) s = a[4];"));
    yield return Row("a signed byte compared as one without a sign", "public static int F(int[] a, sbyte n) => (uint)(byte)n < (uint)a.Length ? a[n] : 7;");
    yield return Row("a byte compared as one with a sign", "public static int F(int[] a, byte n) => (sbyte)n < a.Length ? a[n] : 7;");
    yield return Row("a signed byte compared as a short", "public static int F(int[] a, sbyte n) => (uint)(ushort)n < (uint)a.Length ? a[n] : 7;");
    yield return Row("a list behind a call of a function value", "public static int F(List<int> l, Func<int, int> g) { var s = 0; for (var i = 0; i < l.Count; i++) { s += g(i); s += l[i] * i; } return s; }");
    yield return Row("a number without a sign that is no length", F("var m = a.Length; if ((uint)n < (uint)m) s = a[n];"));
    yield return Row("a variable of 32 bits without a sign made of one that may be below zero", F("var m = Math.Min(a.Length, n); var u = (uint)m; if (n >= 0 && n < u) s = a[n];"));
    yield return Row("the length less a fraction", F("if (n >= 0 && n < a.Length + 0.5) s = a[n];"));
    yield return Row("the length less less than nothing", F("if (n >= 0 && n < a.Length - -1.0) s = a[n];"));
    yield return Row("a sum of numbers without a sign", F("if (n >= 0 && n < (uint)a.Length - 1u) s = a[n];"));
    yield return Row("a constant past every index", F("if (3000000000u < (uint)a.Length) s = 1; s += a[n];"));
    yield return Row("an array in an array", "public static int F(int[][] a, int n) => n >= 0 && n < a[0].Length ? a[0][n] : 7;");
    yield return Row("a captured index", F("Action g = () => n++; if ((uint)n < (uint)a.Length) { g(); s = a[n]; }"));
  }

  [TestCaseSource(nameof(Open))]
  public void AnyOtherIndex_KeepsItsTest(string members) => Assert.That(Text(members), Does.Contain("ply_at("));

  /// <summary>A bound that writes the index while it is computed compared the number before that.</summary>
  [Test]
  public void ABoundThatWritesTheIndex_TellsNothing([Values] bool writes) {
    var (a, n) = (L("a", IrType.Array(IrType.I32)), L("n", IrType.I32));
    var load = new IrArrayLoad(R(a), Bin(IrBinaryOp.And, R(n), I(7)));
    var index = Bin(IrBinaryOp.And, R(n), I(7));
    var bound = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [new IrArrayLength(R(a)), writes ? new IrBind(n, I(9)) : I(9)]);
    var module = new IrModule("M", [Function("f", IrType.I32, [a, n], new IrIf(Bin(IrBinaryOp.Less, index, bound), Block(new IrReturn(load)), null), new IrReturn(I(0)))]);
    Assert.That(CppListStores.Known(module).IsInside(load.Array, load.Index, new CppProvenRanges(module)), Is.EqualTo(!writes));
  }

  /// <summary>Both compilers warn of an element of a vector that is read for nothing.</summary>
  [Test]
  public void AnElementNobodyReads_IsCast() {
    var (a, x, i) = (L("a", IrType.Array(IrType.I32)), L("x", IrType.List(IrType.I32)), L("i", IrType.I32));
    static IrStmt[] Twice(Func<IrExpr> element) => [new IrExprStmt(element()), new IrExprStmt(element())];
    var module = new IrModule("M", [Function("f", IrType.Void, [a, x, i], [.. Twice(() => new IrArrayLoad(R(a), R(i))), .. Twice(() => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(x), R(i)]))])]);
    Assert.That(Text(module), Does.Contain("  ply_at(a, i);\n").And.Contain("  static_cast<void>(a[i]);\n").And.Contain("  ply_at(x, i);\n").And.Contain("  static_cast<void>(x[i]);\n"));
  }

  /// <summary>g++ and clang++ evaluate the operands of an operator in the order they like.</summary>
  [Test]
  public void TwoAccessesOfOneExpression_AreBothTested() => Assert.That(Text(F("s = a[n] * (a[n] + 3);")), Does.Not.Contain("[n]"));

  [Test]
  public void AnAccessBehindAnother_IsNotTested() {
    var text = Text(F("s = a[n]; if (s > 4) a[n] = b[n]; s += b[n];"));
    Assert.That(text, Does.Contain("s = ply_at(a, n);").And.Contain("a[n] = ply_at(b, n);").And.Not.Contain("ply_at(a, n) = "));
    Assert.That(text.Split("ply_at(b, n)"), Has.Length.EqualTo(3), "one of two ways to the last access has none before it");
  }

  /// <summary>The value with statements is an operand as well: what it learns tells nothing of the other one.</summary>
  [Test]
  public void WhatAValueWithStatementsTells_StaysInIt() {
    var (a, n, t) = (L("a", IrType.Array(IrType.I32)), L("n", IrType.I32), L("t", IrType.I32));
    IrArrayLoad[] loads = [.. Enumerable.Range(0, 3).Select(_ => new IrArrayLoad(R(a), R(n)))];
    var value = new IrBlockValue(Block(new IrDeclare(t, loads[0]), new IrAssign(t, Bin(IrBinaryOp.Add, R(t), loads[1]))), R(t));
    var module = new IrModule("M", [Function("f", IrType.I32, [a, n], new IrReturn(Bin(IrBinaryOp.Add, value, loads[2])))]);
    var (known, ranges) = (CppListStores.Known(module), new CppProvenRanges(module));
    Assert.That(loads.Select(load => known.IsInside(load.Array, load.Index, ranges)), Is.EqualTo(new[] { false, true, false }));
  }

  /// <summary>An element that stands in two places is known where it is in both, whichever comes first.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AnElementInTwoPlaces_CountsByBoth(bool isFirst) {
    var (a, n, t) = (L("a", IrType.Array(IrType.I32)), L("n", IrType.I32), L("t", IrType.I32));
    var load = new IrArrayLoad(R(a), R(n));
    IrStmt[] ways = [new IrAssign(t, load), new IrIf(Bin(IrBinaryOp.Less, new IrConvert(IrType.U32, R(n)), new IrConvert(IrType.U32, new IrArrayLength(R(a)))), Block(new IrAssign(t, load)), null)];
    var module = new IrModule("M", [Function("f", IrType.I32, [a, n, t], [.. isFirst ? ways : ways.Reverse(), new IrReturn(R(t))])]);
    var ranges = new CppProvenRanges(module);
    Assert.Multiple(() => {
      Assert.That(CppListStores.Known(module).IsInside(load.Array, load.Index, ranges), Is.False);
      Assert.That(CppListStores.Known(module).IsInside(R(a), R(n), ranges), Is.False, "an element of another module");
    });
  }

}
