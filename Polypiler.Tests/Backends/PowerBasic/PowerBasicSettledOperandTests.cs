using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// The operands of an element of a list, of a shared array and of a field of an object (#4529): PowerBASIC
/// takes the address of the array that holds them before it evaluates a subscript, and a call in there may
/// grow and move that array, so the call runs first - after whatever the IR evaluates before it.
/// </summary>
[TestFixture]
public sealed class PowerBasicSettledOperandTests {

  private const string Members = """
    private static List<int> L(int k) { var l = new List<int>(); l.Add(k); return l; }
    private static Node M(int n) { var m = new Node(); m.X = n; return m; }
    private static int[] A(int n) { var a = new int[n]; var b = a; return b; }
    private static int I(int n) { var l = L(n); return l[0]; }
    private static int Twice(int n) => n + n;
    private static int Four(int n) { var r = Twice(n); if (r > 9) r = Twice(r); return r; }
    private static int Count(int n) { calls = n; return n; }
    private static int Even(int n) => n == 0 ? 0 : Odd(n - 1);
    private static int Odd(int n) => n == 0 ? 1 : Even(n - 1);
    private static int Cleared(List<int> l) { l.Clear(); return 0; }
    private static int First(List<int> l) => l.Count > 0 ? l[0] : 0;
    private static int calls;
    """;

  private static string Work(string body, string parameters = "") {
    var source = $$"""
      #nullable disable
      using System.Collections.Generic;
      namespace Settled;
      public class Node { public int X; public string S = ""; public Node Next; public int[] Items; public List<int> Kids; }
      public class Leaf : Node { }
      public class Twig : Leaf { }
      public static class Demo {
        {{Members}}
        private static List<int> shared = new List<int>();
        private static int Swap() { shared = L(3); return 0; }
        public static int Work({{parameters}}) { {{body}} }
      }
      """;
    var result = CSharpFrontend.Import("Settled.cs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    var problems = PowerBasicEmitter.Check(result.Module!, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(result.Module!, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    var start = text.IndexOf("\nFUNCTION Work&", StringComparison.Ordinal);
    return text[start..text.IndexOf("\nEND FUNCTION", start, StringComparison.Ordinal)];
  }

  [Test]
  public void TheListACallReturns_IsHeldBeforeItsElement()
    => Assert.That(Work("return L(9)[0];"), Does.Contain("tmp = L&(9)\n").And.Contain("PlyELong(PlyAt&(tmp, 0, 5))"));

  [Test]
  public void TheIndexACallReturns_IsHeldBeforeTheElement()
    => Assert.That(Work("var l = L(1); return l[I(0)] + l[I(0) + 0];"), Does.Contain("tmp = I&(0)\n").And.Contain("PlyELong(PlyAt&(l2, tmp, 5))"));

  [Test]
  public void TheObjectACallReturns_IsHeldBeforeItsField()
    => Assert.That(Work("return M(20).X;"), Does.Contain("tmp = M&(20)\n").And.Contain("PlyObjNode(PlyRef&(tmp)).X"));

  [Test]
  public void AStringFieldOfACallsObject_ReadsItsOwnArrayAfterTheCall()
    => Assert.That(Work("return M(20).S.Length;"), Does.Contain("tmp = M&(20)\n").And.Contain("PlyStrNodeS(PlyRef&(tmp))"));

  [Test]
  public void AChainOfFields_HoldsTheCallAlone() {
    var text = Work("return M(20).Next.Next.X;");
    Assert.That(text, Does.Contain("tmp = M&(20)\n").And.Contain("PlyObjNode(PlyRef&(PlyObjNode(PlyRef&(PlyObjNode(PlyRef&(tmp)).Next_)).Next_)).X").And.Not.Contain("tmp2"));
  }

  [Test]
  public void AListInAFieldOfACallsObject_HoldsTheCallAlone()
    => Assert.That(Work("return M(20).Kids[1];"), Does.Contain("tmp = M&(20)\n").And.Contain("PlyELong(PlyAt&(PlyObjNode(PlyRef&(tmp)).Kids, 1, 5))").And.Not.Contain("tmp2"));

  [Test]
  public void AListMadeOfAnArray_IsHeldBeforeItsElement()
    => Assert.That(Work("var a = new int[3]; return new List<int>(a)[1];"), Does.Contain("tmp = PlyLOfLong&(a2())\n").And.Contain("PlyELong(PlyAt&(tmp, 1, 5))"));

  [Test]
  public void AFunctionValuesCall_IsHeldBeforeTheElement()
    => Assert.That(Work("System.Func<int, int> f = n => n; var l = L(1); return l[f(0)];"), Does.Match(@"(tmp\d*) = PlyCall1&\(f, 0\)\n[^\n]*PlyELong\(PlyAt&\(l2, \1, 5\)\)"));

  [Test]
  public void AReceiverACallMayReplace_IsReadBeforeTheCall()
    => Assert.That(Work("return shared[Swap()];"), Does.Match(@"(tmp\d*) = shared_\n\s*(tmp\d*) = Swap_&\n[^\n]*PlyELong\(PlyAt&\(\1, \2, 5\)\)"));

  [Test]
  public void AnArrayInAField_IsReadBeforeTheCallInItsIndex()
    => Assert.That(Work("var m = M(1); m.Items = A(2); return m.Items[I(0)];"), Does.Match(@"(tmp\d*) = PlyObjNode\(PlyRef&\(m2\)\)\.Items\n\s*(tmp\d*) = I&\(0\)\n[^\n]*PlyELong\(PlyAt&\(\1, \2, 9\)\)"));

  [Test]
  public void TheElementsOfANewSharedArray_RunTheirCallsBeforeItsStores() {
    var text = Work("var a = new[] { I(1), I(2), 3 }; var b = a; return b[0];");
    Assert.That(text, Does.Match(@"(tmp\d*) = I&\(1\)\n\s*(tmp\d*) = I&\(2\)\n\s*(tmp\d*) = PlyLNewLong&\(3\)\n\s*PlyELong\(PlyAt&\(\3, 0, 9\)\) = \1\n\s*PlyELong\(PlyAt&\(\3, 1, 9\)\) = \2\n\s*PlyELong\(PlyAt&\(\3, 2, 9\)\) = 3\n"));
  }

  [Test]
  public void AStepOfAnElementOfACallsArray_CallsItOnce_BeforeTheIndex() {
    var text = Work("return M(1).Items[I(0)]++;");
    Assert.That(text, Does.Match(@"(tmp\d*) = M&\(1\)\n\s*handle = PlyObjNode\(PlyRef&\(\1\)\)\.Items\n\s*index = I&\(0\)\n\s*before = [^\n]*\n\s*PlyELong\(PlyAt&\(handle, index, 9\)\) = PlyWrap32&\(PlyELong\(PlyAt&\(handle, index, 9\)\) \+ 1\)"));
  }

  [Test]
  public void OperandsWithoutACall_StayInPlace()
    => Assert.That(Work("var l = L(1); var m = M(2); return l[i + 1] + m.X + m.Next.X;", "int i"), Does.Contain("PlyAt&(l2, PlyWrap32&(i2 + 1), 5)").And.Contain("PlyObjNode(PlyRef&(m2)).X").And.Not.Contain("tmp"));

  [TestCase("Twice")]
  [TestCase("Four")]
  [TestCase("Even")]
  public void ACallThatOnlyComputes_StaysInPlace(string function)
    => Assert.That(Work($"var l = L(1); return l[{function}(i)];", "int i"), Does.Contain($"PlyAt&(l2, {function}&(i2), 5)").And.Not.Contain("tmp"));

  [Test]
  public void ACallThatWritesAGlobal_IsHeld()
    => Assert.That(Work("return shared[Count(0)];"), Does.Match(@"(tmp\d*) = shared_\n\s*(tmp\d*) = Count&\(0\)\n[^\n]*PlyAt&\(\1, \2, 5\)"));

  [Test]
  public void ACallThatChangesAList_IsHeld_AndOneThatReadsIt_IsNot() {
    Assert.That(Work("return shared[Cleared(shared)];"), Does.Match(@"(tmp\d*) = shared_\n\s*(tmp\d*) = Cleared&\(shared_\)\n"));
    Assert.That(Work("var l = L(1); return l[First(l)];"), Does.Contain("PlyAt&(l2, First&(l2), 5)").And.Not.Contain("tmp"));
  }

  [Test]
  public void ATypeTestOfSeveralClasses_EvaluatesItsCallOnce() {
    var text = Work("return M(3) is Leaf ? 1 : 0;");
    Assert.That(text, Does.Contain("tmp = M&(3)\n").And.Contain("PlyTagNode%(tmp) >= 2 AND PlyTagNode%(tmp) <= 3"));
  }

  [Test]
  public void ATypeTestOfOneClass_OrOfAVariable_HoldsNothing() {
    Assert.That(Work("return M(3) is Twig ? 1 : 0;"), Does.Contain("PlyTagNode%(M&(3)) = 3").And.Not.Contain("tmp"));
    Assert.That(Work("var m = M(3); return m is Leaf ? 1 : 0;"), Does.Contain("PlyTagNode%(m2) >= 2 AND PlyTagNode%(m2) <= 3").And.Not.Contain("tmp"));
  }

}
