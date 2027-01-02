using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Two values that change places (#4709): <c>std::swap</c> for the three statements, or the tuple assignment, that say it, with
/// the values and the exceptions of .NET 10. What is no exchange stays as it is.
/// </summary>
[TestFixture]
public sealed class CppSwapTests {

  private static readonly IrType _words = IrType.Array(IrType.I32);
  private static readonly IrLocal _a = L("a", _words), _i = L("i", IrType.I32), _j = L("j", IrType.I32), _t = L("t", IrType.I32), _u = L("u", IrType.I32);

  private static IrArrayLoad At(IrExpr index) => new(R(_a), index);

  private static IrStore Put(IrExpr index, IrExpr value) => new(R(_a), index, value);

  private static CppSwap? Found(params IrStmt[] body) {
    var function = Function("f", IrType.I32, [_a, _i, _j], [.. body, new IrReturn(At(I(0)))]);
    Assert.That(IrVerifier.Verify(new IrModule("M", [function])), Is.Empty);
    return CppSwaps.At(function.Body.Statements, 0);
  }

  [Test]
  public void AVariableInBetween_IsAnExchange() => Assert.That(Found(new IrDeclare(_t, At(R(_i))), Put(R(_i), At(R(_j))), Put(R(_j), R(_t))), Is.EqualTo(new CppSwap(At(R(_i)), At(R(_j)), 3)));

  /// <summary>A tuple assignment gives the values back in either order; the place that is read first stays the first one.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void TwoVariables_AreAnExchange(bool isTurned) {
    IrStmt[] stores = [Put(R(_i), R(_t)), Put(R(_j), R(_u))];
    Assert.That(Found([new IrDeclare(_t, At(R(_j))), new IrDeclare(_u, At(R(_i))), .. isTurned ? stores.Reverse() : stores]), Is.EqualTo(new CppSwap(At(R(_j)), At(R(_i)), 4)));
  }

  [Test]
  public void AVariableByWayOfAnother_BelongsToIt() {
    var (index, copy) = (L("at", IrType.I32), L("copy", IrType.I32));
    Assert.That(Found(new IrDeclare(index, R(_i)), new IrDeclare(copy, R(index)), new IrDeclare(_t, At(R(_i))), new IrDeclare(_u, At(R(_j))), Put(R(copy), R(_u)), Put(R(_j), R(_t))), Is.EqualTo(new CppSwap(At(R(_i)), At(R(_j)), 6)));
  }

  [Test]
  public void WhatHoldsAnIndexAndTheArray_BelongsToIt() {
    var (array, index) = (L("held", _words), L("at", IrType.I32));
    Assert.That(Found(new IrDeclare(array, R(_a)), new IrDeclare(index, R(_i)), new IrDeclare(_t, At(R(_j))), new IrDeclare(_u, At(R(_i))), new IrStore(R(array), R(index), R(_t)), Put(R(_j), R(_u))), Is.EqualTo(new CppSwap(At(R(_j)), At(R(_i)), 6)));
  }

  /// <summary>The variable of another block has the same name, as where a loop is unrolled: it is another variable.</summary>
  [Test]
  public void TheVariableOfAnotherBlock_IsAnother() {
    var exchange = Block(new IrDeclare(_t, At(R(_i))), Put(R(_i), At(R(_j))), Put(R(_j), R(_t)));
    var module = new IrModule("M", [Function("f", IrType.I32, [_a, _i, _j], exchange, exchange, new IrReturn(At(I(0))))]);
    Assert.That(Source(module, CppProfile.Cpp20).Split("std::swap("), Has.Length.EqualTo(3));
  }

  private static IEnumerable<TestCaseData> Others() {
    static TestCaseData Case(string name, params IrStmt[] body) => new TestCaseData([body]).SetArgDisplayNames(name);
    var (first, second, last) = (new IrDeclare(_t, At(R(_i))), Put(R(_i), At(R(_j))), Put(R(_j), R(_t)));
    var other = L("k", IrType.I32);
    yield return Case("no variable", second);
    yield return Case("nothing behind the variable", first);
    yield return Case("no second store", first, second);
    yield return Case("another statement in between", first, second, new IrAssign(_j, I(0)), last);
    yield return Case("no store", first, new IrExprStmt(R(_i)), last);
    yield return Case("the variable is read again", first, second, last, new IrAssign(_i, R(_t)));
    yield return Case("the variable is written again", first, second, last, new IrAssign(_t, I(1)));
    yield return Case("another place is written first", first, Put(R(_j), At(R(_i))), last);
    yield return Case("another place is written last", first, second, Put(I(0), R(_t)));
    yield return Case("another value is given back", first, second, Put(R(_j), R(_i)));
    yield return Case("a number is given back", first, second, Put(R(_j), I(1)));
    yield return Case("a value that is no place", new IrDeclare(_t, R(_i)), new IrAssign(_i, I(1)), Put(R(_j), R(_t)));
    yield return Case("an index in the array", new IrDeclare(_t, At(At(R(_i)))), Put(At(R(_i)), At(R(_j))), last);
    yield return Case("an index that is written", new IrDeclare(_t, R(_i)), new IrAssign(_i, At(R(_i))), Put(R(_i), R(_t)));
    yield return Case("both values from one place", first, new IrDeclare(_u, At(R(_i))), Put(R(_i), R(_t)), Put(R(_j), R(_u)));
    yield return Case("one value given to both", first, new IrDeclare(_u, At(R(_j))), Put(R(_j), R(_t)), Put(R(_i), R(_t)));
    yield return Case("a number given to one", first, new IrDeclare(_u, At(R(_j))), Put(R(_j), I(1)), Put(R(_i), R(_u)));
    yield return Case("one more variable that is read again", new IrDeclare(other, R(_i)), new IrDeclare(_t, At(R(_i))), new IrDeclare(_u, At(R(_j))), Put(R(other), R(_u)), Put(R(_j), R(_t)), new IrAssign(_i, R(other)));
    yield return Case("a place by way of a variable", new IrDeclare(other, R(_i)), new IrDeclare(_t, At(R(other))), new IrDeclare(_u, At(R(_j))), Put(R(_i), R(_u)), Put(R(_j), R(_t)));
    yield return Case("one more variable neither place needs", new IrDeclare(other, At(I(9))), new IrDeclare(_t, At(R(_i))), new IrDeclare(_u, At(R(_j))), Put(R(_i), R(_u)), Put(R(_j), R(_t)));
    yield return Case("an index that traps by itself", new IrDeclare(_t, At(Bin(IrBinaryOp.Divide, I(4), R(_i)))), Put(Bin(IrBinaryOp.Divide, I(4), R(_i)), At(R(_j))), last);
  }

  [TestCaseSource(nameof(Others))]
  public void AnythingElse_IsNone(IrStmt[] body) => Assert.That(Found(body), Is.Null);

  /// <summary>The places another one may change while the values are exchanged, and those it never does.</summary>
  private static IEnumerable<TestCaseData> Pairs() {
    static TestCaseData Case(string name, IrExpr first, IrExpr second, bool isExchange) => new TestCaseData(first, second, isExchange).SetArgDisplayNames(name);
    var type = new IrClassType("Box");
    var (value, next) = (new IrField("Value", IrType.I32, false), new IrField("Next", IrType.I32, false));
    type.Define([value, next]);
    var pair = new IrStructType("Pair", [new IrField("X", IrType.I32, false), new IrField("Y", IrType.I32, false)]);
    var (box, both) = (L("box", IrType.Object(type)), L("both", IrType.Struct(pair)));
    var (at, narrow) = (L("at", IrType.I32) with { Mode = IrLocalMode.Ref }, L("narrow", IrType.U8) with { Mode = IrLocalMode.Ref });
    var view = IrType.Span(IrType.I32);
    var (plain, port) = (L("plain", view), L("port", view.Volatile()));
    var (one, two) = (new IrGlobalRef(_one), new IrGlobalRef(_two));
    yield return Case("two globals", one, two, true);
    yield return Case("a global and the element it names", one, At(one), false);
    yield return Case("a global and the element another names", one, At(two), true);
    yield return Case("two fields", new IrFieldLoad(R(box), value), new IrFieldLoad(R(box), next), true);
    yield return Case("a field and the element it names", new IrFieldLoad(R(box), value), At(new IrFieldLoad(R(box), value)), false);
    yield return Case("a field and the element another names", new IrFieldLoad(R(box), value), At(new IrFieldLoad(R(box), next)), true);
    yield return Case("a field of a value", new IrFieldLoad(R(both), pair.Fields[0]), At(R(_i)), false);
    yield return Case("a reference and the element it names", new IrRefLoad(at), At(new IrRefLoad(at)), false);
    yield return Case("a variable a reference may name", R(_i), At(new IrRefLoad(at)), false);
    yield return Case("an index of another type behind a reference", At(new IrConvert(IrType.I32, new IrRefLoad(narrow), IrConversion.Wrap)), At(R(_j)), true);
    yield return Case("an index whose conversion traps", At(new IrConvert(IrType.I32, new IrRefLoad(narrow), IrConversion.Trap)), At(R(_j)), false);
    yield return Case("two elements of a view", new IrArrayLoad(R(plain), R(_i)), new IrArrayLoad(R(plain), R(_j)), true);
    yield return Case("two elements of a volatile view", new IrArrayLoad(R(port), R(_i)), new IrArrayLoad(R(port), R(_j)), false);
    yield return Case("an index a call gives", At(new IrCall("g", IrType.I32, [])), At(R(_j)), false);
  }

  private static readonly IrGlobal _one = new("one", IrType.I32, I(0)), _two = new("two", IrType.I32, I(1));

  private static IrStmt Given(IrExpr place, IrExpr value) => place switch {
    IrGlobalRef global => new IrGlobalAssign(global.Global, value),
    IrFieldLoad field => new IrFieldStore(field.Target, field.Field, value),
    IrRefLoad reference => new IrRefStore(reference.Reference, value),
    IrArrayLoad element => new IrStore(element.Array, element.Index, value),
    _ => new IrAssign(((IrLocalRef)place).Local, value)
  };

  [TestCaseSource(nameof(Pairs))]
  public void APlaceTheOtherMayMove_IsNoExchange(IrExpr first, IrExpr second, bool isExchange) => Assert.Multiple(() => {
    foreach (var (one, other) in new[] { (first, second), (second, first) })
      Assert.That(CppSwaps.At([new IrDeclare(_t, one), Given(one, other), Given(other, R(_t))], 0), Is.EqualTo(isExchange ? new CppSwap(one, other, 3) : null));
  });

  /// <summary>Test design 1 to 3: every kind of place, the same element twice, and the exceptions.</summary>
  private const string Places = """
    using System;
    using System.Collections.Generic;
    public struct Pair { public int X; public double Y; }
    public sealed class Node { public int Value; public int[] Data; public string Name; public int[] Other; public Node(int v) { Value = v; Data = new[] { v, v + 1 }; Other = new[] { v * 2 }; Name = "n" + v; } }
    public static class Places {
      private static int _one = 3, _two = 4;
      private static string _left = "", _right = "";
      private static int[] Of(int n) { var r = new int[n + 3]; for (var i = 0; i < r.Length; ++i) r[i] = n * i + 1; return r; }
      private static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 3 + x; return s; }
      private static void Turn(ref int a, ref int b) { var t = a; a = b; b = t; }
      private static void TurnView(Span<int> s, int i, int j) { var t = s[i]; s[i] = s[j]; s[j] = t; }
      public static int Variables(int n) { var x = n; var y = n * 7 + 1; for (var i = 0; i < n; ++i) { var t = x; x = y; y = t; ++x; } return x * 100 + y; }
      public static int Arrays(int n) { var x = Of(n); var y = Of(n + 1); for (var i = 0; i <= n; ++i) { var t = x; x = y; y = t; x[0] += i; } return Sum(x) * 7 + Sum(y); }
      public static int Texts(int n) { var x = "a" + n; string y = null; if (n > 1) y = "bc"; var t = x; x = y; y = t; return (x == null ? 50 : x.Length) * 10 + y.Length; }
      public static int Globals(int n) { _one = 3; _two = 4 + n; var t = _one; _one = _two; _two = t; (_left, _right) = ("x" + n, "yz"); (_left, _right) = (_right, _left); return _one * 1000 + _two * 100 + _left.Length * 10 + _right[1]; }
      public static int Elements(int n) { var a = Of(n); for (var i = 0; i < a.Length; ++i) { var j = (i * 5 + n) % a.Length; var t = a[i]; a[i] = a[j]; a[j] = t; } return Sum(a); }
      public static int Tuple(int n) { var a = Of(n); for (var i = 0; i < a.Length; ++i) (a[i], a[a.Length - 1 - i]) = (a[a.Length - 1 - i], a[i] ); (a[0], a[n]) = (a[n], a[0]); return Sum(a); }
      public static int Fields(int n) { var p = new Node(n); var q = new Node(n + 5); (p.Value, q.Value) = (q.Value, p.Value); var d = p.Data; p.Data = q.Data; q.Data = d; q.Data[0] += 9; var s = p.Name; p.Name = q.Name; q.Name = s; return p.Value * 1000 + q.Value * 100 + Sum(p.Data) + Sum(q.Data) * 3 + p.Name.Length * 7 + q.Name[1]; }
      public static int OneObject(int n) { var p = new Node(n); (p.Data, p.Other) = (p.Other, p.Data); return Sum(p.Data) * 100 + Sum(p.Other); }
      public static int Objects(int n) { var all = new[] { new Node(1), new Node(2), new Node(3) }; var t = all[0]; all[0] = all[n % 3]; all[n % 3] = t; return all[0].Value * 100 + all[1].Value * 10 + all[2].Value; }
      public static int Structs(int n) { var all = new Pair[3]; for (var i = 0; i < 3; ++i) { all[i].X = i + n; all[i].Y = i * 0.5; } var t = all[2]; all[2] = all[n % 3]; all[n % 3] = t; return all[0].X * 100 + all[1].X * 10 + all[2].X + (int)(all[2].Y * 8); }
      public static int Lists(int n) { var l = new List<int>(Of(n)); var t = l[1]; l[1] = l[n]; l[n] = t; var r = new List<int[]> { Of(1), Of(2) }; var u = r[0]; r[0] = r[1]; r[1] = u; r[1][0] = 40; return l[1] * 1000 + l[n] + Sum(r[0]) + Sum(r[1]); }
      public static int Views(int n) { var a = Of(n); TurnView(a.AsSpan(1), 0, n); return Sum(a); }
      public static int References(int n) { var a = Of(n); var x = n; Turn(ref a[1], ref x); Turn(ref x, ref a[n]); return Sum(a) * 10 + x; }
      public static int Rows(int n) { var m = new[] { new[] { 1, 2 }, new[] { 3, 4 }, new[] { 5, 6 } }; var t = m[0]; m[0] = m[n % 3]; m[n % 3] = t; m[n % 3][1] = 9; return Sum(m[0]) * 100 + Sum(m[1]) * 10 + Sum(m[2]); }
      public static int InRows(int n) { var m = new[] { Of(n), Of(n + 1), Of(n + 2) }; for (var r = 0; r < 3; ++r) { var t = m[r][0]; m[r][0] = m[r][n + 1]; m[r][n + 1] = t; } var u = m[0][n]; m[0][n] = m[1][n]; m[1][n] = u; return Sum(m[0]) * 100 + Sum(m[1]) * 10 + Sum(m[2]); }
      public static int Captured(int n) { var x = n; var y = 5; Func<int> f = () => x * 10 + y; var t = x; x = y; y = t; return f(); }
      public static int Flags(int n) { var a = new bool[4]; a[n & 3] = true; var t = a[0]; a[0] = a[3]; a[3] = t; return (a[0] ? 1 : 0) + (a[1] ? 2 : 0) + (a[2] ? 4 : 0) + (a[3] ? 8 : 0); }
      public static int Changed(int n) { var a = new[] { 3, 2, n }; var t = a[0]; a[0] = a[a[0] & 1]; a[a[0] & 1] = t; return a[0] * 100 + a[1] * 10 + a[2]; }
      private static int _at;
      private static void Step(ref int at, int[] a) { var t = at; at = a[at]; a[at] = t; }
      private static void Wide(ref byte at, int[] a, int j) { var t = a[at]; a[at] = a[j]; a[j] = t; }
      public static int ByReference(int n) { var a = new[] { 2, 0, 3, 1 }; var i = n; Step(ref i, a); byte at = 1; Wide(ref at, a, n); return i * 10000 + a[0] * 1000 + a[1] * 100 + a[2] * 10 + a[3]; }
      public static int ByField(int n) { var a = new[] { 2, 0, 3, 1 }; var p = new Node(n); var t = p.Value; p.Value = a[p.Value]; a[p.Value] = t; return p.Value * 10000 + a[0] * 1000 + a[1] * 100 + a[2] * 10 + a[3]; }
      public static int ByGlobal(int n) { var a = new[] { 2, 0, 3, 1 }; _at = n; var t = _at; _at = a[_at]; a[_at] = t; return _at * 10000 + a[0] * 1000 + a[1] * 100 + a[2] * 10 + a[3]; }
      public static int ByLength(int n) { var a = Of(n); var l = new List<int>(a); var t = a[0]; a[0] = a[a.Length - 1]; a[a.Length - 1] = t; var u = l[1]; l[1] = l[l.Count - 1]; l[l.Count - 1] = u; return Sum(a) * 10 + l[1]; }
      public static int ByTable(int n) { var a = Of(n); var at = new short[] { 2, (short)n }; var p = new Node(1); var t = a[at[0]]; a[at[0]] = a[at[1]]; a[at[1]] = t; var u = a[p.Value]; a[p.Value] = a[0]; a[0] = u; return Sum(a); }
      public static int Circle(int n) { var a = Of(n); (a[0], a[1], a[2]) = (a[1], a[2], a[0]); return Sum(a); }
      private static int Outside(int[] a, int i, int j) { try { var t = a[i]; a[i] = a[j]; a[j] = t; } catch (IndexOutOfRangeException) { return Sum(a) * 10 + 1; } return Sum(a) * 10; }
      public static int OutsideFirst(int n) => Outside(Of(0), n - 1, 0);
      public static int OutsideSecond(int n) => Outside(Of(0), 0, n + 1);
      public static int OutsideRow(int n) { var m = new[] { Of(0), Of(1) }; try { var t = m[n][0]; m[n][0] = m[n][1]; m[n][1] = t; } catch (IndexOutOfRangeException) { return -Sum(m[0]); } return Sum(m[0]) * 10 + Sum(m[1]); }
      public static int OutsideList(int n) { var l = new List<int> { 4, 5 }; var a = new[] { 6 }; try { var t = l[n]; l[n] = a[n]; a[n] = t; } catch (ArgumentOutOfRangeException) { return 1; } catch (IndexOutOfRangeException) { return 2; } return l[0] * 10 + a[0]; }
      public static int Missing(int n) { var p = n > 1 ? null : new Node(n); var a = new int[n]; try { var t = p.Value; p.Value = a[0]; a[0] = t; } catch (NullReferenceException) { return 1; } catch (IndexOutOfRangeException) { return 2; } return p.Value * 10 + a[0] + 3; }
      public static int MissingSecond(int n) { var p = n > 1 ? null : new Node(7); var a = new int[n]; try { var t = a[0]; a[0] = p.Value; p.Value = t; } catch (NullReferenceException) { return 1; } catch (IndexOutOfRangeException) { return 2; } return p.Value * 10 + a[0] + 3; }
    }
    """;

  /// <summary>What .NET 10 gives for 0, 1, 2 and 3.</summary>
  private const string DotNet = """
    Variables: 1 901 316 2404
    Arrays: 2768 4315 41860 63761
    Texts: 502 502 22 22
    Globals: 4368 5369 6370 7371
    Elements: 94 392 1744 5275
    Tuple: 94 400 1740 7381
    Fields: 5239 6356 7473 8590
    OneObject: 319 523 727 931
    Objects: 123 213 321 123
    Structs: 210 136 242 543
    Lists: 3888 4889 7890 12891
    Views: 94 388 1548 5977
    References: 911 3821 14075 51410
    Rows: 3349 3439 4240 3349
    InRows: 15590 67601 294068 1225478
    Captured: 50 51 52 53
    Flags: 8 2 4 1
    Changed: 320 321 322 323
    ByReference: 20201 1031 32302 12133
    ByField: 22001 1031 32032 12331
    ByGlobal: 22001 1031 32032 12331
    ByLength: 941 4604 20929 89066
    ByTable: 94 424 1560 5815
    Circle: 94 412 1632 6085
    OutsideFirst: 941 940 940 940
    OutsideSecond: 940 940 941 941
    OutsideRow: 1322 1340 -94 -94
    OutsideList: 64 2 1 1
    Missing: 2 4 1 1
    MissingSecond: 2 10 1 1
    """;

  [Test]
  public void EveryPlace_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Places, "places", DotNet, [0, 1, 2, 3], standard);

  private static string BodyOf(string text, string name) => Regex.Match(text, $@"^[^\n]*\b{name}\([^\n]*\{{\n(.*?)\n\}}$", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value;

  [Test]
  public void TheSourceOfThePlaces_HasOneCallForEach() {
    var text = Source(Legalize(ImportCSharp(Places), CppProfile.Cpp20), CppProfile.Cpp20);
    Assert.Multiple(() => {
      foreach (var name in new[] { "variables", "arrays", "texts", "elements", "objects", "structs", "one_object", "rows", "in_rows", "turn", "turn_view", "outside", "wide" })
        Assert.That(BodyOf(text, name), Does.Contain("std::swap("), name);
      foreach (var name in new[] { "flags", "changed", "circle", "step", "by_field", "by_global" })
        Assert.That(BodyOf(text, name), Does.Not.Contain("std::swap("), name);
      Assert.That(BodyOf(text, "globals").Split("std::swap("), Has.Length.EqualTo(3));
      Assert.That(BodyOf(text, "tuple").Split("std::swap("), Has.Length.EqualTo(3));
      Assert.That(BodyOf(text, "fields").Split("std::swap("), Has.Length.EqualTo(4));
      Assert.That(BodyOf(text, "by_length").Split("std::swap("), Has.Length.EqualTo(3));
      Assert.That(BodyOf(text, "by_table").Split("std::swap("), Has.Length.EqualTo(3));
      Assert.That(BodyOf(text, "lists").Split("std::swap("), Has.Length.EqualTo(3));
      Assert.That(BodyOf(text, "elements"), Does.Not.Contain("ply_swapped"), "neither relies on the other");
      foreach (var name in new[] { "outside_row", "outside_list", "missing", "missing_second" })
        Assert.That(BodyOf(text, name), Does.Contain("auto& ply_swapped"), name);
    });
  }

}
