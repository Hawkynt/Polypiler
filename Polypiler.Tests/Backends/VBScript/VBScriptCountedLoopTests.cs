using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Counted loops as <c>For … Next</c> in VBScript (#3466): which loops are, what is written for them, and
/// that cscript computes what the interpreter of the IR does. The cases of a table are one script.
/// </summary>
[TestFixture]
public sealed class VBScriptCountedLoopTests {

  /// <summary>A function <c>int F(int[] a, int n)</c> of the C# source.</summary>
  /// <param name="Name">Its name without <c>Loop</c>, as VBScript reserves words such as <c>While</c>.</param>
  /// <param name="Body">Its statements; <c>s</c> is 1 before them and the result after them.</param>
  /// <param name="Head">The head of the loop in the script, or <see langword="null"/> where it stays a <c>Do While</c>.</param>
  public sealed record Case(string Name, string Body, string? Head) {

    /// <inheritdoc/>
    public override string ToString() => this.Name;

  }

  private static readonly Case[] _cases = [
    // Test design 1: each row of the table.
    new("Up", "for (var i = 0; i < a.Length; ++i) s = s * 3 + a[i];", "For i = 0 To UBound(a)"),
    new("UpTo", "for (var i = 0; i <= a.Length - 2; i++) s = s * 3 + a[i] - a[i + 1];", "For i = 0 To UBound(a) - 1"),
    new("UpBelow", "for (var i = 0; i < a.Length - 2; i++) s = s * 3 + a[i + 2];", "For i = 0 To UBound(a) - 2"),
    new("UpPast", "for (var i = 0; i < a.Length + 3; i++) s = s * 3 + i;", "For i = 0 To UBound(a) + 3"),
    new("UpAll", "for (var i = 0; i <= a.Length; i++) s = s * 3 + i;", "For i = 0 To UBound(a) + 1"),
    new("ByTwo", "for (var i = 1; i < a.Length; i += 2) s = s * 3 + a[i];", "For i = 1 To UBound(a) Step 2"),
    new("Down", "for (var i = a.Length - 1; i >= 0; --i) s = s * 3 + a[i];", "For i = ply_i32(CDbl((UBound(a) + 1)) - CDbl(1)) To 0 Step -1"),
    new("DownByThree", "for (var i = a.Length - 1; i > 0; i -= 3) s = s * 3 + a[i];", " To 1 Step -3"),
    new("Fixed", "for (var i = 0; i < 64; ++i) s = s * 3 + i;", "For i = 0 To 63"),
    new("Half", "for (var i = 0; i < a.Length / 2; ++i) s = s * 3 + a[2 * i];", "For i = 0 To ply_div32((UBound(a) + 1), 2) - 1"),
    new("Shifted", "for (var i = 0; i < a.Length >> 1; ++i) s = s * 3 + a[2 * i];", "For i = 0 To "),
    new("Twice", "for (var i = 0; i < a.Length * 2; ++i) s = s * 3 + i;", "For i = 0 To "),
    new("OfText", "var t = \"abc\"; for (var i = 0; i < t.Length; ++i) s = s * 3 + t[i];", "For i = 0 To Len(t) - 1"),
    new("OfView", "Span<int> v = a; for (var i = 0; i < v.Length; ++i) s = s * 3 + v[i];", "For i = 0 To v.Length - 1"),
    new("OfViewed", "Span<int> v = a; for (var i = 0; i < a.Length; ++i) { v[i] = i; s = s * 3 + a[i]; }", "For i = 0 To a.Length - 1"),
    // Test design 2: the types of the counter.
    new("Unsigned", "for (var i = 3u; i < 9u; ++i) s = s * 3 + (int)i;", "For i = 3 To 8"),
    new("UnsignedDown", "for (var i = 9u; i > 3u; --i) s = s * 3 + (int)i;", "For i = 9 To 4 Step -1"),
    new("UnsignedFar", "for (var i = 2999999998u; i < 3000000000u; ++i) s = s * 3 + (int)(i & 7);", "For i = CDbl(2999999998.0) To 2999999999.0"),
    new("Real", "for (var i = 0.25; i <= 3.5; i += 0.5) s = s * 3 + (int)(i * 4);", "For i = 0.25 To 3.5 Step 0.5"),
    new("RealWhole", "for (var i = 0.0; i < a.Length; ++i) s = s * 3 + (int)i;", "For i = 0.0 To UBound(a)"),
    new("RealSum", "double m = a.Length; for (var i = m - 1; i > 0.0; --i) s = s * 3 + (int)i;", "To 1 Step -1"),
    new("RealBroken", "for (var i = 0.0; i < 3.5; ++i) s = s * 3 + (int)i;", null),
    new("RealStart", "for (var i = 0.5; i < 3.0; ++i) s = s * 3 + (int)i;", null),
    new("RealStep", "for (var i = 0.0; i < 3.0; i += 0.75) s = s * 3 + (int)(i * 4);", null),
    new("Byte", "for (byte i = 9; i < 13; ++i) s = s * 3 + i;", null),
    new("Long", "for (var i = 9L; i < 13L; ++i) s = s * 3 + (int)i;", null),
    new("Doubled", "for (var i = 1; i < 100; i *= 2) s = s * 3 + i;", null),
    new("NotEqual", "for (var i = 1; i != 5; ++i) s = s * 3 + i;", null),
    // Test design 3: the jumps.
    new("Jumps", """
      for (var i = 0; i < a.Length; ++i) {
        if (a[i] < 0) continue;
        for (var k = 0; k < 9; ++k) { if (k == a[i]) break; s += k; }
        switch (a[i]) { case 7: continue; case 9: s *= 5; break; default: ++s; break; }
        if (s > 90000) break;
        s = s * 3 + i;
      }
      """, "For i = 0 To UBound(a)"),
    new("While", "var i = 0; while (i < a.Length) { for (var k = 0; k < 4; ++k) { if (k == a[i]) continue; s = s * 3 + k; } i++; }", "For i = 0 To UBound(a)"),
    new("FinallyInside", "for (var i = 0; i < a.Length; ++i) { try { if (a[i] == 7) continue; if (a[i] == 9) break; s += a[i]; } finally { s = s * 3 + i; } }", "For i = 0 To UBound(a)"),
    new("Returned", "for (var i = 0; i < a.Length; ++i) { if (a[i] == 7) return i; }", "For i = 0 To UBound(a)"),
    // Test design 4 and 5: the ends of the type.
    new("Below", "for (var i = 0; i < n; ++i) { s += i; if (i == 7) break; }", "For i = 0 To n - 1.0"),
    new("Above", "for (var i = 0; i > n; --i) { s += i; if (i == -7) break; }", "For i = 0 To n + 1 Step -1"),
    new("Halved", "var m = n / 2; for (var i = 0; i < m; ++i) { s += i; if (i == 7) break; }", "For i = 0 To m - 1"),
    new("Lowered", "for (var i = 0; i < n - 2; ++i) { s += i; if (i == 7) break; }", "For i = 0 To ply_i32(CDbl(n) - CDbl(2)) - 1.0"),
    new("NearTheEnd", "for (var i = 2147483640; i <= 2147483646; ++i) s = s * 3 + i;", "For i = 2147483640 To 2147483646"),
    new("AtTheEnd", "for (var i = 2147483645; i <= n; ++i) { if (++s == 9) break; }", null),
    new("OverTheEnd", "for (var i = 2147483645; i < 2147483647; i += 5) { if (++s == 9) break; }", null),
    new("UnderTheEnd", "for (var i = -2147483645; i > -2147483648; i -= 5) { if (++s == 9) break; }", null),
    new("DownToTheEnd", "for (var i = -2147483645; i >= -2147483647; --i) s = s * 3 + (i & 7);", "For i = -2147483645 To -2147483647 Step -1"),
    new("ByFour", "for (var i = 0; i < n; i += 4) { if (++s == 9) break; }", null),
    // Test design 6: a bound or a variable that something else changes.
    new("BoundWritten", "var m = a.Length; for (var i = 0; i < m; ++i) { m -= 1; ++s; }", null),
    new("BoundInChoice", "var m = a.Length; for (var i = 0; i < m; ++i) s += a[i] > 3 ? (m = m - 1) : 1;", null),
    new("BoundInSwitch", "var m = a.Length; for (var i = 0; i < m; ++i) s += a[i] switch { 7 => m = 1, 5 => (m = m - 1) + a[0], _ => 2 };", null),
    new("ArrayReplaced", "for (var i = 0; i < a.Length; ++i) { if (a.Length > 3) a = new int[3]; ++s; }", null),
    new("CounterWritten", "for (var i = 0; i < a.Length; ++i) { if (a[i] == 7) ++i; s += a.Length; }", null),
    new("OfItself", "for (var i = 0; i < a.Length - i; ++i) s += a[i];", null),
    new("BoundCaptured", "var m = a.Length; Action f = () => m = 2; for (var i = 0; i < m; ++i) { ++s; if (i == 1) f(); }", null),
    new("CounterCaptured", "Func<int> f = () => 0; for (var i = 0; i < a.Length; ++i) { if (i == 1) f = () => i; } s = f();", null),
    new("OfCall", "for (var i = 0; i < Count(s); ++i) ++s;", null),
    new("Skipped", "var k = 0; var i = 0; while (i < a.Length) { s += a[i]; if (s > 9 && ++k < 3) continue; i++; }", null),
    new("OtherStep", "var k = 0; var i = 0; while (i < a.Length) { if (k > 4) break; s += a[i]; k++; }", null),
    new("NoTest", "var i = 0; while (true) { if (i > 4) break; s += i; i++; }", null),
    // Test design 7: the counter after its loop.
    new("After", "int i; for (i = 0; i < a.Length; i += 2) s += a[i]; s = s * 100 + i;", "For i = 0 To UBound(a) Step 2"),
    new("AfterBreak", "int i; for (i = 0; i < a.Length; ++i) if (a[i] == 7) break; s = s * 100 + i;", "For i = 0 To UBound(a)"),
    new("AfterNone", "var i = 5; for (; i < 3; ++i) s += 1; s = s * 100 + i;", "For i = 5 To 2"),
    new("Afterwards", "int i; for (i = a.Length - 1; i >= 0; --i) s += a[i]; s = s * 100 + i;", "To 0 Step -1"),
    // Test design 8: under On Error Resume Next.
    new("InTry", "try { for (var i = 0; i < 4; ++i) s = s * 3 + a[i]; } catch (Exception) { s = -s; }", null),
    new("InCatch", "try { s = a[-1]; } catch (Exception) { for (var i = 0; i < 4; ++i) s = s * 3 + i; }", "For i = 0 To 3")
  ];

  private static readonly int[][] _arrays = [[5, -1, 7, 2, 9, 4, 1], [8, 3], []];
  private static readonly int[] _numbers = [int.MinValue, int.MinValue + 1, -1, 0, 4, int.MaxValue];

  private static IrModule Module() => ImportCSharpRaw("using System; public static class T { static int Count(int s) { return s < 9 ? 3 : 1; } "
    + string.Concat(_cases.Select(test => $"public static int Loop{test.Name}(int[] a, int n) {{ var s = 1; {test.Body} return s; }}\n")) + "}");

  private static string Body(string script, string function) => script.Split($"Function {function}(")[1].Split("End Function")[0];

  [Test]
  public void EachLoop_IsWhatTheTableSays() {
    var script = LegalizedEmit(Module());
    Assert.Multiple(() => {
      foreach (var test in _cases)
        Assert.That(Body(script, "Loop" + test.Name), test.Head is null ? Does.Contain("Do While").And.Not.Match("For i(_[0-9]+)? =") : Does.Match(Pattern(test.Head)).And.Not.Match("Do While .*[^a-z]i[^a-z]"), test.Name);
    });
  }

  /// <summary>The head as a line of the script, whose variables may be numbered.</summary>
  private static string Pattern(string head)
    => (head.StartsWith("For", StringComparison.Ordinal) ? "\n *" : "") + System.Text.RegularExpressions.Regex.Escape(head).Replace("For\\ i\\ ", "For\\ i(_[0-9]+)?\\ ") + (head.EndsWith(' ') ? "" : "\n");

  [Test]
  [Category("EndToEnd")]
  public void EachLoop_ComputesWhatTheInterpreterDoes() {
    var module = Module();
    var calls = _cases.SelectMany(test => test.Body.Contains(" n", StringComparison.Ordinal) || test.Body.Contains("(n", StringComparison.Ordinal)
      ? _numbers.Select(n => (test.Name, Array: Array.Empty<int>(), Number: n))
      : _arrays.Select(a => (test.Name, Array: a, Number: 0))).ToList();
    var expected = calls.Select(call => {
      try {
        return $"{call.Name} {IrInterpreter.Call(module, "Loop" + call.Name, [call.Array.ToArray(), call.Number])}";
      } catch (Exception exception) when (exception is IrTrapException or IrException) {
        return $"{call.Name} error";
      }
    }).ToList();
    var driver = "Sub Answer(ByVal name, ByVal a, ByVal n)\n  Dim r\n  On Error Resume Next\n  Select Case name\n"
      + string.Concat(_cases.Select(test => $"    Case \"{test.Name}\" r = Loop{test.Name}(a, n)\n"))
      + "  End Select\n  If Err.Number <> 0 Then r = \"error\"\n  WScript.Echo name & \" \" & test_fmt(r)\nEnd Sub\n"
      + string.Concat(calls.Select(call => $"Answer \"{call.Name}\", Array({string.Join(", ", call.Array)}), {(call.Number == int.MinValue ? "CLng(-2147483647) - 1" : call.Number)}\n"));
    Assert.That(RunLines(LegalizedEmit(module), driver), Is.EqualTo(expected));
  }

  [Test]
  public void TheJumps_AreThoseOfFor() {
    var body = Body(LegalizedEmit(Module()), "LoopJumps");
    Assert.That(body, Does.Contain("Exit For").And.Contain("Loop Until True").And.Not.Contain("ply_brk"));
  }

  /// <summary>An array that is null is met by the head of the loop, as by the test before.</summary>
  [Test]
  [Category("EndToEnd")]
  public void ANullArray_RaisesAnError() {
    var module = ImportCSharpRaw("using System; public static class T { static int G(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s += 1; return s; } public static int F(int n) { int[] none = n > 0 ? new int[n] : null; int r; try { r = G(none); } catch (Exception) { r = -5; } return r; } }");
    var script = LegalizedEmit(module);
    Assert.That(script, Does.Contain("To UBound(a)\n"));
    Assert.That(RunLines(script, "WScript.Echo F(0)\nWScript.Echo F(2)"), Is.EqualTo(new[] { "-5", "2" }));
  }

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrFor Loop(IrExpr bound, params IrStmt[] body) => new(Bin(IrBinaryOp.LessOrEqual, R(_i), bound), new IrBlock(body), new IrBlock([new IrAssign(_i, Plus(R(_i), I(1)))]));

  private static string Written(params IrStmt[] body) => Emit(new IrModule("M", [Function("f", IrType.I32, [_n], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]));

  /// <summary>A write inside a block value of the body changes the bound: a backend that writes the block value keeps the Do While, one that does not refuses the module.</summary>
  [Test]
  public void AWriteInABlockValue_ChangesTheBound() {
    var lowered = new IrBlockValue(new IrBlock([new IrAssign(_k, Bin(IrBinaryOp.Subtract, R(_k), I(1)))]), R(_k));
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], [new IrDeclare(_s, I(0)), new IrDeclare(_k, I(6)), new IrDeclare(_i, I(0)), Loop(R(_k), new IrAssign(_s, Plus(R(_s), lowered))), new IrReturn(R(_s))])]);
    try {
      Assert.That(Emit(module), Does.Contain("Do While").And.Not.Contain("For i"));
    } catch (ArgumentException refused) {
      Assert.That(refused.Message, Does.Contain("IrBlockValue"));
    }
  }

  /// <summary>Declarations between the variable and its loop stand before the For, where the first value is a constant.</summary>
  [Test]
  public void DeclarationsBetween_StandBeforeTheFor() {
    var add = new IrAssign(_s, Plus(R(_s), R(_i)));
    IrStmt[] Between(IrExpr first, IrExpr bound) => [new IrDeclare(_i, first), new IrDeclare(_k, bound), Loop(R(_k), add)];
    Assert.That(Written(Between(I(2), I(9))), Does.Contain("  k = 9\n  For i = 2 To k\n"));
    Assert.That(Written(Between(R(_n), I(9))), Does.Contain("Do While"));
    Assert.That(Written(Between(I(2), Bin(IrBinaryOp.Remainder, R(_i), I(5)))), Does.Contain("Do While"));
  }

  /// <summary>A variable that is declared without a value, or not right before the loop, is no counter; a step in the IR's own node is one.</summary>
  [Test]
  public void TheStart_IsTheDeclarationBeforeTheLoop() {
    var add = new IrAssign(_s, Plus(R(_s), R(_i)));
    Assert.That(Written(new IrDeclare(_i, I(0)), new IrAssign(_s, I(3)), Loop(I(4), add)), Does.Contain("Do While"));
    Assert.That(Written(new IrDeclare(_i, I(0))), Does.Not.Contain("For i"));
    var stepped = Loop(I(4), add) with { Step = new IrBlock([new IrExprStmt(new IrStep(R(_i), true, false, false))]) };
    Assert.That(Written(new IrDeclare(_i, I(0)), stepped), Does.Contain("For i = 0 To 4\n"));
    Assert.That(Written(new IrDeclare(_i, I(0)), stepped with { Step = new IrBlock([new IrExprStmt(new IrStep(R(_i), true, false, true))]) }), Does.Contain("Do While"));
    Assert.That(Written(new IrDeclare(_i, I(0)), Loop(I(4), add) with { Step = new IrBlock([new IrAssign(_i, Plus(R(_i), I(0)))]) }), Does.Contain("Do While"));
    foreach (var other in new IrStmt[] { new IrExprStmt(new IrStep(R(_n), true, false, false)), new IrAssign(_i, Plus(R(_n), I(1))), new IrAssign(_n, Plus(R(_i), I(1))) })
      Assert.That(Written(new IrDeclare(_i, I(0)), Loop(I(4), add) with { Step = new IrBlock([other]) }), Does.Contain("Do While"));
  }

}
