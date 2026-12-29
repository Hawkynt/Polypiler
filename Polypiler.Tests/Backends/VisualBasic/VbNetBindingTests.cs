using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Assignments used as values as statements of their own in Visual Basic .NET (#3632): the form, and the
/// interpreter's results with integer checks removed and on.
/// </summary>
[TestFixture]
internal sealed class VbNetBindingTests {

  private static readonly int[] _some = [5, 1, 7, 2, 9, 4];

  /// <summary>Translates C#, compares every call of <c>F</c> with the interpreter, and gives the lines of the file for checks removed, without their indentation.</summary>
  private static string Agrees(string methods, params object[][] calls) {
    var module = PrototypeFixture.Import("Bindings.cs", "using System; public static class Bindings { " + methods + " }");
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

  private const string Calls = "static int total; static int G(int x, int y) { total += x * y; return total; } ";

  private static string Of(string statement)
    => Agrees($"{Calls}public static int F(int[] a, int i) {{ total = 0; var k = 1; var t = 2; {statement} return (((k * 31 + i) * 31 + total) * 31 + t) * 31 + a[2]; }}", [_some, 2], [_some, 5], [_some, 0]);

  /// <summary>Test design 1 and 2: each statement, with nothing, a constant, a variable or a sum in front of the assignment.</summary>
  [TestCase("k = (t = a[i]) + t;", "Dim t As Integer = a(i)\n")]
  [TestCase("k = 3 + i * 2 + (t = a[i]) * t;", "Dim t As Integer = a(i)\n")]
  [TestCase("a[i] = (t = a[1]) * t;", "Dim t As Integer = a(1)\n")]
  [TestCase("total = (t = a[1]) * t;", "Dim t As Integer = a(1)\n")]
  [TestCase("var x = (t = a[i]) * t; k = x * x;", "Dim t As Integer = a(i)\n")]
  [TestCase("G((t = a[i]), t);", "t = a(i)\n")]
  [TestCase("if ((t = a[i]) > 4) k = t; else k = -t;", "Dim t As Integer = a(i)\nIf t > 4 Then")]
  [TestCase("switch (t = a[i]) { case 7: k = t; break; default: k = -t; break; }", "Dim t As Integer = a(i)\nSelect Case t")]
  [TestCase("if (i == 0) return (t = a[i]) * t;", "t = a(i)\n")]
  [TestCase("if (i == 0) throw new InvalidOperationException((t = a[i]).ToString() + t);", "t = a(i)\n")]
  [TestCase("k = (t = a[i]) > 4 && t < 8 ? t : 0;", "Dim t As Integer = a(i)\n")]
  [TestCase("var u = 0; k = (t = a[i]) * (u = t + 1) + u;", "Dim t As Integer = a(i)\nDim u As Integer = t + 1\n")]
  [TestCase("var u = 0; k = (t = (u = a[i]) + u) * t;", "Dim u As Integer = a(i)\nDim t As Integer = u + u\n")]
  [TestCase("k = (t = G(i, 2)) * t;", "t = G(i, 2)\n")]
  [TestCase("k = (\"abc\" + (t = G(i, 2)) + t).Length;", "t = G(i, 2)\n")]
  public void AnAssignmentEvaluatedFirst_IsAStatement(string statement, string expected)
    => Assert.That(Of(statement), Does.Contain(expected).And.Not.Contain("PlyBind"));

  /// <summary>Test design 4 and 5: an assignment not always evaluated once, or that something before it depends on, keeps its place.</summary>
  [TestCase("k = i > 1 && (t = a[i]) > 4 ? t : 0;")]
  [TestCase("k = i > 1 || (t = a[i]) > 4 ? t : 0;")]
  [TestCase("k = i > 1 ? (t = a[i]) * t : 0;")]
  [TestCase("int? q = i > 1 ? 5 : null; k = q ?? (t = a[1]) * t;")]
  [TestCase("while ((t = a[i]) > 4 && t < 8) { ++i; if (i > 4) break; }")]
  [TestCase("k = G(i, 3) + (t = a[1]) * t;")]
  [TestCase("k = total + (t = G(1, 3)) * t;")]
  [TestCase("k = t + (t = a[1]) * t;")]
  [TestCase("k = i + (t = a[i++]) * t;")]
  [TestCase("k = a[i] + (t = G(1, 3)) * t;")]
  [TestCase("k = 100 / i + (t = a[i]) * t;")]
  [TestCase("Func<int> f = () => ++i; k = i + (t = f()) * t;")]
  public void AnAssignmentSomethingDependsOn_Stays(string statement) => Assert.That(Of(statement), Does.Contain("PlyBind"));

  /// <summary>Test design 5: behind something that may trap, a value that cannot do either may still go first.</summary>
  [Test]
  public void APureValue_PassesWhatMayTrap() => Assert.That(Of("k = a[i] + (t = i * 3) * t;"), Does.Contain("Dim t As Integer = i * 3\n").And.Not.Contain("PlyBind"));

  /// <summary>Test design 3: other types, and the body of a lambda.</summary>
  [TestCase("public static int F(int n) { string s; return (s = n.ToString() + \"x\") == \"7x\" ? s.Length : -s.Length; }", "x")]
  [TestCase("static int? H(int n) { return n > 3 ? n : null; } public static int F(int n) { return (H(n) ?? 9) + 1; }", "")]
  [TestCase("sealed class C { public int V; } static C M(int n) { if (n <= 3) return null; var c = new C(); c.V = n; return c; } public static int F(int n) { C c; return (c = M(n)) == null ? -1 : c.V; }", " As C = M(n)")]
  [TestCase("public static int F(int n) { Func<int, int> f = x => { int t; return (t = x * 3) > 9 ? t : -t; }; return f(n) + f(n + 1); }", " * 3\n")]
  public void EveryType_AndLambdas(string methods, string expected) => Assert.That(Agrees(methods, [7], [2]), Does.Contain(expected).And.Not.Contain("PlyBind"));

  /// <summary>Test design 6: the assignment is the declaration's value where only declarations stand between the two.</summary>
  [Test]
  public void ADeclarationInFront_TakesTheValue() {
    var (t, u, x) = (new IrLocal("t", IrType.I32), new IrLocal("u", IrType.I32), new IrLocal("x", IrType.I32));
    IrExpr Twice(IrLocal local, IrExpr value) => new IrBinary(IrBinaryOp.Multiply, new IrBind(local, value), new IrLocalRef(local));
    IrExpr Next(IrLocal local) => new IrBinary(IrBinaryOp.Add, new IrLocalRef(local), new IrConst(IrType.I32, 1));
    string Written(params IrStmt[] statements) => Compiled(true, statements);
    string Compiled(bool isRun, params IrStmt[] statements) {
      var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [x], [t, u], new IrBlock(statements))]);
      var profile = VisualBasicProfile.VbNetLatest;
      var source = VisualBasicEmitter.Emit(VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), profile, FloatMode.Accurate), profile)[0].Content;
      var call = new PrototypeCall("F", [6]);
      var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F");
      if (isRun)
        Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), source);
      return string.Join('\n', source.Split('\n').Select(line => line.Trim()));
    }

    Assert.That(Written(new IrDeclare(t, null), new IrDeclare(u, null), new IrReturn(new IrBinary(IrBinaryOp.Add, Twice(t, Next(x)), Twice(u, Next(t))))), Does.Contain("Dim t As Integer = x + 1\nDim u As Integer = t + 1\nReturn t * t + u * u\n"));
    Assert.That(Written(new IrDeclare(t, new IrLocalRef(x)), new IrReturn(Twice(t, Next(x)))), Does.Contain("Dim t As Integer = x\nt = x + 1\n"));
    // The interpreter has no value for a variable read before it is set; Visual Basic must not be given a declaration that reads itself.
    Assert.That(Compiled(false, new IrDeclare(t, null), new IrReturn(Twice(t, Next(t)))), Does.Contain("Dim t As Integer = 0\nt += 1\n"));
    Assert.That(Written(new IrDeclare(t, null), new IrDeclare(u, new IrLocalRef(x)), new IrReturn(Twice(t, Next(u)))), Does.Contain("Dim u As Integer = x\nDim t As Integer = u + 1\n"));
    Assert.That(Compiled(false, new IrDeclare(t, null), new IrDeclare(u, new IrLocalRef(t)), new IrReturn(Twice(t, Next(u)))), Does.Contain("Dim t As Integer = 0\nDim u As Integer = t\nt = u + 1\n"));
    Assert.That(Written(new IrDeclare(t, null), new IrAssign(x, Next(x)), new IrReturn(Twice(t, Next(x)))), Does.Contain("Dim t As Integer = 0\nx += 1\nt = x + 1\n"));
    Assert.That(Written(new IrDeclare(t, null), new IrExprStmt(new IrBind(t, Next(x))), new IrReturn(new IrLocalRef(t))), Does.Contain("Dim t As Integer = x + 1\nReturn t\n"));
  }

  /// <summary>Test design 5: a parameter by reference is the caller's variable, and the call of another constructor is the first statement of one.</summary>
  [Test]
  public void AReferenceAndAChainedConstructor_KeepTheirAssignments() {
    var place = new IrLocal("i", IrType.I32) { Mode = IrLocalMode.Ref };
    var body = new IrBlock([new IrReturn(new IrBind(place, new IrConst(IrType.I32, 3)))]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [place], [], body)]);
    Assert.That(VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), VisualBasicProfile.VbNetLatest, FloatMode.Accurate).Functions[0].Body.Statements, Is.EqualTo(body.Statements));
    Assert.That(Agrees("class B { public int V; public B(int v, int w) { this.V = v * 10 + w; } } sealed class D : B { public D(int n, int t) : base((t = n + 1), t) { this.V += t; } } public static int F(int n) { return new D(n, 0).V; }", [4]), Does.Contain("MyBase.New(PlyBind("));
    Assert.That(Agrees("sealed class E : Exception { public E(string s, string t) : base((t = s + \"!\") + t) { } } public static string F(int n) { try { throw new E(\"a\" + n, \"\"); } catch (E e) { return e.Message; } }", [4]), Does.Contain("MyBase.New("));
  }

}
