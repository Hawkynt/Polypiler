using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The ranges of the integers every caller passes, in the function that is given them (#5032).</summary>
[TestFixture]
public sealed class CppCallerRangeTests {

  /// <summary>Test design 1, 2, 4 and 6: functions whose callers pass numbers of every kind, with values that are right only where each access is the one of the source.</summary>
  private const string Ranges = """
    using System;
    public sealed class Mixer {
      private readonly uint[] _s = new uint[4];
      public Mixer(uint k) { _s[1] = k; }
      private static void Step(uint[] s, int a, int b) { s[a] += s[b] + 1u; s[b] = (s[b] << 3) ^ s[a]; }
      public uint Run(int i) { for (var k = 0; k < 3; ++k) Step(_s, k, k + 1); return _s[i]; }
    }
    public static class Given {
      private static void Quarter(Span<uint> x, int a, int b, int c) { x[a] += x[b]; x[c] = (x[c] << 7 | x[c] >> 25) ^ x[a]; }
      private static void Round(Span<uint> x, int from) { Quarter(x, from, from + 2, 5); Quarter(x, 5, from, from + 1); }
      private static int At(int[] x, int i) => x[i];
      private static int Last(int[] y, int i) => y[i];
      private static int Moved(int[] z, int i) { i += 2; var r = z[i]; i = i * 2; return r + (i < z.Length ? z[i] : -1); }
      private static int Byte(int[] t, byte b) => t[b & 7] + b;
      private static int Word(int[] u, uint w) => u[(int)w] * 2;
      private static int Wide(int[] v, long w) => v[w] * 3;
      private static ulong Top(ulong t) => t / 3 + (t >> 1);
      private static int Again(int[] w, int i) => i <= 0 ? w[0] : w[i] + Again(w, i - 1);
      private static int Ping(int[] p, int i) => i > 9 ? p[3] : Pong(p, i + 4) + 1;
      private static int Pong(int[] p, int i) => p[i & 3] + Ping(p, i * 2);
      private static int ByName(int[] q, int i) => q[i];
      private static int Used(int[] o, int i) => o[i];
      private static int Shift(int s, int n) => (s << n) + (s * 1000);
      private static int Chosen(int[] l, int i) => l[i];
      public static uint Rounds(int i) { Span<uint> x = stackalloc uint[6]; x[0] = (uint)i; x[3] = 9u; for (var r = 0; r < 4; ++r) Round(x, r & 1); return x[1] ^ x[3] ^ x[5]; }
      public static uint OfMethod(int i) => new Mixer(7u).Run(i);
      public static int Inside(int i) { var x = new int[4]; x[3] = i; return At(x, 3) * 10 + At(x, 0); }
      public static int Outside(int i) { var x = new int[4]; x[3] = i; return Last(x, 3) + Last(x, i); }
      public static int Written(int i) { var x = new[] { 1, 2, 3, i }; return Moved(x, 0) * 10 + Moved(x, 1); }
      public static int Bytes(int i) { var x = new int[8]; x[7] = 5; return Byte(x, 7) + Byte(x, 15) + Byte(x, (byte)i); }
      public static int Words(int i) { var x = new int[4]; x[2] = i; return Word(x, 2u) + Word(x, 3u); }
      public static int Longs(int i) { var x = new int[4]; x[2] = i; return Wide(x, 2L) + Wide(x, 3L); }
      public static double Tops(int i) => (double)(Top(ulong.MaxValue) % 1000) + (double)(Top(ulong.MaxValue - 5) % 1000) + i;
      public static int Calls(int i) { var x = new[] { 4, 5, 6, i }; return Again(x, 3) * 100 + Ping(x, 1); }
      public static int InClosure(int i) { var x = new[] { 4, 5, 6, i }; Func<int, int> f = k => ByName(x, k); return f(1) + ByName(x, 2) + f(i); }
      public static int AsValue(int i) { var x = new[] { 4, 5, 6, i }; Func<int[], int, int> f = Used; return Used(x, 1) + f(x, i); }
      public static int Shifts(int i) => Shift(3, 2) + Shift(5, 4) + i;
      public static int Choices(int i) { var x = new[] { 4, 5, 6, i }; var s = 0; for (var k = 0; k < 4; ++k) s = s * 3 + Chosen(x, i > 2 ? k : 3 - k); return s; }
    }
    """;

  private static string Cpp(string body) => CppFrameArrayTests.Source(Legalize(ImportCSharp($"using System; public static class C {{ {body} }}"), CppProfile.Cpp20), CppProfile.Cpp20);

  [Test, Category("Slow")]
  public void WhatEveryCallPasses_IsKnownInTheFunction([Values] CppStandard standard) {
    var source = CppFrameArrayTests.Check(Ranges, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("x[a] += x[b];"), "a call of a call");
      Assert.That(source, Does.Contain("ply_at(y, i)"), "one call passes any number");
    });
  }

  private const string Two = " public static int F(int n) { var x = new int[4]; x[1] = n; return ";

  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, 0) + At(x, 3); }", true, TestName = "the first and the last element")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, 0) + At(x, 4); }", false, TestName = "the one behind it")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, 0) + At(x, -1); }", false, TestName = "the one in front of it")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, 0) + At(x, n); }", false, TestName = "any number")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, n & 3) + At(x, 2); }", true, TestName = "a masked number")]
  [TestCase("private static int At(int[] s, int i) => s[i]; private static int By(int[] s, int k) => At(s, k + 1);" + Two + "By(x, 0) + By(x, 2); }", true, TestName = "a call of a call")]
  [TestCase("private static int At(int[] s, int i) { i += 1; return s[i]; }" + Two + "At(x, 0) + At(x, 2); }", true, TestName = "a written parameter")]
  [TestCase("private static int At(int[] s, int i) { i += 1; return s[i]; }" + Two + "At(x, 0) + At(x, 3); }", false, TestName = "a written parameter outside")]
  [TestCase("public static int At(int[] s, int i) => s[i];" + Two + "At(x, 0); }", false, TestName = "a public function")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "At(x, 0) + Run(At, x); } private static int Run(Func<int[], int, int> f, int[] s) => f(s, 9);", false, TestName = "a function value")]
  [TestCase("private static int At(int[] s, int i) => i == 0 ? 0 : s[i] + At(s, i - 1);" + Two + "At(x, 3); }", false, TestName = "a function that calls itself")]
  [TestCase("private static int At(int[] s, int i = 1) => s[i];" + Two + "At(x) + At(x, 2); }", false, TestName = "a default value")]
  [TestCase("private static int At(int[] s, int i) => s[i];" + Two + "Run(k => At(x, k)) + At(x, 1); } private static int Run(Func<int, int> f) => f(9);", false, TestName = "a call in a closure")]
  public void AnIndexOfAParameter_IsTestedWhereACallMayPassAnother(string body, bool isInside)
    => Assert.That(System.Text.RegularExpressions.Regex.IsMatch(Cpp(body), @"ply_at\(\*?s, "), Is.EqualTo(!isInside));

  /// <summary>Test design 5: where the analysis of a caller gives up, it passes any number.</summary>
  [TestCase(CppRangeWalk.DefaultBudget, true)]
  [TestCase(0, false)]
  public void ACallerThatIsNotAnalysed_PassesAnyNumber(long budget, bool isKnown) {
    var module = ImportCSharp("public static class C { private static int At(int[] s, int i) => s[i]; public static int F(int[] x) => At(x, 1) + At(x, 2); }");
    var load = module.Functions.Single(function => function.Name.EndsWith("At", StringComparison.Ordinal)).Body.Statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).OfType<IrArrayLoad>().Single();
    var ranges = new CppProvenRanges(module, budget);
    Assert.Multiple(() => {
      Assert.That(ranges.IsInside(load.Index, 3), Is.EqualTo(isKnown));
      Assert.That(ranges.IsInside(load.Index, 2), Is.False);
    });
  }

}
