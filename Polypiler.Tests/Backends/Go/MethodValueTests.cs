using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Methods as function values in Go (#3714).</summary>
[TestFixture]
public sealed class MethodValueTests {

  private const string Types = """
    using System;
    public interface I { int M(int v); }
    public class A : I {
      public int X;
      public virtual int M(int v) => v + this.X;
      public int N(int v) => v - this.X;
      public static int S(int v) => v * 2;
      public Func<int, int> Own() => this.N;
      public Func<int, int> OwnM() => this.M;
    }
    public class B : A { public override int M(int v) => v; }
    public sealed class C : I { public int Y; public int M(int v) => v + this.Y; }
    """;

  private static string Emitted(string member) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"{Types}\npublic static class T {{ private static int Use(Func<int, int> f, int v) => f(v); private static int Two(int v, Func<int, int> f) => f(v); {member} }}"));

  [TestCase("public static int F(A a) => Use(a.N, 1);", "use(plyNotNilA(a).N, 1)", TestName = "AMethod_OfAnObjectThatMayBeNull_IsTakenBehindACheck")]
  [TestCase("public static int F() { var a = new A(); return Use(a.N, 1); }", "use(a.N, 1)", TestName = "AMethod_OfAnObject_IsTheMethodValue")]
  [TestCase("public static int F(A a) => Use(a.M, 1);", "use(plyNotNilA(a).M, 1)", TestName = "AVirtualMethod_IsTheOneThatSelectsTheBody")]
  [TestCase("public static int F() { var c = new C(); return Use(c.M, 1); }", "use(c.M, 1)", TestName = "AMethodOfAClassBehindAnInterface_IsThatOfTheClass")]
  [TestCase("public static int F(I i) => Use(i.M, 1);", "use(i.M, 1)", TestName = "AMethodOfAnInterface_IsNotChecked_AsGoPanicsForANilOne")]
  [TestCase("public static int F() => Use(A.S, 1);", "use(aS, 1)", TestName = "AStaticMethod_IsTheFunction")]
  [TestCase("public static int F(I i, B b) => Use(i.M, b.N(1));", ":= i.M", TestName = "AMethodOfAnInterface_InFrontOfACall_IsTakenFirst")]
  [TestCase("public static int F(int[] a, A b) => Two(a[1], b.N);", ":= a[1]", TestName = "AnElement_InFrontOfAMethodOfWhatMayBeNull_IsReadFirst")]
  [TestCase("public static int F(int[] a) { var b = new A(); return Two(a[1], b.N); }", "two(a[1], b.N)", TestName = "AnElement_InFrontOfAMethodOfAnObject_IsReadInPlace")]
  public void AMethodAsAValue(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [Test]
  public void AMethodOfThis_IsNotChecked() => Assert.That(Emitted(""), Does.Contain("return a.N").And.Contain("return a.M").And.Not.Contain("plyNotNil"));

  /// <summary>A variable has no name a function has that is only named as a value.</summary>
  [TestCase("private static int Held(int v) => v; public static int F(int held) => Use(Held, held);")]
  [TestCase("public static int F(int s) => Use(A.S, s);")]
  public void AVariable_DoesNotHideAFunctionNamedAsAValue(string member) => Assert.That(Emitted(member), Does.Not.Contain("use(held, held)").And.Not.Contain("use(s, s)"));

  [TestCase("", "A")]
  [TestCase("", "I")]
  [TestCase("static", "A")]
  public void AMethodOfAStringThatMayBeNull_TakesAPointer(string modifier, string owner)
    => Assert.That(GoIr.Emit(GoMethodValueCases.OfANullString(modifier, owner)), Does.Contain(") func(*string) bool {").And.Contain("(s2 *string) bool {"));

  /// <summary>A function value is none where a place holds none (#4958); a function named or written there is always one.</summary>
  [Test]
  public void AFunctionValue_IsAskedForNull() {
    var type = IrType.Function(IrType.I32, IrType.I32);
    var (held, taken) = (GoIr.L("held", type), GoIr.L("v", IrType.I32));
    string Tested(IrExpr value) => GoIr.Emit(GoIr.Returning(IrType.Bool, [held], new IrIsNull(value)));
    Assert.That(Tested(GoIr.R(held)), Does.Contain("return held == nil\n"));
    Assert.That(Tested(new IrLambda(type, [], [taken], [], GoIr.Block(new IrReturn(GoIr.R(taken))))), Does.Contain("return false\n"));
  }

  /// <summary>Go calls a closure in front of the reads beside it, so what it may write is read before (#3718).</summary>
  [TestCase("public static int F(int n) { int x = n; Func<int> g = () => { x = 9; return 1; }; return H(x + 1, g()); }", ":= x + 1\n")]
  [TestCase("public static int F(int n) { var p = new P { X = n }; Func<int> g = () => { p = new P { X = 9 }; return 1; }; return K(p, g()); }", ":= p\n")]
  [TestCase("public static int F(int n) { int x = n; Func<int> g = () => x; return H(x + 1, g()); }", "h(x+1, g())")]
  [TestCase("public static int F(int n) { int x = n; Func<int> g = () => { x = 9; return 1; }; g(); return H(x + 1, n); }", "h(x+1, n)")]
  [TestCase("public static int F(int n) { int x = n; Func<int> g = () => { x = 9; return 1; }; return H(H(x, 2), g()); }", "h(h(x, 2), g())")]
  public void AnOperandInFrontOfAClosure(string member, string expected)
    => Assert.That(Emitted($"public struct P {{ public int X; }} private static int H(int a, int b) => a * b; private static int K(P a, int b) => a.X * b; {member}"), Does.Contain(expected));

  /// <summary>An array a function value may be given as <c>null</c>, or may give, is tested where it is read (#3717).</summary>
  [TestCase("private static int Len(int[] a) => a.Length; public static int F(int n) { Func<int[], int> f = Len; return f(null); }", "len(plyNotNilInt32s(a))")]
  [TestCase("public static int F(int n) { Func<int[], int> f = a => a.Length; return f(null); }", "len(plyNotNilInt32s(a))")]
  [TestCase("private static int[] Made(int n) => n == 0 ? null : new int[n]; public static int F(int n) { Func<int, int[]> f = Made; return f(n).Length; }", "len(plyNotNilInt32s(f(n)))")]
  [TestCase("public static int F(int n) { Func<int, int[]> f = k => k == 0 ? null : new int[k]; return f(n).Length; }", "len(plyNotNilInt32s(f(n)))")]
  [TestCase("private static int Len(int[] a) => a.Length; public static int F(int n) { Func<int[], int> f = Len; return f(new int[n]); }", "int32(len(a))")]
  [TestCase("public static string F(int n) { Func<int, string[]> f = k => new[] { \"a\", \"b\" }; return f(n)[1]; }", "return f(n)[1]")]
  public void AnArrayOfAFunctionValue(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreWritten(string profile) {
    var translation = GoFixtures.Translate(PrototypeFixture.Import("Methods.cs", GoMethodValueCases.Source), Core.Backends.Go.GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(string.Join("\n", translation.Files!.Select(file => file.Content)), Does.Contain(".asl").And.Contain("failure.Worse"));
  }

}
