using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Constant tables of several dimensions, <c>static readonly byte[,]</c> (#3083): one flat constant,
/// every index checked against its own dimension. Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpGridTests {

  private const string Table = "private static readonly byte[,] T = { { 1, 2, 3 }, { 4, 5, 6 } }; ";

  /// <summary>Counts what is evaluated, and in which order.</summary>
  private const string Next = "private static int _seen; private static int Next(int by, int gives) { _seen = _seen * 10 + by; return gives; } ";

  private static string Source(string members, string types = "")
    => $"using System; using System.Linq; public static class Snippet {{ {members} }} {types}";

  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var source = Source(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Globals.Where(global => global.Type.IsArray), Is.Empty, "a table became state");
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static object[][] Pairs(params int[] values) => [.. values.SelectMany(first => values.Select(second => new object[] { first, second }))];

  private static object[][] Each(params int[] values) => [.. values.Select(value => new object[] { value })];

  /// <summary>The checks of indices in the function <c>F</c>, each a conditional expression.</summary>
  private static int Checks(IrModule module) => IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body).OfType<IrConditional>().Count();

  /// <summary>Test design 1 and 3: every way to write a table, read inside and outside of each dimension.</summary>
  [TestCase("private static readonly byte[,] T = { { 1, 2, 3 }, { 4, 5, 6 } };")]
  [TestCase("private static readonly byte[,] T = new byte[,] { { 1, 2, 3 }, { 4, 5, 6 } };")]
  [TestCase("private static readonly byte[,] T = new byte[2, 3] { { 1, 2, 3 }, { 4, 5, 6 } };")]
  [TestCase("private static readonly int[,] T = new[,] { { 1, 2, 3 }, { 4, 5, 6 } };")]
  [TestCase("private const int N = 2; private static readonly int[,] T = new int[N, N + 1] { { N, 2, 3 }, { 4, 5, N * 7 } };")]
  public void Table_IsReadAtEveryIndex(string table) {
    var module = AgreesWithDotNet(table + " public static int F(int i, int j) => T[i, j];", "", Pairs(-1, 0, 1, 2, 3, int.MinValue, int.MaxValue, 1431655766, 715827883, -715827882));
    Assert.That(module.Constants.Single(constant => constant.Name == "T").Type.Element!.IsArray, Is.False);
  }

  /// <summary>Test design 1: three and four dimensions, where several indices may be outside at once.</summary>
  [Test]
  public void Table_OfHigherRank() {
    AgreesWithDotNet("private static readonly short[,,] T = { { { 1, 2 }, { 3, 4 }, { 5, 6 } }, { { -1, -2 }, { -3, -4 }, { -5, -6 } } }; public static int F(int i, int j) => T[i, j, 1] * 100 + T[1, i, j] + T[i, 2, j] * 10000;", "", Pairs(-1, 0, 1, 2, 3));
    AgreesWithDotNet("private static readonly int[,,,] T = { { { { 1, 2 } }, { { 3, 4 } } } }; public static int F(int i, int j) => T[i, j, i, j] + T[0, j, 0, i];", "", Pairs(-1, 0, 1, 2));
  }

  /// <summary>Test design 1: a table of another class, read by its name; both tables keep their own sizes.</summary>
  [Test]
  public void Table_OfAnotherClass()
    => AgreesWithDotNet(Table + "public static int F(int i, int j) => T[i, j] * 10 + Other.T[j, i] + (T)[i, j] + Snippet.T[i, j];", "internal static class Other { internal static readonly byte[,] T = { { 7, 8 }, { 9, 10 }, { 11, 12 } }; }", Pairs(-1, 0, 1, 2, 3));

  /// <summary>Test design 2: every type a constant table has elements of.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void Table_OfEveryIntegerType(string type)
    => AgreesWithDotNet($$"""private static readonly {{type}}[,] T = { { {{type}}.MinValue, 1 }, { 2, {{type}}.MaxValue } }; public static long F(int i, int j) => unchecked((long)T[i, j]);""", "", Pairs(0, 1));

  [TestCase("private static readonly double[,] T = { { 0.5, -1 }, { 1e300, 3 } }; public static double F(int i, int j) => T[i, j];")]
  [TestCase("private static readonly float[,] T = { { 0.5f, -1 }, { 1.25f, 3 } }; public static double F(int i, int j) => T[i, j];")]
  [TestCase("private static readonly char[,] T = { { 'a', 'b' }, { 'c', 'd' } }; public static int F(int i, int j) => T[i, j];")]
  [TestCase("private static readonly string[,] T = { { \"\", \"b\" }, { \"cc\", \"ddd\" } }; public static int F(int i, int j) => T[i, j].Length;")]
  public void Table_OfOtherTypes(string members) => AgreesWithDotNet(members, "", Pairs(0, 1));

  /// <summary>Test design 4: tables without rows or columns, and of one element.</summary>
  [TestCase("{ }")]
  [TestCase("{ { }, { } }")]
  [TestCase("new int[0, 3] { }")]
  [TestCase("new int[2, 0] { { }, { } }")]
  [TestCase("{ { 5 } }")]
  public void Table_OfFewElements(string table)
    => AgreesWithDotNet($$"""
      private static readonly int[,] T = {{table}};
      public static int F(int i, int j) { try { return T[i, j]; } catch (IndexOutOfRangeException) { return T.Length * 100 + T.GetLength(0) * 10 + T.GetLength(1); } }
      """, "", Pairs(-1, 0, 1));

  /// <summary>Test design 3: indices of the type <c>uint</c>, whose upper half is no negative number.</summary>
  [Test]
  public void Index_OfUnsignedType()
    => AgreesWithDotNet(Table + "public static int F(uint i, uint j) => T[i, j];", "", [.. new uint[] { 0, 1, 2, 3, 0x80000000, uint.MaxValue }.SelectMany(i => new uint[] { 0, 2, 3, uint.MaxValue }.Select(j => new object[] { i, j }))]);

  /// <summary>Test design 5: indices whose form shows that they lie in their dimension; no check is made.</summary>
  [TestCase("var s = 0; for (var i = 0; i < 2; ++i) for (var j = 0; j < 3; j++) s = s * 7 + T[i, j]; return s + n;")]
  [TestCase("var s = 0; for (var i = 1; i >= 0; --i) for (var j = 2; j > -1; j -= 1) s = s * 7 + T[i, j]; return s + n;")]
  [TestCase("var s = 0; for (int i = 0, k = 9; i <= 1 && k > n; i += 1, --k) s = s * 7 + T[i, i + 1]; return s;")]
  [TestCase("var s = 0; for (var i = 0; (i < T.GetLength(0)); ++i) for (var j = i; j < 3; j += 2) s = s * 7 + T[i, j]; return s + n;")]
  [TestCase("return T[n & 1, 2];")]
  [TestCase("return T[1, (n & 7) % 3] + T[0, (int)((uint)n % 3)] + T[1, (n & 7) >> 2] + T[0, (n & 7) / 3];")]
  [TestCase("var j = n & 1; var k = 2 - j; return T[j, k] + T[j, (j * 2)] + T[(byte)j, checked(k - 1)];")]
  [TestCase("return T[n > 0 ? 1 : 0, n > 1 ? 2 : 1];")]
  [TestCase("return T[(short)n, 2] + T[(byte)n, 0] + T[(ushort)n, 1] + T[(sbyte)n, 1] + T[(char)n, 1];")]
  [TestCase("return T[n >> 8, 1];")]
  [TestCase("var s = 0; switch (n) { case 0: var j = 2; s = T[0, j]; break; default: s = 1; break; } return s;")]
  [TestCase("return T[0, (int)((long)n >> 63 & 1)] + T[0, (int)((ulong)n & 1UL)] + T[0, 2 & n] + T[0, (n & 1) & 3];")]
  [TestCase("return T[0, (0 - (n & 1)) % 3 + 2] + T[0, '\\u0002'] + T[(0), 1];")]
  [TestCase("var s = 0; for (var j = 2; j >= 0; j--) s = s * 7 + T[0, j]; return s + n;")]
  [TestCase("var j = 1; int k; k = j; return T[0, j] + k + n;")]
  [TestCase("var a = n & 1; var b = a * a + a - a * a + a; var c = b * b + b - b * b + b; var d = c * c + c - c * c + c; var e = d * d + d - d * d + d; var f = e * e + e - e * e + e; var g = f * f + f - f * f + f; return T[0, g & 1];")]
  public void Index_KnownByItsForm_IsNotChecked(string body) {
    var module = AgreesWithDotNet(Table + $"public static int F(int n) {{ {body} }}", "", Each(0, 1, 2, 3, 7, 255, 256, 65536));
    // The conditional expressions the source has itself.
    Assert.That(Checks(module), Is.EqualTo(body.Count(letter => letter == '?')));
  }

  /// <summary>Test design 6: indices that look known and are not, in the last dimension, where the load alone would miss them.</summary>
  [TestCase("var s = 0; for (var j = 0; j < 3; ++j) { j += n; s = s * 7 + T[0, j]; } return s;")]
  [TestCase("var s = 0; for (var j = 0; j < 3; j += n + 1) { s = s * 7 + T[0, j]; if (n == 0) break; j -= 9; } return s;")]
  [TestCase("var s = 0; for (var j = 0; j < 3; ++j) { s = s * 7 + T[0, j]; Add(ref j, n); s += T[0, j]; } return s;")]
  [TestCase("var s = 0; for (var j = 0; j < 3 || s > 90; ++j) { s += T[0, j] * 50; } return s + n;")]
  [TestCase("var s = 0; var j = 0; for (; j < 3; ++j) s += T[0, j]; return s + T[0, j - n];")]
  [TestCase("var s = 0; for (var j = 0; s < 4; ++j) s += T[0, j]; return s + T[0, n];")]
  [TestCase("var j = 1; if (n > 1) j = n; return T[0, j];")]
  [TestCase("var s = 0; for (var j = 0; s < 4 || (j < 3); ++j) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = 0; 3 > j; ++j) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = 0; j != 3; ++j) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = 0; j < 2.5; ++j) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = n; j < 3; ++j) s += T[0, j]; return s;")]
  [TestCase("var s = 0; for (uint j = 2; j >= 0; --j) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = 2; j > int.MinValue; j -= 2) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; var more = true; for (var j = 0; more; ++j) { s += T[0, j]; more = s < 5; } return s + n;")]
  [TestCase("var s = 0; for (var j = 0; j < 3; j = j + 1) s += T[0, j]; return s + n;")]
  [TestCase("var s = 0; for (var j = 0; ; ++j) { if (j > n) return s; s += T[0, j]; }")]
  [TestCase("return T[0, (int)(n * 0.5)];")]
  [TestCase("return T[0, n / (n + 1)] + T[0, n << 1] + T[0, 6 % (n - 2)] + T[0, n & (n - 1)] + T[0, 6 >> n];")]
  [TestCase("int j; j = n; return T[0, j];")]
  [TestCase("var j = 1; Action write = () => j = n + 1; write(); return T[0, j];")]
  [TestCase("var s = 0; for (var k = 0; k < 2; ++k) switch (k) { case 0: var j = 1; s = j; break; default: j = n + 1; s += T[0, j]; break; } return s;")]
  [TestCase("var j = n & 3; return T[0, j];")]
  [TestCase("return T[0, n % 3];")]
  [TestCase("return T[0, (n & 1) - 1];")]
  [TestCase("return T[0, n > 2 ? n : 1];")]
  [TestCase("for (var j = 2147483646; j <= 2147483647; ++j) if (j < 0) return T[0, j]; return n;")]
  [TestCase("return T[0, unchecked((n & 1) * 2147483647 * 2)];")]
  [TestCase("var s = 0; foreach (var j in new[] { 0, 2, n }) s = s * 7 + T[0, j]; return s;")]
  [TestCase("var s = 0; for (var j = 2; j >= 0; j -= Math.Abs(n) + 1) s += T[0, j]; return s;")]
  [TestCase("return T[0, (int)(n * 1000L >> 40 << 1)];")]
  public void Index_NotKnown_IsChecked(string body)
    => Assert.That(Checks(AgreesWithDotNet(Table + $"private static void Add(ref int to, int by) => to += by; public static int F(int n) {{ {body} }}", "", Each(0, 1, 2, 3, -1))), Is.GreaterThan(0));

  /// <summary>Test design 3: a narrow first index is left to the load, which another index outside its dimension must not bring back in.</summary>
  [TestCase("return T[(byte)i, j];")]
  [TestCase("return T[(sbyte)i, j];")]
  public void FirstIndexLeftToTheLoad(string body)
    => Assert.That(Checks(AgreesWithDotNet(Table + $"public static int F(int i, int j) {{ {body} }}", "", Pairs(-128, -2, -1, 0, 1, 2, 3, 4, 6, 127, 255))), Is.EqualTo(1));

  /// <summary>Test design 7: the indices are evaluated once, from left to right, and before the first is checked.</summary>
  [TestCase("return T[Next(1, i), Next(2, j)] * 1000 + _seen;")]
  [TestCase("try { return T[Next(1, i), Next(2, j)]; } catch (IndexOutOfRangeException) { return -_seen; }")]
  [TestCase("return T[i, i++] * 10 + i;")]
  [TestCase("return T[i++, i] * 10 + i;")]
  [TestCase("return T[Next(1, i) & 0, Next(2, j) & 1] * 1000 + _seen;")]
  [TestCase("try { return T[i, 6 / j]; } catch (DivideByZeroException) { return -7; } catch (IndexOutOfRangeException) { return -8; }")]
  [TestCase("return T[T[0, i] - 1, T[j, 0] - 1];")]
  public void Indices_WithAnEffectOrATrap(string body)
    => AgreesWithDotNet(Table + Next + $"public static int F(int i, int j) {{ _seen = 0; {body} }}", "", Pairs(-1, 0, 1, 2, 3, 4));

  /// <summary>Test design 8: the sizes of a table, and all of its elements.</summary>
  [TestCase("return T.Length * 100 + T.GetLength(0) * 10 + T.GetLength(1) + n;")]
  [TestCase("const int second = 1; return T.GetLength(second) + n;")]
  [TestCase("var s = n; foreach (var x in T) s = s * 7 + x; return s;")]
  public void SizesAndElements(string body) => AgreesWithDotNet(Table + $"public static int F(int n) {{ {body} }}", "", Each(0, 5));

  /// <summary>Test design 9: what is no table of constants that is only read is refused by name.</summary>
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static void F() { T[0, 0] = 2; }", "byte")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static void F() { T[0, 0]++; }", "byte")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; private static int G(byte[,] t) => t[0, 0]; public static int F() => G(T);", "byte")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F() { var t = T; return t[0, 0]; }", "byte")]
  [TestCase("private static readonly int[,] T = Make(); private static int[,] Make() => new int[2, 2]; public static int F() => T[0, 0];", "int")]
  [TestCase("private static readonly int[,] T = new int[2, 2]; public static int F() => T[0, 0];", "int")]
  [TestCase("private static int[,] T = { { 1 } }; public static int F() => T[0, 0];", "int")]
  public void OtherUses_AreRefusedByName(string members, string element)
    => Refuses(members, $"the array T of the type {element}[*,*], which is no table of constants that is only read");

  [TestCase("public static readonly byte[,] T = { { 1 } }; public static int F() => T[0, 0];", "the public table T of the type byte[*,*]")]
  [TestCase("private static readonly bool[,] T = { { true } }; public static bool F() => T[0, 0];", "bool[*,*]")]
  [TestCase("public static int F() { var t = new int[2, 2]; return t.Length; }", "int[*,*]")]
  [TestCase("private static int[,] P => null!; public static int F() => P[0, 0];", "int[*,*]")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F(int d) => T.GetLength(d);", "GetLength of a dimension that is not a constant one of the array")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F() => T.GetLength(2);", "GetLength of a dimension that is not a constant one of the array")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F() => T.GetLength(-1);", "GetLength of a dimension that is not a constant one of the array")]
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F(long i) => T[0, i];", "an array index or length of the type i64")]
  public void WhatIsLeftOut_IsRefusedByName(string members, string what) => Refuses(members, what);

  /// <summary>Test design 9: a variable given a second name, or written with others, is not followed; both are refused themselves.</summary>
  [TestCase("var j = 1; var x = T[0, j]; ((j, _), _) = ((n, 0), 1); return x;", "a nested deconstruction")]
  [TestCase("var j = 1; var x = T[0, j]; ref var k = ref j; k = n + 1; return x;", "a ref expression")]
  [TestCase("var j = 1; var x = T[0, j]; (j)++; return x + n;", "ParenthesizedExpression")]
  public void VariableWrittenInOtherWays_IsRefused(string body, string what) => Refuses(Table + $"public static int F(int n) {{ {body} }}", what);

  private static void Refuses(string members, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Does.Contain((CSharpFrontend.Unsupported, $"'{what}' is not supported yet")));
  }

}
