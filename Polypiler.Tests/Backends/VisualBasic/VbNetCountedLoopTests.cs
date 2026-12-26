using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Backends.VisualBasic.Net;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Counted loops as <c>For … Next</c> in Visual Basic .NET (#3536): which loops are, what is written for
/// them, and that they compute what the interpreter of the IR does, compiled by Roslyn with integer checks
/// removed and on.
/// </summary>
[TestFixture]
internal sealed class VbNetCountedLoopTests {

  private static readonly int[] _some = [5, -1, 7, 2, 9, 4, 1];

  private static IrModule Imported(string methods) => PrototypeFixture.Import("Loops.cs", "using System; public static class Loops { " + methods + " }");

  /// <summary>Translates methods, compares every call of <c>F</c> with the interpreter, and gives the file for checks removed.</summary>
  private static string Agrees(string methods, params object[][] calls) {
    var module = Imported(methods);
    var written = "";
    foreach (var removed in new[] { false, true }) {
      var translation = VbNetFixtures.Translate(module, VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removed });
      Assert.That(translation.Problems, Is.Empty);
      written = translation.Source!;
      var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(written, null, removed), "F");
      foreach (var arguments in calls) {
        var call = new PrototypeCall("F", arguments);
        Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{written}");
      }
    }

    return written;
  }

  /// <summary>Test design 1 and 4: each row of the table, bounds of 0 and beside the start included.</summary>
  [TestCase("for (var i = 0; i < a.Length; ++i) s = s * 3 + a[i];", "For i As Integer = 0 To a.Length - 1\n")]
  [TestCase("for (var i = 0; i <= a.Length - 2; i++) s = s * 3 + a[i] - a[i + 1];", "For i As Integer = 0 To a.Length - 2\n")]
  [TestCase("for (var i = 0; i < a.Length - 2; i++) s = s * 3 + a[i + 2];", "For i As Integer = 0 To a.Length - 3\n")]
  [TestCase("for (var i = 0; i < a.Length + 1; i++) s = s * 3 + i;", "For i As Integer = 0 To a.Length\n")]
  [TestCase("for (var i = 0; i < a.Length + 3; i++) s = s * 3 + i;", "For i As Integer = 0 To a.Length + 2\n")]
  [TestCase("for (var i = 1; i < a.Length; i += 2) s = s * 3 + a[i];", "For i As Integer = 1 To a.Length - 1 Step 2\n")]
  [TestCase("for (var i = a.Length - 1; i >= 0; --i) s = s * 3 + a[i];", "For i As Integer = a.Length - 1 To 0 Step -1\n")]
  [TestCase("for (var i = a.Length - 1; i > 0; i -= 3) s = s * 3 + a[i];", "For i As Integer = a.Length - 1 To 1 Step -3\n")]
  [TestCase("for (var i = 0; i < 64; ++i) s = s * 3 + i;", "For i As Integer = 0 To 63\n")]
  [TestCase("for (var i = 0; i < 0; ++i) s = s * 3 + i;", "")]
  [TestCase("for (var i = 0; i < a.Length / 2; ++i) s = s * 3 + a[2 * i];", "")]
  [TestCase("for (var i = 0; i < a.Length * 2; ++i) s = s * 3 + i;", "")]
  [TestCase("for (var i = 0; i < a.Length >> 1; ++i) s = s * 3 + a[2 * i];", "")]
  public void EachRow_IsFor(string loop, string expected)
    => Assert.That(Agrees($"public static int F(int[] a) {{ var s = 1; {loop} return s; }}", [_some], [Array.Empty<int>()], [new[] { 8 }], [new[] { 8, 3 }]), Does.Contain(expected));

  /// <summary>Test design 2: the types of the variable.</summary>
  [TestCase("ulong s = 1; for (var i = 0L; i < 5000000000L; i += 1000000000L) s = s * 3 + (ulong)i; return s;", "For i As Long = 0L To 4999999999L Step 1000000000L\n")]
  [TestCase("ulong s = 1; for (var i = 3u; i < 9u; ++i) s = s * 3 + i; return s;", "For i As UInteger = 3UI To 8UI\n")]
  [TestCase("ulong s = 1; for (var i = 3ul; i <= 9ul; i += 4) s = s * 3 + i; return s;", "For i As ULong = 3UL To 9UL Step 4UL\n")]
  public void EveryIntegerOf32And64Bits_IsFor(string body, string expected) => Assert.That(Agrees($"public static ulong F() {{ {body} }}", [[]]), Does.Contain(expected));

  /// <summary>Test design 2: an unsigned variable that counts down, a byte and a floating-point number stay as they are.</summary>
  [TestCase("ulong s = 1; for (var i = 9u; i > 3u; --i) s = s * 3 + i; return s;")]
  [TestCase("ulong s = 1; for (byte i = 9; i < 13; ++i) s = s * 3 + i; return s;")]
  [TestCase("ulong s = 1; for (var i = 0.0; i < 3.5; ++i) s = s * 3 + (ulong)i; return s;")]
  [TestCase("ulong s = 1; for (var i = 1; i < 100; i *= 2) s = s * 3 + (ulong)i; return s;")]
  [TestCase("ulong s = 1; for (var i = 1; i != 5; ++i) s = s * 3 + (ulong)i; return s;")]
  public void AnyOther_StaysDoWhile(string body) => Assert.That(Agrees($"public static ulong F() {{ {body} }}", [[]]), Does.Contain("Do While").And.Not.Contain("For i"));

  /// <summary>Test design 3: what leaves a loop and goes on with it, without a label; two loops with one name.</summary>
  [Test]
  public void Jumps_AreThoseOfFor() {
    var source = Agrees("""
      public static int F(int[] a) {
        var s = 1;
        for (var i = 0; i < a.Length; ++i) {
          if (a[i] < 0) continue;
          for (var k = 0; k < 9; ++k) { if (k == a[i]) break; s += k; }
          switch (a[i]) { case 7: continue; case 9: s *= 5; break; default: ++s; break; }
          s = s * 3 + i;
        }
        for (var i = 0; i < a.Length; ++i) { if (a[i] == 9) break; s = s * 7 + a[i]; }
        return s;
      }
      """, [_some], [Array.Empty<int>()]);
    Assert.That(source, Does.Contain("Continue For").And.Contain("Exit For").And.Not.Contain("GoTo").And.Not.Contain("Do While"));
  }

  /// <summary>Test design 3: a while loop that steps at its end is the same loop; a continue of a loop inside it is none of its own.</summary>
  [Test]
  public void AWhileThatStepsAtItsEnd_IsFor()
    => Assert.That(Agrees("public static int F(int[] a) { var s = 0; var i = 0; while (i < a.Length) { for (var k = 0; k < 4; ++k) { if (k == a[i]) continue; s = s * 3 + k; } i++; } return s; }", [_some]),
      Does.Contain("For i As Integer = 0 To a.Length - 1\n").And.Contain("Continue For").And.Not.Contain("Do While"));

  /// <summary>Test design 4 and 5: the ends of the type. A parameter may be the smallest integer, which one less than turns into the largest.</summary>
  [Test]
  public void TheEndsOfTheType_AreKept() {
    object[][] calls = [[int.MinValue], [int.MinValue + 1], [-1], [0], [4], [int.MaxValue]];
    Assert.That(Agrees("public static int F(int n) { var s = 0; for (var i = 0; i < n; ++i) { s += i; if (i == 7) break; } return s; }", calls), Does.Contain("Do While i < n"));
    Assert.That(Agrees("public static int F(int n) { var s = 0; for (var i = 0; i <= n; ++i) { s += i; if (i == 7) break; } return s; }", calls), Does.Contain("For i As Integer = 0 To n\n"));
    Assert.That(Agrees("public static int F(int n) { var s = 0; for (var i = 0; i > n; --i) { s += i; if (i == -7) break; } return s; }", calls), Does.Contain("Do While i > n"));
    Assert.That(Agrees("public static int F(int n) { var s = 0; for (var i = int.MaxValue - 2; i <= n; ++i) { if (++s == 9) break; } return s; }", calls), Does.Contain("For i As Integer = 2147483645 To n\n"));
    Assert.That(Agrees("public static int F(int n) { var s = 0; var m = n / 2; for (var i = 0; i < m; ++i) { s += i; if (i == 7) break; } return s; }", calls), Does.Contain("For i As Integer = 0 To m - 1\n"));
  }

  /// <summary>Test design 6: a bound or a variable that something else changes or reads.</summary>
  [TestCase("var n = a.Length; for (var i = 0; i < n; ++i) { n -= 1; ++s; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { if (a.Length > 3) a = new int[3]; ++s; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { if (a[i] == 7) ++i; s += a[0]; }")]
  [TestCase("for (var i = 0; i < a.Length - i; ++i) s += a[i];")]
  [TestCase("var n = a.Length; Action f = () => n = 2; for (var i = 0; i < n; ++i) { ++s; if (i == 1) f(); }")]
  [TestCase("var i = 0; for (; i < a.Length; ++i) { if (a[i] == 7) break; } s = i;")]
  [TestCase("Func<int> f = () => 0; for (var i = 0; i < a.Length; ++i) { if (i == 1) f = () => i; } s = f();")]
  [TestCase("for (var i = 0; i < Count(a); ++i) s += a[i];")]
  [TestCase("var k = 0; var i = 0; while (i < a.Length) { s += a[i]; if (s > 9 && ++k < 3) continue; i++; }")]
  [TestCase("var k = 0; var i = 0; while (i < a.Length) { if (k > 4) break; s += a[i]; k++; }")]
  public void WhateverChanges_StaysDoWhile(string body)
    => Assert.That(Agrees($"static int Count(int[] a) {{ a[0] += 1; return a[0] < 9 ? 3 : 1; }} public static int F(int[] a) {{ var s = 0; {body} return s; }}", [_some], [new[] { 7 }]), Does.Contain("Do While").And.Not.Contain("For i"));

  /// <summary>Test design 1 and 2: the length of a string and of a view, a length as a wider integer, a product of steady variables.</summary>
  [Test]
  public void OtherLengths_AreSteady() {
    Assert.That(Agrees("public static int F(string t) { var s = 0; for (var i = 0; i < t.Length; ++i) s = s * 3 + t[i]; return s; }", [""], ["abc"]), Does.Contain("For i As Integer = 0 To t.Length - 1\n"));
    Assert.That(Agrees("static int G(ReadOnlySpan<int> v) { var s = 0; for (var i = 1; i < v.Length; ++i) s = s * 3 + v[i]; return s; } public static int F(int[] a) { return G(a); }", [_some]), Does.Contain("For i As Integer = 1 To v.Count - 1\n"));
    Assert.That(Agrees("public static long F(int[] a) { var s = 0L; for (var i = 0L; i < a.Length; ++i) s = s * 3 + i; return s; }", [_some]), Does.Contain("For i As Long = 0L To CLng(a.Length) - 1L\n"));
    Assert.That(Agrees("public static int F(int[] a, int n) { var s = 0; for (var i = 0; i <= a.Length * n; ++i) s = s * 3 + i; return s; }", [_some, 2]), Does.Contain("For i As Integer = 0 To a.Length * n\n"));
    Assert.That(Agrees("public static int F(int[] a, int n) { var s = 0; for (var i = 0; i <= a.Length * n; ++i) { s = s * 3 + i; if (n > 0) --n; } return s; }", [_some, 2]), Does.Contain("Do While i <= a.Length * n"));
  }

  /// <summary>Test design 6: a variable a closure reads and nothing writes is as steady as any.</summary>
  [Test]
  public void ABoundAClosureOnlyReads_IsSteady()
    => Assert.That(Agrees("public static int F(int[] a) { var s = 0; var n = a.Length; Func<int> f = () => n; for (var i = 0; i < n; ++i) s += f() + a[i]; return s; }", [_some]), Does.Contain("For i As Integer = 0 To n - 1\n"));

  /// <summary>Test design 7: an array that is null is met where it was.</summary>
  [Test]
  public void ANullArray_ThrowsAsBefore()
    => Assert.That(Agrees("static int G(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s += a[i]; return s; } public static int F(int n) { int[] none = n > 0 ? new int[n] : null; try { return G(none); } catch (NullReferenceException) { return -5; } }", [0], [2]), Does.Contain("To a.Length - 1"));

  private static readonly IrLocal _n = new("n", IrType.I32);
  private static readonly IrLocal _i = new("i", IrType.I32);
  private static readonly IrLocal _k = new("k", IrType.I32);
  private static readonly IrLocal _s = new("s", IrType.I32);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrBinary Plus(IrExpr left, long right) => new(IrBinaryOp.Add, left, Int(right));

  private static IrFor Loop(IrExpr bound, long step, params IrStmt[] body)
    => new(new IrBinary(step > 0 ? IrBinaryOp.LessOrEqual : IrBinaryOp.GreaterOrEqual, Ref(_i), bound), new IrBlock(body), new IrBlock([new IrAssign(_i, Plus(Ref(_i), step))]));

  private static IrModule Module(params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, IrType.I32, [_n], [_i, _s, _k], new IrBlock([new IrDeclare(_s, Int(0)), .. statements, new IrReturn(Ref(_s))]))]);

  private static string Emitted(IrModule module, bool removeIntegerChecks, params int[] calls) {
    var profile = VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };
    var source = VisualBasicEmitter.Emit(module, profile)[0].Content;
    var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile, removeIntegerChecks), "F");
    foreach (var call in calls.Select(argument => new PrototypeCall("F", [argument])))
      Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), source);
    return source;
  }

  /// <summary>Test design 8: with integer checks on, For checks the step after the last pass, which the IR lets wrap around.</summary>
  [TestCase(int.MaxValue - 2L, 2, true, true)]
  [TestCase(int.MaxValue - 1L, 2, false, true)]
  [TestCase(int.MaxValue - 1L, 2, true, false)]
  [TestCase(int.MinValue + 2L, -2, true, true)]
  [TestCase(int.MinValue + 1L, -2, false, true)]
  public void TheStepBeyondTheLastPass_DoesNotOverflow(long bound, int step, bool isFor, bool areChecksOn) {
    var loop = Loop(Int(bound), step, new IrAssign(_s, Plus(Ref(_s), 1)), new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(_s), Int(5)), new IrBlock([new IrBreak()]), null));
    var source = Emitted(Module(new IrDeclare(_i, Int(step > 0 ? bound - 3 : bound + 3)), loop), !areChecksOn, 0);
    Assert.That(source, isFor ? Does.Contain("For i As Integer") : Does.Contain("Do While"));
  }

  /// <summary>Declarations between the variable and its loop stand before the For, where the first value is a constant.</summary>
  [Test]
  public void DeclarationsBetween_StandBeforeTheFor() {
    var add = new IrAssign(_s, new IrBinary(IrBinaryOp.Add, Ref(_s), Ref(_i)));
    IrStmt[] Between(IrExpr first, IrExpr bound) => [new IrDeclare(_i, first), new IrDeclare(_k, bound), Loop(Ref(_k), 1, add)];
    Assert.That(Emitted(Module(Between(Int(2), Plus(Ref(_n), 4))), true, 0, 3), Does.Contain("Dim k As Integer = n + 4\n        For i As Integer = 2 To k\n"));
    Assert.That(Emitted(Module(Between(Ref(_n), Plus(Ref(_n), 4))), true, 0, 3), Does.Contain("Do While i <= k"));
    Assert.That(Emitted(Module(Between(Int(2), Plus(Ref(_i), 4))), true, 0, 3), Does.Contain("Do While i <= k"));
  }

  /// <summary>A block that declares a variable of the same name again does not read the one of the loop.</summary>
  [Test]
  public void AVariableDeclaredAgain_IsNotTheOneOfTheLoop() {
    IrStmt[] once = [new IrDeclare(_i, Int(0)), Loop(Ref(_n), 1, new IrAssign(_s, new IrBinary(IrBinaryOp.Add, Ref(_s), Ref(_i))))];
    var again = Emitted(Module([new IrBlock(once), new IrIf(new IrBinary(IrBinaryOp.Greater, Ref(_n), Int(2)), new IrBlock(once), null), .. once]), true, 0, 3);
    Assert.That(again.Split("For i As Integer").Length - 1 + again.Split("For i2 As Integer").Length - 1, Is.GreaterThanOrEqualTo(3), again);
    Assert.That(Emitted(Module([.. once, new IrIf(new IrBinary(IrBinaryOp.Greater, Ref(_i), Int(2)), new IrBlock([]), null)]), true, 0, 3), Does.Contain("Do While i <= n"));
    Assert.That(Emitted(Module([.. once, new IrBlock([new IrAssign(_s, Ref(_i))])]), true, 0, 3), Does.Contain("Do While i <= n"));
  }

  /// <summary>The text of the node.</summary>
  [Test]
  public void TheNode_IsPrinted() {
    var loop = new VnFor("i", "Integer", new VnLiteral("0"), new VnBinary(new VnName("n"), "-", new VnLiteral("1")), new VnLiteral("4"), [new VnExit("For")]);
    Assert.That(VnPrinter.Print(new VnMethod("Public", "F", [], null, [loop, loop with { Step = null, Body = [] }])), Is.EqualTo("""
          Public Sub F()
              For i As Integer = 0 To n - 1 Step 4
                  Exit For
              Next
              For i As Integer = 0 To n - 1
              Next
          End Sub

      """.ReplaceLineEndings("\n")));
  }

}
