using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Steps inside a statement as statements of their own, and assignments that combine the target's value as
/// compound ones, in Visual Basic .NET (#3537): the form, and the interpreter's results with integer checks
/// removed and on.
/// </summary>
[TestFixture]
internal sealed class VbNetStepTests {

  private static readonly int[] _some = [5, 1, 7, 2, 9, 4];

  /// <summary>Translates C#, compares every call of <c>F</c> with the interpreter, and gives the lines of the file for checks removed, without their indentation.</summary>
  private static string Agrees(string methods, params object[][] calls) {
    var module = PrototypeFixture.Import("Steps.cs", "using System; public static class Steps { " + methods + " }");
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

    return string.Join('\n', written.Split('\n').Select(line => line.Trim()));
  }

  /// <summary>Test design 1 to 3: each row of the table, and reads before, between and after the steps.</summary>
  [TestCase("a[i++] = 3;", "a(i) = 3\ni += 1")]
  [TestCase("a[++i] = 3;", "i += 1\na(i) = 3")]
  [TestCase("a[i--] = 3;", "a(i) = 3\ni -= 1")]
  [TestCase("a[--i] = 3;", "i -= 1\na(i) = 3")]
  [TestCase("k = a[i++] | a[i++] << 8;", "= a(i) Or a(i + 1) << 8\ni += 2")]
  [TestCase("k = a[i] + a[i++] * 3 + a[i] * 5 + a[++i] * 7;", "a(i + 2) * 7\ni += 2")]
  [TestCase("k = a[++i] + a[i++] * 3 + a[i] * 5;", "a(i) + a(i) * 3 + a(i + 1) * 5\ni += 1")]
  [TestCase("k = a[i++] + a[i--] * 3 + a[i] * 5;", "= a(i) + a(i + 1) * 3 + a(i) * 5")]
  [TestCase("k = a[i--] + a[i--] * 3;", "i -= 2")]
  [TestCase("k = a[i] + a[--i] * 3;", "a(i) + a(i - 1) * 3\ni -= 1")]
  [TestCase("k = a[1]; a[i++] = a[k++ & 3];", "a(i) = a(k And 3)\ni += 1\nk += 1")]
  [TestCase("var x = a[i++]; k = x * x;", "Dim x As Integer = a(i)\ni += 1")]
  [TestCase("k = G(a[i++], i);", "G(a(i), i + 1)\ni += 1")]
  [TestCase("G(i++, 2);", "i += 1")]
  [TestCase("if (i > 0) total = a[i++];", "total = a(i)\ni += 1")]
  [TestCase("k = a[i++] > 2 && a[i] > 1 ? a[i] : 4;", "i += 1")]
  [TestCase("if (a[++i] > 4) k = 8; else k = 9;", "i += 1\nIf a(i) > 4 Then")]
  [TestCase("switch (a[++i]) { case 7: k = 5; break; default: k = 6; break; }", "i += 1\nSelect Case a(i)")]
  public void AStep_IsAStatementOfItsOwn(string statement, string expected) {
    var source = Agrees($"static int total; static int G(int x, int y) {{ total += x * y; return total; }} public static int F(int[] a, int i) {{ total = 0; var k = 1; {statement} return ((k * 31 + i) * 31 + total) * 31 + a[2]; }}", [_some, 2], [_some, 5], [_some, 0]);
    Assert.That(source, Does.Contain(expected).And.Not.Contain("PlyStep"));
  }

  /// <summary>Test design 1: a returned value takes no step along, as nothing reads the variable any more.</summary>
  [Test]
  public void AReturn_DropsTheStepAfterIt() {
    Assert.That(Agrees("public static int F(int[] a, int i) { return a[i++]; }", [_some, 2], [_some, 9]), Does.Contain("Return a(i)\n").And.Not.Contain("i += 1"));
    Assert.That(Agrees("public static int F(int[] a, int i) { return a[i++] * i; }", [_some, 2]), Does.Contain("Return a(i) * (i + 1)\n"));
    Assert.That(Agrees("public static int F(int[] a, int i) { throw new InvalidOperationException(a[i++].ToString()); }", [_some, 2]), Does.Not.Contain("PlyStep").And.Not.Contain("i += 1"));
  }

  /// <summary>Test design 2: a view, a field of an object, and a loop over both.</summary>
  [Test]
  public void ViewsAndFields_TakeStepsOut() {
    Assert.That(Agrees("static void G(Span<int> d, ReadOnlySpan<int> s) { var i = 0; var o = 0; while (i < s.Length) d[o++] = s[i++] * 2; } public static int F(int[] a) { G(a, a); return a[1]; }", [_some]), Does.Not.Contain("PlyStep"));
    Assert.That(Agrees("sealed class C { public int V; } public static int F(int[] a) { var c = new C(); var i = 1; c.V = a[i++]; c.V = c.V + i; return c.V; }", [_some]), Does.Contain(".V += i\n").And.Not.Contain("PlyStep"));
  }

  /// <summary>Test design 5 and 6: a step that is not always taken, or that something else can see, keeps its helper.</summary>
  [TestCase("if (i > 1 && a[i++] > 2) k = 5;")]
  [TestCase("k = i > 1 ? a[i++] : 4;")]
  [TestCase("k = i > 1 || a[i++] > 2 ? 3 : 4;")]
  [TestCase("while (a[i++] > 2) { ++k; if (i > 4) break; }")]
  [TestCase("if (a[i++] > 2) k = i; else k = -i;")]
  [TestCase("switch (a[i++]) { case 7: k = i; break; default: k = -i; break; }")]
  [TestCase("i = a[i++];")]
  [TestCase("k = a[i++] + (i = 3);")]
  [TestCase("int? q = i > 1 ? 5 : null; k = q ?? a[i++];")]
  [TestCase("Func<int> f = () => i; k = a[i++] + f();")]
  public void AStepSomethingElseDependsOn_Stays(string statement) {
    var source = Agrees($"public static int F(int[] a, int i) {{ var k = 1; {statement} return k * 31 + i; }}", [_some, 2], [_some, 0]);
    Assert.That(source, Does.Contain("PlyStep"));
  }

  /// <summary>Test design 5: a parameter by reference is the caller's variable, and a handler reads a variable after its statement threw.</summary>
  [Test]
  public void WhatIsSeenAfterAThrow_Stays() {
    var place = new IrLocal("i", IrType.I32) { Mode = IrLocalMode.Ref };
    var body = new IrBlock([new IrReturn(new IrStep(new IrLocalRef(place), true, true, false))]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [place], [], body)]);
    Assert.That(VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), VisualBasicProfile.VbNetLatest, FloatMode.Accurate).Functions[0].Body.Statements, Is.EqualTo(body.Statements));
    Assert.That(Agrees("public static int F(int[] a) { var i = 0; try { a[i++] = a[9]; } catch (IndexOutOfRangeException) { } return i; }", [_some]), Does.Contain("PlyStep"));
    Assert.That(Agrees("public static int F(int[] a, int i) { var k = 1; k = checked(a[2] + checked(i++)); return k + i; }", [_some, 2], [_some, int.MaxValue]), Does.Contain("PlyStepChk"));
  }

  /// <summary>A step that is a statement already stays it, and one of a value the statement drops too.</summary>
  [Test]
  public void AStepAsAStatement_StaysIt() {
    var x = new IrLocal("x", IrType.I32);
    IrStmt[] statements = [new IrExprStmt(new IrStep(new IrLocalRef(x), false, false, false)), new IrReturn(new IrLocalRef(x))];
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [x], [], new IrBlock(statements))]);
    Assert.That(VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), VisualBasicProfile.VbNetLatest, FloatMode.Accurate).Functions[0].Body.Statements, Is.EqualTo(statements));
  }

  private static IrModule Stepped(IrType type, bool isPostfix, int steps) {
    // The IR computes with a narrow integer as an i32.
    var wide = type == IrType.U8 || type == IrType.I16 ? IrType.I32 : type;
    IrExpr Widened(IrExpr value) => wide == type ? value : new IrConvert(wide, value);
    var (x, y) = (new IrLocal("x", type), new IrLocal("y", wide));
    var value = Widened(new IrStep(new IrLocalRef(x), true, isPostfix, false));
    for (var step = 1; step < steps; ++step)
      value = new IrBinary(IrBinaryOp.Multiply, value, Widened(new IrStep(new IrLocalRef(x), true, isPostfix, false)));
    return new("M", [new IrFunction("F", true, wide, [x], [y], new IrBlock([
      new IrDeclare(y, value),
      new IrReturn(new IrBinary(IrBinaryOp.Add, Widened(new IrLocalRef(x)), new IrLocalRef(y)))
    ]))]);
  }

  /// <summary>Test design 4: every type wraps around as it did; a floating-point number takes one step at a time.</summary>
  [TestCase(1, true)]
  [TestCase(2, true)]
  [TestCase(1, false)]
  [TestCase(3, false)]
  public void TheEndsOfEveryType_WrapAround(int steps, bool isPostfix) {
    foreach (var (type, values) in new (IrType, object[])[] {
      (IrType.I32, [0, int.MaxValue, int.MaxValue - 1]), (IrType.U32, [0u, uint.MaxValue]), (IrType.I64, [long.MaxValue]), (IrType.U64, [ulong.MaxValue]),
      (IrType.U8, [byte.MaxValue, (byte)254]), (IrType.I16, [short.MaxValue]), (IrType.F64, [0.5, 9007199254740992.0])
    })
      foreach (var removed in new[] { true, false }) {
        var profile = VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removed };
        var module = Stepped(type, isPostfix, steps);
        var legalized = VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), profile, FloatMode.Accurate);
        var source = VisualBasicEmitter.Emit(legalized, profile)[0].Content;
        var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile, removed), "F");
        foreach (var call in values.Select(value => new PrototypeCall("F", [value])))
          Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), source);
        if (removed && steps == 1 && type == IrType.U8)
          Assert.That(source, Does.Contain("x = CByte(CInt(x) + 1)\n"));
        if (type.IsFloat || removed && !type.IsArithmetic)
          Assert.That(source.Contains("PlyStep", StringComparison.Ordinal), Is.EqualTo(steps > 1), source);
      }
  }

  /// <summary>Test design 1 and 7: which assignments are compound ones.</summary>
  [TestCase("k = k + i;", "k += i")]
  [TestCase("k = k - (i - 1);", "k -= i - 1")]
  [TestCase("k = k * 3;", "k *= 3")]
  [TestCase("k = k / 3;", "k \\= 3")]
  [TestCase("k = k << 3;", "k <<= 3")]
  [TestCase("k = k >> 1;", "k >>= 1")]
  [TestCase("for (var n = 0; n < i; ++n) total = total + i;", "total += i")]
  [TestCase("a[i] = a[i] + 4;", "a(i) += 4")]
  [TestCase("a[2] = a[2] * i;", "a(2) *= i")]
  [TestCase("k = i + k * 2;", "k = i + k * 2")]
  [TestCase("k = i - k;", "k = i - k")]
  [TestCase("k = k & i;", "k = k And i")]
  [TestCase("a[1] = a[2] + 4;", "a(1) = a(2) + 4")]
  [TestCase("a[G()] = a[G()] + 4;", "a(G()) = a(G()) + 4")]
  public void ASumWithItself_IsCompound(string statement, string expected)
    => Assert.That(Agrees($"static int total; static int G() {{ total += 1; return total; }} public static int F(int[] a, int i) {{ total = 0; var k = a[0] * 3; {statement} return ((k * 31 + total) * 31 + a[2]) * 31 + a[1]; }}", [_some, 2], [_some, 1]), Does.Contain(expected + "\n"));

}
