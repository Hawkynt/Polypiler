using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>(T[])array.Clone()</c> (#3916) and patterns on tuples (#3917), held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpArrayCloneTests {

  private static IrModule AgreesWithDotNet(string members) {
    var source = $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2, 3, 9 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
    return module;
  }

  private static void IsRefused(string members, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  /// <summary>Clone, test design 1: the copy has the elements and is another array.</summary>
  [TestCase("public static int F(int n) { int[] a = [n, 2, 3]; var b = (int[])a.Clone(); b[0] = 9; a[1] = 7; return a[0] * 1000 + b[0] * 100 + b[1] * 10 + b.Length; }")]
  [TestCase("private static readonly uint[] Iv = [4, 5, 6]; public static long F(int n) { var h = (uint[])Iv.Clone(); h[1] += (uint)n; return h[1] * 10L + Iv[1]; }")]
  [TestCase("private static readonly uint[] A = [4, 5]; private static readonly uint[] B = [6, 7, 8]; public static long F(int n) { var h = (uint[])(n == 1 ? A.Clone() : B.Clone()); h[0] += 1; return h[0] * 10L + h.Length + A[0]; }")]
  [TestCase("private sealed class C { private readonly byte[] _table = (byte[])Start.Clone(); public int Go(int n) { _table[0] += (byte)n; return _table[0]; } } private static readonly byte[] Start = [3, 4]; public static int F(int n) => new C().Go(n) * 10 + new C().Go(1);")]
  [TestCase("public static double F(int n) { double[] a = [n, 0.5]; var b = a.Clone() as double[]; a[0] = 4; return b[0] + b[1]; }")]
  [TestCase("public static int F(int n) { int[][] rows = [[1, n], [3]]; var r = (int[])rows[0].Clone(); r[1] += 5; return r[1] * 10 + rows[0][1]; }")]
  [TestCase("public static int F(int n) { var a = new int[Math.Abs(n)]; return ((int[])a.Clone()).Length; }")]
  public void Clone_IsACopy(string members) => AgreesWithDotNet(members);

  /// <summary>Clone, test design 2: elements that are no numbers; the rows of a copy are those of the original.</summary>
  [TestCase("public static int F(int n) { bool[] a = [n > 0, true]; var b = (bool[])a.Clone(); a[1] = false; return (b[0] ? 1 : 0) + (b[1] ? 2 : 0); }")]
  [TestCase("private struct P { public int X; } public static int F(int n) { P[] a = [new P { X = n }, new P { X = 2 }]; var b = (P[])a.Clone(); a[0].X = 7; return b[0].X * 10 + a[0].X; }")]
  [TestCase("public static string F(int n) { string[] a = [\"a\", \"b\"]; var b = (string[])a.Clone(); a[0] = \"c\"; return b[0] + b[1] + n; }")]
  [TestCase("public static int F(int n) { int[][] a = [[1], [2, n]]; var b = (int[][])a.Clone(); a[1][0] = 8; a[0] = [5]; return b[1][0] * 10 + b[0][0]; }")]
  public void Clone_OfOtherElements(string members) => AgreesWithDotNet(members);

  /// <summary>Clone, test design 3: no array traps as .NET does. The C# output makes an empty view of no array (#3129), so the module is what is held against .NET.</summary>
  [Test]
  public void Clone_OfNothing_Traps() {
    const string source = "public static class Snippet { private static int[] G(int n) => n > 0 ? [n] : null; public static int F(int n) => ((int[])G(n).Clone()).Length; }";
    var (module, built) = (PrototypeFixture.Import("Snippet.cs", source), GeneratedCSharp.CompileSource(source));
    foreach (var n in new[] { 0, 1 })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [n])), Is.EqualTo(built.Outcome(new("F", [n]))));
  }

  /// <summary>Clone, test design 3: no array of other elements.</summary>
  [TestCase("private static bool[] G(int n) => n > 0 ? [true] : null; public static int F(int n) { var b = (bool[])G(n).Clone(); return b.Length; }")]
  public void Clone_OfNothing(string members) => AgreesWithDotNet(members);

  /// <summary>Clone, test design 4: what stays refused.</summary>
  [TestCase("public static int F(int n) { int[] a = [n]; object b = a.Clone(); return n; }", "object")]
  [TestCase("public static int F(int n) { int[] a = [n]; var b = (uint[])a.Clone(); return b.Length; }", "a clone of i32[] as u32[]")]
  [TestCase("private static object G() => null; public static int F(int n) { var b = (int[])G(); return b.Length; }", "object")]
  public void Clone_IsRefused(string members, string construct) => IsRefused(members, construct);

  /// <summary>Tuples, test design 1: every pattern in a part, in a <c>switch</c> expression, an <c>is</c> and a <c>switch</c> statement.</summary>
  [TestCase("public static int F(int n) => (n & 1, n > 1) switch { (0, false) => 1, (0, true) => 2, (1, false) => 3, _ => 4 };")]
  [TestCase("public static int F(int n) { var y = 3 - n; return (n, y) switch { (0, _) => 10, (> 1, < 1) => 20, (1 or 2, not 5) => 30, (_, >= 4 and < 100) => 40, (_, _) => 50 }; }")]
  [TestCase("public static bool F(int n) { var h = n * 2; return (n, h) is (1, 2) or (3, 6); }")]
  [TestCase("public static int F(int n) { if ((n, n + 1) is not (1, 2) and not (9, _)) return 1; return 2; }")]
  [TestCase("public static int F(int n) { var c = 'a'; switch (n, c) { case (0, 'a'): return 5; case (1, 'b'): case (2, 'a'): return 6; case (_, 'a') when n > 3: return 7; default: return 8; } }")]
  [TestCase("private enum E { A, B } public static string F(int n) { var e = n > 0 ? E.B : E.A; var s = n > 1 ? \"x\" : \"y\"; return (e, s) switch { (E.A, \"y\") => \"1\", (E.B, \"x\") => \"2\", _ => \"3\" }; }")]
  [TestCase("private static int Sum(bool a, bool b, int v) => (a, b) switch { (true, false) => (v >> 7) + (v >> 2), (true, true) => (v >> 5) + (v >> 1), (false, false) => (v >> 6) + (v >> 1), (false, true) => v }; public static int F(int n) => Sum(n > 1, (n & 1) == 0, n * 1000);")]
  [TestCase("public static int F(int n) { var row = n & 3; return n switch { > 2 => (row, n) switch { (3, 3) => 1, (_, _) when row == 1 => 2, _ => 3 }, _ => ((n, 2)) switch { (0, 2) => 4, _ => 5 } }; }")]
  public void Tuple_IsTestedByPart(string members) => AgreesWithDotNet(members);

  /// <summary>Tuples, test design 2: every part is evaluated once, from the left and before the first test.</summary>
  [TestCase("private static int _calls; private static int Next(int n) => _calls = _calls * 10 + n; public static int F(int n) { _calls = 0; var r = (Next(1), Next(2)) switch { (5, 6) => 1, (1, 12) => 2, _ => 3 }; return r * 100000 + _calls + n; }")]
  [TestCase("public static int F(int n) { int[] a = [0, 1, 2]; return (n > 5, a[n]) switch { (true, _) => 1, (_, 1) => 2, _ => 3 }; }")]
  [TestCase("public static int F(int n) { var x = n; return (n, x++, n + 1) switch { (1, 1, 2) => 10, (_, 3, _) => 20, _ => 30 } + x; }")]
  [TestCase("public static int F(int n) { var x = n; return (x, 5) switch { (1, 5) when (x = 7) > n => 1 + x, (7, _) => 2, _ => 3 }; }")]
  [TestCase("private static int _n; private static bool Move() { ++_n; return false; } public static int F(int n) { _n = n; return (_n, 5) switch { (0, 5) when Move() => 1, (0, _) => 2, (1, 5) => 3, _ => 4 }; }")]
  [TestCase("private sealed class C { public int W; public int H; } public static int F(int n) { var c = new C { W = 320, H = 200 + n }; if ((c.W, c.H) is (320, 200) or (320, 201)) return 1; return (c.W, c.H) switch { (320, 202) => 2, _ => 3 }; }")]
  [TestCase("private ref struct R(int n) { private int _p = n; public int Next() => ++_p; } public static int F(int n) { var r = new R(n); return (r.Next(), r.Next()) switch { (1, 2) => 1, (2, 3) => 2, _ => r.Next() }; }")]
  public void Tuple_IsEvaluatedFirst(string members) => AgreesWithDotNet(members);

  /// <summary>Tuples, test design 3: what stays refused.</summary>
  [TestCase("public static int F(int n) { var p = (n, 2); return p switch { (1, 2) => 1, _ => 2 }; }", "a pattern on Tuple_i32_i32")]
  [TestCase("private static int G(int n) => n; public static bool F(int n) => n > 1 && (G(n), 2) is (2, 2);", "a part of a tuple with work of its own, tested where it cannot be evaluated in front")]
  [TestCase("public static int F(int n) { var x = n; return (x, x++) switch { (1, 1) => 10, _ => 30 }; }", "a variable in a tuple that another part of it changes")]
  [TestCase("public static bool F(int n) => (n, 2) is (_, _);", "a positional pattern that tests no part of a tuple written in front of it")]
  [TestCase("private static void Deconstruct(this int n, out int a, out int b) { a = n; b = 2; } public static bool F(int n) => n switch { (1, 2) => true, _ => false };", "a positional pattern that tests no part of a tuple written in front of it")]
  [TestCase("public static bool F(int n) => (n, (n, 1)) is (1, (2, 1));", "a pattern on Tuple_i32_i32")]
  [TestCase("public static bool F(int n) { int[] a = [n]; return (a, 1) is (_, 1); }", "a pattern on i32[]")]
  [TestCase("public static int F(int n) => (n, 2) switch { (var x, 2) => x, _ => 1 };", "VarPattern")]
  [TestCase("public static int F(int n) => (n, 2) switch { (1, 2) => 1 };", "a switch expression that does not cover every value")]
  public void Tuple_IsRefused(string members, string construct) => IsRefused(members, construct);

}
