using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>long</c> and <c>ulong</c> as the index and the length of an array (#3098): what the imported module
/// computes and which trap it ends in, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpLongIndexTests {

  /// <summary>The positions of every partition: inside, at both ends, just outside, and where 32 bits would find an element again.</summary>
  private const string Positions = """
    public struct Cell { public int V; public byte W; }
    private static int _n;
    private static int Value() { _n += 7; return _n; }
    private static long L(int k) => k switch { 0 => 0, 1 => 3, 2 => 4, 3 => -1, 4 => 1L << 32, 5 => (1L << 32) + 1, 6 => int.MaxValue, 7 => 1L << 31, 8 => int.MinValue, 9 => long.MinValue, 10 => long.MaxValue, 11 => uint.MaxValue, _ => 1 };
    private static ulong U(int k) => k switch { 0 => 0, 1 => 3, 2 => 4, 3 => 1UL << 31, 4 => 1UL << 32, 5 => (1UL << 32) + 1, 6 => int.MaxValue, 7 => long.MaxValue, 8 => 1UL << 63, 9 => (1UL << 63) + 1, 10 => ulong.MaxValue, _ => 1 };
    """;

  private static readonly int[] _every = [.. Enumerable.Range(0, 13)];

  private static IrModule AgreesWithDotNet(string members, params int[] starts) {
    var source = $"public static class Snippet {{ {Positions} {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var start in starts) {
      var call = new PrototypeCall("F", [start]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1 to 3: every access, at every position, in and out of <c>checked</c>.</summary>
  [TestCase("return a[I(k)];"), TestCase("a[I(k)] = 9; return a[0] * 100 + a[3];"), TestCase("a[I(k)]++; return a[0] * 100 + a[3];"), TestCase("return a[I(k)]-- * 10 + a[3];"), TestCase("a[I(k)] += 5; return a[0] * 100 + a[3];")]
  [TestCase("a[I(k)] = a[I(k)] + 1; return a[0] * 100 + a[3];"), TestCase("return checked(a[I(k)] + 1);"), TestCase("checked { a[I(k)] *= 2; } return a[0] * 100 + a[3];")]
  [TestCase("return a?[I(k)] ?? -5;"), TestCase("a = k == 1 ? null : a; return a?[I(k)] ?? -5;")]
  [TestCase("var c = new Cell[4]; c[I(k)].V = 6; return c[0].V * 10 + c[3].V;"), TestCase("var c = new Cell[4]; c[I(k)].V += 6; return c[0].V * 10 + c[3].V + c[I(k)].V;")]
  [TestCase("int[][] r = [[1, 2], [3], [4, 5], [6]]; return r[I(k)][0];"), TestCase("return T[I(k)];")]
  public void Element_IsTheOneOfDotNet(string body) {
    foreach (var name in new[] { "L", "U" })
      AgreesWithDotNet($"private static readonly byte[] T = {{ 8, 6, 4, 2 }}; public static int F(int k) {{ int[] a = {{ 1, 2, 3, 4 }}; {body.Replace("I(k)", name + "(k)")} }}", _every);
  }

  /// <summary>Test design 3: the value of an assignment is evaluated before an index outside the array traps, and after one that exceeds <c>long</c> does.</summary>
  [TestCase("L"), TestCase("U")]
  public void Trap_ComesWhereDotNetHasIt(string name)
    => AgreesWithDotNet($"public static int F(int k) {{ _n = 0; int[] a = {{ 1, 2, 3, 4 }}; try {{ a[{name}(k)] = Value(); }} catch (System.IndexOutOfRangeException) {{ return _n + 1; }} catch (System.OverflowException) {{ return _n + 2; }} return _n; }}", _every);

  /// <summary>Test design 4: lengths; those that would be allocated in full stay small.</summary>
  [TestCase("k switch { 0 => 0L, 1 => 1L, 2 => 300L, 3 => -1L, 4 => 1L << 32, 5 => (1L << 32) + 1, 6 => 1L << 31, 7 => long.MinValue, _ => long.MaxValue }")]
  [TestCase("k switch { 0 => 0UL, 1 => 1UL, 2 => 300UL, 3 => 1UL << 63, 4 => 1UL << 32, 5 => (1UL << 32) + 1, 6 => 1UL << 31, 7 => (1UL << 63) + 1, _ => ulong.MaxValue }")]
  [TestCase("(long)k * k - 1"), TestCase("((long)k * 3 + 7) / 8"), TestCase("(long)k << 40")]
  public void Length_IsTheOneOfDotNet(string length)
    => AgreesWithDotNet($"public static int F(int k) {{ var a = new byte[{length}]; var c = new Cell[{length}]; unchecked {{ return a.Length + new int[{length}].Length + c.Length; }} }}", [.. Enumerable.Range(0, 9)]);

  /// <summary>Test design 5: a value that fits is converted and nothing else, one that is not negative is compared as it is.</summary>
  [TestCase("return a[(long)k & 3];"), TestCase("return a[(ulong)k & 3];"), TestCase("return a[2L];"), TestCase("var s = 0; for (var i = 0L; i < a.Length; ++i) s += a[i]; return s;")]
  [TestCase("return new byte[(long)(byte)k * 8].Length;")]
  public void KnownInterval_NeedsNoCheck(string body) {
    var module = AgreesWithDotNet($"public static int F(int k) {{ int[] a = {{ 1, 2, 3, 4 }}; {body} }}", 0, 1, 2, 3, 255);
    Assert.That(Conversions(module), Is.All.EqualTo("Wrap(i32)"));
  }

  [TestCase("a[L(k)]", "Wrap(Min(Wrap(u64)))"), TestCase("a[(long)k * k & long.MaxValue]", "Wrap(Min(i64))"), TestCase("a[U(k)]", "Wrap(Min(Trap(i64)))"), TestCase("a[U(k) >> 1]", "Wrap(Min(u64))")]
  [TestCase("new int[L(k)].Length", "Trap(i32)"), TestCase("new int[U(k)].Length", "Trap(i32)")]
  public void Form_FollowsWhatIsKnown(string expression, string form)
    => Assert.That(Conversions(AgreesWithDotNet($"public static int F(int k) {{ int[] a = {{ 1, 2, 3, 4 }}; return {expression}; }}", 0, 1, 12)), Does.Contain(form));

  /// <summary>The conversions of the index or length of every array of <c>F</c>, each by its form.</summary>
  private static string[] Conversions(IrModule module)
    => [.. Statements(module.Functions.Single(function => function.Name == "F").Body).SelectMany(IrTree.Nodes).Select(expression => expression switch {
      IrArrayLoad load => Form(load.Index),
      IrNewArray creation => Form(creation.Length),
      _ => ""
    }).Where(form => form.Length > 0)];

  private static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement => IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  private static string Form(IrExpr index) => index switch {
    IrConvert { Operand: IrIntrinsic { Op: IrIntrinsicOp.Min } least } => $"Wrap(Min({(least.Arguments[0] is IrConvert { Type.Bits: 64, Operand.Type.Bits: 64 } inner ? $"{inner.Contract}({inner.Type})" : $"{least.Type}")}))",
    IrConvert conversion => $"{conversion.Contract}({conversion.Type})",
    _ => ""
  };

  /// <summary>Test design 6.</summary>
  [TestCase("private static readonly byte[,] T = { { 1 } }; public static int F(ulong i) => T[0, i];", "u64")]
  [TestCase("public static unsafe int F(int[] a, long i) { fixed (int* p = &a[i]) return *p; }", "i64")]
  public void WhatIsLeftOut_IsRefusedByName(string members, string type)
    => Assert.That(CSharpFrontend.Import([new CSharpSource("Snippet.cs", $"public static class Snippet {{ {members} }}")]).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"an array index or length of the type {type}"));

}
