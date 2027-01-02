using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// The text of what <c>PythonPlacesAndNamesTests</c> runs: which part of a place is held in front of an
/// assignment, which loop stays a <c>while</c>, a step of a global as a value, and the names of members.
/// </summary>
[TestFixture]
public sealed class PlacesAndNamesTests {

  private static string Python(string members) {
    var translated = PythonFixtures.Translate($$"""
      using System;
      using System.Collections.Generic;
      {{members}}
      """, "Places.cs");
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    return translated.Source!;
  }

  private static string Method(string methods) => Python("public static class Places { " + methods + " }");

  [Test]
  public void OnlyThePartTheValueWrites_IsHeld() {
    var text = Method("static int Next(ref int at) { at += 2; return at; } public static int[] F(int i) { var x = new int[9]; x[i] = Next(ref i); return x; }");
    Assert.That(text, Does.Contain("_t1 = i\n").And.Contain("x[_ply_index(_t1)] = _next(").And.Not.Contain("= x\n"));
  }

  [Test]
  public void APlaceTheValueLeavesAlone_IsWrittenAsItIs() {
    var text = Method("static int Next(int[] x) { x[0]++; return x[0]; } public static int[] F(int i) { var x = new int[9]; x[i] = Next(x); return x; }");
    Assert.That(text, Does.Contain("x[_ply_index(i)] = _next(x)"));
  }

  [TestCase("o.Add(r);", "while r > 9:", "range(")]
  [TestCase("", "range(", "while ")]
  public void ACounterReadBehindItsLoop_KeepsTheWhile(string behind, string expected, string other) {
    var text = Method("public static int F(int n) { var o = new List<int>(); var r = n; while (r > 9) { o.Add(0); r -= 2; } " + behind + " return o.Count; }");
    Assert.That(text, Does.Contain(expected).And.Not.Contain(other));
  }

  [TestCase("for (var i = 0; i < n; i++) o.Add(1);", "", Description = "declared again")]
  [TestCase("if (n > 4) { i = 3; o.Add(i); }", "", Description = "written in a branch first")]
  [TestCase("if (n > 4) i = 3; o.Add(i);", "while ", Description = "written in one branch, read behind it")]
  [TestCase("while (o.Count < 5) { o.Add(i); i = 2; }", "while i < n", Description = "read in a loop before it is written")]
  [TestCase("{ i = 7; } o.Add(i);", "", Description = "written in a block")]
  public void ACounterWrittenBeforeItIsRead_LeavesTheRange(string behind, string stays) {
    var first = behind.StartsWith("for", System.StringComparison.Ordinal) ? "for (var i = 0; i < n; i++) o.Add(0);" : "var i = 0; while (i < n) { o.Add(0); i++; }";
    var text = Method("public static int F(int n) { var o = new List<int>(); " + first + " " + behind + " return o.Count; }");
    Assert.That(text, stays.Length == 0 ? Does.Contain("in range(n)") : Does.Contain(stays).And.Not.Contain("in range(n)"));
  }

  [TestCase("", "a.at.v = _next(a)")]
  [TestCase("public static void Move(Holder a) { a.At = new Node(3); }", "_t1 = a.at\n    _t1.v = _next(a)")]
  public void AnObjectInAField_IsHeldWhereTheFieldIsWrittenOutsideAConstructor(string other, string expected) {
    var text = Python("public class Node { public int V; public Node(int v) { V = v; } } public class Holder { public Node At; public int N; public Holder() { At = new Node(1); } } "
      + "public static class Places { static int Next(Holder a) { a.N++; return a.N; } public static int F(Holder a) { a.At.V = Next(a); return a.At.V; } " + other + " }");
    Assert.That(text, Does.Contain(expected));
  }

  [Test]
  public void AStepOfAGlobalAsAStatement_IsAnAssignment() {
    var state = new IrGlobal("state", IrType.I32, null);
    var text = PythonIr.Emit(new IrModule("M", [PythonIr.Function("F", IrType.I32, [], new IrExprStmt(new IrStep(new IrGlobalRef(state), true, true, false)), new IrReturn(new IrGlobalRef(state)))]) { Globals = [state] });
    Assert.That(text, Does.Contain("global _state\n").And.Contain("    _state = (((_state + 1)"));
  }

  [Test]
  public void AVariableOfAClosureItself_IsNotHeldInIt() {
    var text = Method("static int Next(int[] x) { x[0]++; return x[0]; } public static int F(int n) { "
      + "Func<int> a = () => { var x = new int[9]; var k = 0; while (x[k] > n) k++; x[k] = Next(x); return x[k]; }; Func<int> b = () => n; var c = n > 2 ? a : b; return c() + c(); }");
    Assert.That(text, Does.Match(@"def \w+\(\) -> int:\n\s+x\b").And.Contain("x[_ply_index(k)] = _next(x)"));
  }

  [Test]
  public void ACounterSteppedInsideAnArgument_KeepsTheWhile()
    => Assert.That(Method("public static int F(int n) { var o = new List<int>(); for (var i = 0; i < n; i++) o.Add(i++); return o.Count; }"), Does.Contain("while i < n:"));

  [Test]
  public void AStepOfAGlobalAsAValue_IsAnAssignmentExpression() {
    var text = Method("static int s; static int N() => ++s; static int P() => s--; public static int F() => N() * 10 + P();");
    Assert.That(text, Does.Contain("global _s").And.Contain("(_s := ").And.Contain("(_s, (_s := "));
  }

  [Test]
  public void AStepOfAStaticFieldAsAValue_IsStoredThroughSetattr() {
    var text = Python("public class Tally { public int Mark; static int s; public static int N() => ++s; } public static class Places { public static int F() => Tally.N() + new Tally().Mark; }");
    Assert.That(text, Does.Contain("setattr(Tally, \"s\", _t1))[0]"));
  }

  [Test]
  public void AStepOfAGlobalInALambda_IsANestedFunctionThatDeclaresIt() {
    var text = Method("static int s; public static int F(int n) { Func<int> a = () => ++s; Func<int> b = () => n; var c = n > 2 ? a : b; return c() + c(); }");
    Assert.That(text, Does.Match(@"\n    def \w+\(\) -> int:\n        global _s\n        return \(_s := "));
  }

  [Test]
  public void AMember_HasOneNameInItsInterfaceAndItsClasses() {
    var text = Python("""
      public interface I { int Sum(int k); }
      public class A { public virtual int Sum(int k) => k + 1; }
      public class B : A, I { public override int Sum(int k) => k * 2; }
      public static class Places { public static int F(int n) { I i = n > 0 ? new B() : null; return i.Sum(n); } }
      """);
    Assert.That(text, Does.Contain("def sum(self").And.Not.Contain("sum_"));
  }

  [Test]
  public void AFieldBehindAPropertyOfAnInterface_StepsAside() {
    var module = KotlinFrontend.Import("members.kt", """
      interface S { val a: Int }
      class Q(k: Int) : S { override val a: Int
        init { a = k } }
      fun f(k: Int): Int { val s: S = Q(k); return s.a }
      """).Module!;
    Assert.That(PythonFixtures.Translate(module).Source, Does.Contain("self._a = k").And.Contain("return self._a").And.Contain("def a(self)"));
  }

}
