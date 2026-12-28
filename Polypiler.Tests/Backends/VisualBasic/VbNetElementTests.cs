using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Loops over the elements of an array as <c>For Each</c> and comparisons without conversions in Visual
/// Basic .NET (#3551): what is written, and that it computes what the interpreter of the IR does, compiled
/// by Roslyn with integer checks removed and on.
/// </summary>
[TestFixture]
internal sealed class VbNetElementTests {

  private static readonly int[] _some = [5, -1, 7, 2, 9, 4, 1];

  private static string Agrees(IrModule module, VisualBasicProfile profile, params object[][] calls) {
    var written = "";
    foreach (var removed in new[] { false, true }) {
      var translation = VbNetFixtures.Translate(module, profile with { RemoveIntegerChecks = removed });
      Assert.That(translation.Problems, Is.Empty);
      written = translation.Source!;
      var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(written, profile, removed), "F");
      foreach (var arguments in calls) {
        var call = new PrototypeCall("F", arguments);
        Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{written}");
      }
    }

    return written;
  }

  /// <summary>Translates methods, compares every call of <c>F</c> with the interpreter, and gives the file for checks removed.</summary>
  private static string Agrees(string methods, params object[][] calls)
    => Agrees(PrototypeFixture.Import("Elements.cs", "using System; public static class Elements { " + methods + " }"), VisualBasicProfile.VbNetLatest, calls);

  private static string OverInts(string body) => Agrees($"public static int F(int[] a) {{ var s = 1; {body} return s; }}", [_some], [Array.Empty<int>()], [new[] { 8 }]);

  /// <summary>Test design 1, 2 and 4: the shapes of the loop, what leaves it, an element changed before it is reached.</summary>
  [TestCase("foreach (var x in a) s = s * 3 + x;")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[i]; s = s * 3 + x; }")]
  [TestCase("var i = 0; while (i < a.Length) { var x = a[i]; s = s * 3 + x; i++; }")]
  [TestCase("var i = 0; while (i < a.Length) { var x = a[i]; i++; if (x < 0) continue; s = s * 3 + x; }")]
  [TestCase("foreach (var x in a) { if (x < 0) continue; if (x == 9) break; s = s * 3 + x; }")]
  [TestCase("foreach (var x in a) { a[a.Length - 1] += 3; s = s * 3 + x; }")]
  [TestCase("foreach (var each in a) { var x = each; x += 2; s = s * 3 + x; }", "[each]")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[i]; x += 2; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[i]; }")]
  public void AWalkOverAnArray_IsForEach(string loop, string name = "x")
    => Assert.That(OverInts(loop), Does.Contain($"For Each {name} As Integer In a\n").And.Not.Contain("Do While").And.Not.Contain(" To "));

  /// <summary>Test design 4: a loop in a loop, over the array the outer one gives; two loops with one name.</summary>
  [Test]
  public void NestedLoops_AreForEach() {
    var source = Agrees("public static int F(int[] a) { var s = 1; var rows = new[] { a, new[] { 3, 4 }, a }; foreach (var row in rows) foreach (var x in row) { if (x == 2) break; s = s * 3 + x; } foreach (var x in a) s += x; return s; }", [_some], [Array.Empty<int>()]);
    Assert.That(source, Does.Contain("For Each row As Integer() In rows\n").And.Contain("In row\n").And.Contain("In a\n").And.Not.Contain(" To "));
  }

  /// <summary>Test design 3: the types of the elements, and a variable wider than they are.</summary>
  [TestCase("foreach (var x in new byte[] { 0, 127, 128, 255 }) s = s * 3 + x;", "For Each x As Byte In ")]
  [TestCase("foreach (var x in new ushort[] { 0, 65535 }) s = s * 3 + x;", "For Each x As UShort In ")]
  [TestCase("foreach (var x in new[] { 0.5, 2.5 }) s = s * 3 + (int)x;", "For Each x As Double In ")]
  [TestCase("foreach (var x in new[] { \"a\", \"bcd\" }) s = s * 3 + x.Length;", "For Each x As String In ")]
  [TestCase("foreach (int x in new byte[] { 0, 127, 128, 255 }) s = s * 3 + x;", "For Each x As Integer In ")]
  [TestCase("foreach (int x in new sbyte[] { -128, 127 }) s = s * 3 + x;", "For Each x As Integer In ")]
  [TestCase("foreach (uint x in new ushort[] { 0, 65535 }) s = s * 3 + (int)x;", "For Each x As UInteger In ")]
  public void EveryElementType_IsForEach(string loop, string expected) => Assert.That(OverInts(loop), Does.Contain(expected));

  /// <summary>Test design 3: a conversion that is no widening of an integer stays in the body.</summary>
  [TestCase("foreach (double x in new byte[] { 0, 255 }) s = s * 3 + (int)x;")]
  [TestCase("foreach (byte x in new int[] { 0, 257 }) s = s * 3 + x;")]
  [TestCase("foreach (uint x in new sbyte[] { -1, 5 }) s = s * 3 + (int)x;")]
  public void AnyOtherConversion_KeepsTheIndex(string loop) => Assert.That(Unchecked(loop), Does.Not.Contain("For Each"));

  private static string Unchecked(string loop) => OverInts("unchecked { " + loop + " }");

  /// <summary>Test design 5: whatever needs the index, or may see another array.</summary>
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[i]; s = s * 3 + x * i; }")]
  [TestCase("var i = 0; for (; i < a.Length; ++i) { var x = a[i]; if (x == 7) break; s += x; } s += i;")]
  [TestCase("Func<int> f = () => 0; for (var i = 0; i < a.Length; ++i) { var x = a[i]; s += x; if (x == 7) f = () => i; } s += f();")]
  [TestCase("for (var i = 1; i < a.Length; ++i) { var x = a[i]; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i < a.Length; i += 2) { var x = a[i]; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i <= a.Length - 1; ++i) { var x = a[i]; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i < a.Length - 1; ++i) { var x = a[i]; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[i]; s = s * 3 + x; if (x == 7) a = new[] { 1, 2, 3, 4 }; }")]
  [TestCase("Action f = () => a = new[] { 1, 2, 3, 4 }; for (var i = 0; i < a.Length; ++i) { var x = a[i]; s = s * 3 + x; if (x == 7) f(); }")]
  [TestCase("var b = new int[9]; for (var i = 0; i < a.Length; ++i) { var x = b[i]; s = s * 3 + x; b[1] = 4; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { var x = a[0]; s = s * 3 + x; }")]
  [TestCase("for (var i = 0; i < a.Length; ++i) { s = s * 3 + a[i]; }")]
  [TestCase("var i = 0; while (i < a.Length) { var x = a[i]; if (x < 0) { i += 2; continue; } s = s * 3 + x; i++; }")]
  [TestCase("ReadOnlySpan<int> v = a; foreach (var x in v) s = s * 3 + x;")]
  [TestCase("foreach (var c in \"abc\") s = s * 3 + c;")]
  public void AnyOtherLoop_IsWhatItWas(string body) => Assert.That(OverInts(body), Does.Not.Contain("For Each"));

  /// <summary>Test design 4: an element a closure captures is one per pass, by a copy in Visual Basic 9.</summary>
  [TestCase("vbnet/vb16.9")]
  [TestCase("vbnet/vb9")]
  public void ACapturedElement_IsOnePerPass(string profile) {
    var module = PrototypeFixture.Import("Elements.cs", "using System; public static class Elements { public static int F(int[] a) { var s = 1; Func<int> f = () => 0; foreach (var x in a) { if (x == 7) f = () => x; s = s * 3 + f(); } return s; } }");
    Assert.That(Agrees(module, VisualBasicProfile.Parse(profile), [_some]), Does.Contain("For Each "));
  }

  /// <summary>Test design 6: an array that is null is met where it was.</summary>
  [Test]
  public void ANullArray_ThrowsAsBefore()
    => Assert.That(Agrees("static int G(int[] a) { var s = 0; foreach (var x in a) s += x; return s; } public static int F(int n) { int[] none = n > 0 ? new int[n] : null; try { return G(none); } catch (NullReferenceException) { return -5; } }", [0], [2]), Does.Contain("For Each x As Integer In a\n"));

  /// <summary>Test design 1: JavaScript's <c>for … of</c>, which steps right after its read, and a table of the class.</summary>
  [Test]
  public void ALoopOfJavaScriptAndATable_AreForEach() {
    var imported = JavaScriptFrontend.Import("each.mjs", "/** @param {int32[]} a @returns {int32} */ export function F(a) { let s = 1; for (const x of a) { if (x === 9) continue; s = (s * 3 + x) | 0; } return s; }");
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    Assert.That(Agrees(imported.Module!, VisualBasicProfile.VbNetLatest, [_some], [Array.Empty<int>()]), Does.Contain("For Each x As Integer In a\n").And.Contain("Continue For"));
    Assert.That(Agrees("static readonly int[] _t = { 4, 5, 6 }; public static int F(int n) { foreach (var x in _t) n = n * 3 + x; return n; }", [1]), Does.Contain("For Each x As Integer In "));
  }

  /// <summary>Test design 7 and 8: every comparison of narrow integers, with themselves, a constant and a wider one, at the ends of their types.</summary>
  [Test]
  public void AComparisonOfNarrowIntegers_HasNoConversion([Values("==", "!=", "<", "<=", ">", ">=")] string op, [Values("byte", "sbyte", "short", "ushort")] string type) {
    var source = Agrees($$"""
      public static int F(int n, int m) {
        var (p, q) = (unchecked(({{type}})n), unchecked(({{type}})m));
        var s = p {{op}} q ? 1 : 0;
        if (p {{op}} 255) s += 2;
        if (-1 {{op}} q) s += 4;
        if (p {{op}} m) s += 8;
        if (p {{op}} 5000000000L) s += 16;
        return s;
      }
      """, [.. new[] { -32768, -129, -128, -1, 0, 127, 128, 255, 256, 32767, 65535 }.SelectMany(n => new object[][] { [n, n], [n, 255], [n, 0], [-1, n] })]);
    Assert.That(source, Does.Not.Contain("CInt(").And.Not.Contain("CLng("));
  }

  /// <summary>Test design 7 and 8: operands of two types, a conversion that changes the value and one to floating point stay.</summary>
  [TestCase("(short)n == (ushort)m", "CInt(")]
  [TestCase("(uint)(sbyte)n == (uint)m", "CUInt(CInt(")]
  [TestCase("(double)(byte)n == m / 2.0", "CDbl(")]
  public void AnyOtherComparison_KeepsItsConversion(string condition, string expected)
    => Assert.That(Agrees($"public static int F(int n, int m) => unchecked({condition}) ? 1 : 0;", [-1, -1], [255, 255], [-1, 65535], [255, 510]), Does.Contain(expected));

  /// <summary>Test design 9: a sum and a difference with 0; not 0 less a value, nor a floating-point sum, which turns -0.0 into 0.0.</summary>
  [Test]
  public void ASumWithZero_IsItsOtherOperand() {
    var n = new IrLocal("n", IrType.I32);
    var x = new IrLocal("x", IrType.F64);
    IrModule Of(IrType type, IrLocal parameter, IrExpr value) => new("M", [new IrFunction("F", true, type, [parameter], [], new IrBlock([new IrReturn(value)]))]);
    IrBinary Whole(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);
    string Emitted(IrModule module, params object[] arguments) {
      foreach (var removed in new[] { true, false }) {
        var profile = VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removed };
        var source = VisualBasicEmitter.Emit(module, profile)[0].Content;
        var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile, removed), "F");
        foreach (var call in arguments.Select(argument => new PrototypeCall("F", [argument])))
          Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), source);
      }

      return VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)[0].Content;
    }

    var (read, zero) = (new IrLocalRef(n), new IrConst(IrType.I32, 0));
    foreach (var op in new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.AddChecked, IrBinaryOp.SubtractChecked })
      Assert.That(Emitted(Of(IrType.I32, n, Whole(op, read, zero)), int.MinValue, 0, int.MaxValue), Does.Contain("Return n\n"), op.ToString());
    Assert.That(Emitted(Of(IrType.I32, n, Whole(IrBinaryOp.Subtract, zero, read)), 0, 5), Does.Contain("Return 0 - n\n"));
    Assert.That(Emitted(Of(IrType.F64, x, Whole(IrBinaryOp.Add, new IrLocalRef(x), new IrConst(IrType.F64, 0))), -0.0, 1.5), Does.Contain("Return x + 0.0\n"));
  }

  /// <summary>The part of an array from its start: what the issue shows.</summary>
  [Test]
  public void APartFromTheStart_HasNoZeroTakenAway()
    => Assert.That(Agrees("public static int F(int[] a, int n) { var b = a[..n]; return b.Length; }", [_some, 3], [_some, 0]), Does.Contain(".Slice(0, n)"));

}
