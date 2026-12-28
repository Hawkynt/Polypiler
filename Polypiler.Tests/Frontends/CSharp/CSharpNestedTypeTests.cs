using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Types nested in a class that holds objects (#3667): what the module computes, interpreted and written back as C#,
/// against the C# compiler's build of the same source, and what the IR says about where a type stands.
/// </summary>
[TestFixture]
public sealed class CSharpNestedTypeTests {

  private static string Snippet(string types, string body) => $"using System; {types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static (IrModule Module, string Written) AgreesWithDotNet(string types, string body) {
    var source = Snippet(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var written = GeneratedCSharp.CompileSource(text);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return (module, text);
  }

  private static string Refusal(string types, string body = "return n;") {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
    return result.Diagnostics[0].Message;
  }

  /// <summary>Test design 1: each kind of type a class may hold.</summary>
  [TestCase("public class A { private sealed class N { public int V; public N Next; } N _head; public void Add(int v) { var o = new N(); o.V = v; o.Next = _head; _head = o; } public int Sum() { var s = 0; for (var o = _head; o != null; o = o.Next) s = s * 10 + o.V; return s; } }",
    "var a = new A(); a.Add(n); a.Add(2); a.Add(3); return a.Sum();", TestName = "a private class")]
  [TestCase("public class A { public class N { public int V = 4; } }", "var o = new A.N(); o.V += n; return o.V;", TestName = "a public class, named from outside")]
  [TestCase("public class A { struct P { public int X; public int Y; public int Sum() => X + Y; } public int G(int n) { var p = new P(); p.X = n; p.Y = 3; return p.Sum(); } }", "return new A().G(n);", TestName = "a struct")]
  [TestCase("public class A { readonly record struct P(int X, int Y); public int G(int n) { var p = new P(n, 2); return p == new P(1, 2) ? 7 : p.X; } }", "return new A().G(n);", TestName = "a record struct")]
  [TestCase("public class A { record R(int X, int Y = 3); public int G(int n) { var r = new R(n); return r.X * r.Y; } }", "return new A().G(n);", TestName = "a record")]
  [TestCase("public class A { enum K : byte { X = 1, Y = 4 } K _k = K.Y; public int G(int n) { if (n > 0) _k = K.X; return (int)_k; } }", "return new A().G(n);", TestName = "an enum")]
  [TestCase("public class A { interface I { int M(); } class X : I { public int M() => 1; } class Y : I { public int M() => 2; } public int G(int n) { I i = new Y(); if (n > 0) i = new X(); return i.M(); } }", "return new A().G(n);", TestName = "an interface and its classes")]
  [TestCase("public class A { public delegate int Step(int x); public int G(Step f, int n) => f(f(n)); }", "return new A().G(x => x * 3 + 1, n);", TestName = "a delegate")]
  [TestCase("public class A { static class T { public const int K = 5; public static readonly int[] V = { 3, 1, 4 }; public static int Of(int i) => V[i & 1] * K; } public int G(int n) => T.Of(n) + T.V.Length; }", "return new A().G(n);", TestName = "a static class")]
  [TestCase("public class A { sealed class Box<T> { public T V; public Box(T v) { V = v; } public T Get() => V; } public int G(int n) => new Box<int>(n).Get() + (int)new Box<long>(4L).Get(); }", "return new A().G(n);", TestName = "a generic class")]
  [TestCase("public class A { ref struct C { ReadOnlySpan<byte> _d; int _p; public C(ReadOnlySpan<byte> d) { _d = d; _p = 0; } public int Next() => _d[_p++]; } public int G(byte[] d) { var c = new C(d); return c.Next() * 10 + c.Next(); } }", "return new A().G(new byte[] { 3, 4 }) + n;", TestName = "a ref struct")]
  [TestCase("public class A { public class B { public class C { public int V = 6; } public C Of() => new C(); } }", "var b = new A.B(); A.B.C c = b.Of(); return c.V + n;", TestName = "two levels")]
  [TestCase("public abstract class A { public abstract int M(); public sealed class X : A { public override int M() => 1; } public sealed class Y : A { public override int M() => 2; } }", "A a = new A.Y(); if (n > 0) a = new A.X(); return a.M();", TestName = "classes derived from the one around them")]
  [TestCase("public record A(int V) { public sealed class N { public int W = 2; } }", "return new A(n).V + new A.N().W;", TestName = "in a record")]
  public void Type_IsImported(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: what the code of a nested type uses of the class around it.</summary>
  [TestCase("int _v = 3; int M() => _v * 2; static int S(int x) => x + 1; static int _t = 4; const int K = 5;", "public int G(A a) { a._v += 1; _t = 9; return a._v + a.M() + S(_t) + K; }", TestName = "fields, methods, statics and constants")]
  [TestCase("int P { get; set; } = 3; int Q => P * 2;", "public int G(A a) { a.P += 4; return a.P + a.Q; }", TestName = "private properties")]
  [TestCase("int _v = 3; protected int M() => _v * 2;", "public int G(A a) => a.M();", TestName = "protected members")]
  [TestCase("A(int v) { _v = v; } public A() { _v = 1; } int _v;", "public int G(A a) => new A(7)._v + a._v;", TestName = "a private constructor")]
  [TestCase("private sealed class M { public int V = 8; } M _m = new M(); M Of() => _m;", "public int G(A a) => a.Of().V + a._m.V;", TestName = "members of a private type")]
  [TestCase("private class L { public int W = 1; } private sealed class M : L { public L Made; public M() { Made = this; } public L Own() => this; } M _m = new M(); L Of() => _m.Made;", "public int G(A a) => a._m.Own().W + a.Of().W;", TestName = "members of a private type that shows others")]
  [TestCase("private struct P { public int X; } static P[] Of(int n) => new P[n]; static int Sum(P[] p) => p[1].X + p.Length;", "public int G(A a) { var p = Of(3); p[1].X = 4; return Sum(p); }", TestName = "an array of a private type")]
  [TestCase("private sealed class M { public int V = 8; } M _m = new M(); M First => _m; static int Sum(System.Collections.Generic.List<M> l) => l[0].V + l.Count;", "public int G(A a) { var l = new System.Collections.Generic.List<M>(); l.Add(a.First); return Sum(l); }", TestName = "a list and a property of a private type")]
  [TestCase("private interface I { int V(); } private sealed class M : I { public enum K { X = 6 } public K Kind = K.X; public int V() => (int)Kind; } M _m = new M(); I Of() => _m;", "public int G(A a) => a.Of().V() + (int)a._m.Kind;", TestName = "a private interface and a private class with a type in it")]
  public void Outer_IsUsedByANestedClass(string members, string method)
    => AgreesWithDotNet($"public class A {{ {members} public sealed class N {{ {method} }} }}", "return new A.N().G(new A()) + n;");

  /// <summary>Test design 2: a class whose constructor is private is derived from by the classes inside it alone.</summary>
  [TestCase("private A() { }")]
  [TestCase("private A(int v = 2) { V += v; }")]
  public void PrivateConstructor_IsCalledByADerivedNestedClass(string constructor)
    => AgreesWithDotNet($"public abstract class A {{ public int V = 1; {constructor} public abstract int M(); public sealed class X : A {{ public override int M() => V; }} }}", "A a = new A.X(); return a.M() + n;");

  /// <summary>Test design 2: an automatic property behind an interface, whose private setter a nested class calls (#3651).</summary>
  [Test]
  public void InterfaceProperty_IsWrittenByANestedClass() => AgreesWithDotNet(
    "public interface I { int P { get; } } public class A : I { public int P { get; private set; } = 2; public sealed class N { public void Set(A a, int v) { a.P = v; a.P += 3; } } }",
    "var a = new A(); if (n > 0) new A.N().Set(a, n); I i = a; return i.P;");

  /// <summary>Test design 3: types of one name, of which each keeps its own.</summary>
  [TestCase("public class A { class N { public int V = 1; } public int G() => new N().V; } public class B { class N { public int V = 2; } public int G() => new N().V; }", "A_N", "B_N")]
  [TestCase("public class N { public int V = 3; } public class A { public class N { public int V = 1; } public int G() => new N().V; } public class B { public int G() => new N().V; }", "N", "A_N")]
  [TestCase("public class A { enum N { X = 3 } public int G() => (int)N.X; } public class B { struct N { public int V; public int Twice() => V * 2; } public int G() { var n = new N(); n.V = 4; return n.Twice(); } }", "A_N", "B_N")]
  [TestCase("public class A_N { } public class A { class N { public int V = 1; } public int G() => new N().V; } public class B { interface N { int M(); } class X : N { public int M() => 5; } public int G() { N n = new X(); return n.M(); } }", "A_N_2", "B_N")]
  [TestCase("public class A { class C { public class N { public int V = 1; } } public int G() => new C.N().V; } public class B { class C { public class N { public int V = 6; } } public int G() => new C.N().V; }", "A_C_N", "B_C_N")]
  [TestCase("public class A { sealed class N<T> { public T V; } public int G() { var n = new N<int>(); n.V = 3; return n.V; } } public class B { sealed class N<T> { public T V; } public int G() { var n = new N<int>(); n.V = 4; return n.V; } }", "A_N<i32>", "B_N<i32>")]
  public void Types_OfOneName_AreToldApart(string types, params string[] names) {
    var (module, _) = AgreesWithDotNet(types, "return new A().G() * 10 + new B().G() + n;");
    Assert.That(module.Types.Select(type => type.Name), Is.SupersetOf(names));
  }

  /// <summary>Test design 1 and 2: nested types where they meet other constructs.</summary>
  [TestCase("public class Codec { private sealed class BadData : Exception { public BadData(string m) : base(m) { } } public int G(int n) { try { if (n > 0) throw new BadData(\"x\"); return 1; } catch (BadData) { return 2; } } } public static class Snippet { public static int F(int n) => new Codec().G(n); }", TestName = "an exception class")]
  [TestCase("public static class Snippet { public static int F(int n) => new A().G(n); public class A { public class Snippet { public int V = 5; } public int G(int n) => new Snippet().V + n; } }", TestName = "a type with the name of the module")]
  [TestCase("public class A(int size) { private readonly int _s = 3; public int Size => size; private sealed class It(A a) { int _i; public bool Next() => _i++ < a._s; } public int Count() { var i = new It(this); var c = 0; while (i.Next()) ++c; return c + Size; } } public static class Snippet { public static int F(int n) => new A(n & 7).Count(); }", TestName = "primary constructors that keep their parameters")]
  [TestCase("public class A { static int _made; private static int[] T = { 1, 2, 3 }; private class N { static int _own = 3; public N() { ++_made; T[0] += _own; } } public static int G(int n) { _made = 0; T[0] = 1; for (var i = 0; i < 3; ++i) { new N(); } return _made * 100 + T[0] + n; } } public static class Snippet { public static int F(int n) => A.G(n); }", TestName = "static state of both classes")]
  [TestCase("public class A { private int _v = 4; public class B { public class C { public int G(A a) { a._v *= 2; return a._v; } } } private delegate int Op(int x); private int Do(Op f) => f(_v); public int H(int n) => Do(x => x + n) + new B.C().G(this); } public static class Snippet { public static int F(int n) => new A().H(n); }", TestName = "a delegate and two levels")]
  [TestCase("public abstract class Shape { protected abstract int Area(); protected virtual int Sides() => 0; public sealed class Sq(int s) : Shape { protected override int Area() => s * s; protected override int Sides() => 4; } public static class Tool { public static int Of(Shape s) => s.Area() * 10 + s.Sides(); } } public static class Snippet { public static int F(int n) => Shape.Tool.Of(new Shape.Sq(n)); }", TestName = "a static class that calls protected overrides")]
  public void Type_MeetsOtherConstructs(string source) {
    source = "using System; " + source;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }
  }

  /// <summary>Test design 4: a class, an interface and an enum say where they stand; a struct does not.</summary>
  [Test]
  public void Nesting_IsKept() {
    var (module, written) = AgreesWithDotNet("public class A { private sealed class N { public int V = 1; } public interface I { } public enum K { X } struct S { public int V; } public int G() { var s = new S(); s.V = new N().V; return s.V; } }", "return new A().G() + n;");
    var types = module.Types.ToDictionary(type => type.Name);
    Assert.Multiple(() => {
      foreach (var name in new[] { "N", "I", "K" })
        Assert.That(types[name].Nesting, Is.EqualTo(new IrNesting(name, types["A"])), name);

      Assert.That(types["S"].Nesting, Is.Null);
      Assert.That(types["A"].Nesting, Is.Null);
      Assert.That(written, Does.Contain("private sealed class N"));
    });
  }

  /// <summary>Test design 4: only what a nested type uses of the class around it is more visible than in the source.</summary>
  [Test]
  public void Visibility_IsWidenedWhereANestedTypeNeedsIt() {
    var (module, _) = AgreesWithDotNet("public class A { int _used = 1; int _own = 2; int Own() => _own; public int G() => Own(); public sealed class N { public int H(A a) => a._used; } }", "return new A.N().H(new A()) + new A().G() + n;");
    var type = module.Types.OfType<IrClassType>().Single(type => type.Name == "A");
    Assert.Multiple(() => {
      Assert.That(type.Field("_used")!.Visibility, Is.EqualTo(IrVisibility.Internal));
      Assert.That(type.Field("_own")!.Visibility, Is.EqualTo(IrVisibility.Private));
      Assert.That(type.Methods.Single(method => method.Name == "Own").Visibility, Is.EqualTo(IrVisibility.Private));
    });
  }

  /// <summary>Test design 4: a class inside a class keeps its own private members, and a derived one what it has from its base class.</summary>
  [Test]
  public void Visibility_IsKeptWhereTheTypeReachesTheMemberItself() {
    var (module, _) = AgreesWithDotNet("public class A { protected int Have() => 4; protected int Lend() => 5; public class B : A { public int G(A a) => Have() + this.Have() + base.Have() + a.Lend(); public class C { int _own = 2; public int H() => _own; } } }",
      "return new A.B().G(new A()) * 10 + new A.B.C().H() + n;");
    var types = module.Types.OfType<IrClassType>().ToDictionary(type => type.Name);
    Assert.Multiple(() => {
      Assert.That(types["C"].Field("_own")!.Visibility, Is.EqualTo(IrVisibility.Private));
      Assert.That(types["A"].Methods.Single(method => method.Name == "Have").Visibility, Is.EqualTo(IrVisibility.Protected));
      Assert.That(types["A"].Methods.Single(method => method.Name == "Lend").Visibility, Is.EqualTo(IrVisibility.Internal));
    });
  }

  /// <summary>Test design 5: a file without a static class of its own is named after its first class, a static class inside one is no host.</summary>
  [TestCase("public class A { static class T { public static int Of(int x) => x + 1; } public int G(int n) => T.Of(n); }", IrVisibility.Public)]
  [TestCase("class A { public class B { } static class T { public static int Of(int x) => x + 1; } private class N { } public int G(int n) => T.Of(n); }", IrVisibility.Public)]
  public void File_WithoutAStaticClass_IsNamedAfterItsClass(string source, IrVisibility visibility) {
    var module = PrototypeFixture.Import("A.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Name, Is.EqualTo("AModule"));
    var types = module.Types.OfType<IrClassType>().ToDictionary(type => type.Name, type => type.Visibility);
    Assert.That(types["A"], Is.EqualTo(visibility));
    if (types.TryGetValue("N", out var hidden))
      Assert.That((hidden, types["B"]), Is.EqualTo((IrVisibility.Private, IrVisibility.Public)));

    GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
  }

  /// <summary>Test design 6: the types that stay refused, by name.</summary>
  [TestCase("public sealed class A<T> { public sealed class N { } } ", "a type nested in a generic class", "return new A<int>() == null ? 1 : n;")]
  [TestCase("public interface A { enum K { X } }", "a type nested in an interface")]
  [TestCase("public struct A { public struct N { } }", "a type nested in a struct")]
  [TestCase("public class A { protected class N { } }", "a protected class")]
  [TestCase("public class A { public delegate T D<T>(T x); }", "a generic delegate type")]
  [TestCase("public class A { static class T<U> { } }", "a generic class")]
  public void Type_IsRefusedByName(string types, string what, string body = "return n;")
    => Assert.That(Refusal(types, body), Is.EqualTo($"'{what}' is not supported yet"));

}
