using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Classes that implement a member of an interface by one of their base class, which does not name the interface
/// (#3657): what the module computes, interpreted and written back as C#, against the C# compiler's build.
/// </summary>
[TestFixture]
public sealed class CSharpBorrowedMemberTests {

  private const string Get = "public interface I { int P { get; } } ";
  private const string Call = "public interface I { int M(int k); } ";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = $"using System; {types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IrClassType ClassOf(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(type => type.Name == name);

  /// <summary>Test design 1: methods, computed and automatic properties of the base class.</summary>
  [TestCase(Get + "public class A { public int P => 3; } public class B : A, I { }", "I i = new B(); return i.P + n;", TestName = "a computed property")]
  [TestCase(Get + "public class A { public int P { get; } = 3; } public class B : A, I { }", "I i = new B(); return i.P + n;", TestName = "an automatic property")]
  [TestCase("public interface I { int P { get; set; } } public class A { public int P { get; set; } = 3; public int G() => P * 2; } public class B : A, I { }", "var b = new B(); I i = b; i.P += n; b.P++; return i.P * 100 + b.G();", TestName = "an automatic property that is written")]
  [TestCase("public interface I { int P { get; set; } } public class A { private int v; public int P { get { return v; } set { v = value * 2; } } } public class B : A, I { }", "I i = new B(); i.P = n; return i.P;", TestName = "written accessors")]
  [TestCase(Get + "public class A { public int P { get; set; } } public class B : A, I { }", "var b = new B(); b.P = n; I i = b; return i.P;", TestName = "a setter the interface does not have")]
  [TestCase(Get + "public class A { public int P { get; private set; } public void Set(int v) { P = v; } } public class B : A, I { }", "var b = new B(); b.Set(n); I i = b; return i.P;", TestName = "a private setter")]
  [TestCase(Call + "public class A { private int s = 2; public int M(int k) { s += k; return s; } } public class B : A, I { }", "I i = new B(); i.M(n); return i.M(1);", TestName = "a method")]
  [TestCase("public interface I { void M(int k); } public class A { public int S; public void M(int k) { S += k; } } public class B : A, I { }", "var b = new B(); I i = b; i.M(n); b.M(2); return b.S;", TestName = "a method without a value")]
  [TestCase("public interface I { int M(int k); int M(int k, int l); } public class A { public int M(int k) => k * 2; public int M(int k, int l) => k * 10 + l; } public class B : A, I { }", "I i = new B(); return i.M(n) + i.M(n, 4);", TestName = "overloads")]
  [TestCase("public interface I { int M(int[] a, string s); } public class A { public int M(int[] a, string s) { a[0]++; return a[0] + s.Length; } } public class B : A, I { }", "I i = new B(); var a = new int[] { n }; return i.M(a, \"ab\") * 10 + a[0];", TestName = "an array and a string")]
  [TestCase("public interface I { byte[] M(int k); } public class A { public byte[] M(int k) => new byte[] { 1, (byte)k }; } public class B : A, I { }", "I i = new B(); return i.M(n)[1] + i.M(n).Length;", TestName = "an array as the result")]
  [TestCase("public interface I { int M(ReadOnlySpan<byte> s, bool b = true, double d = 0.5); } public class A { public int M(ReadOnlySpan<byte> s, bool b = true, double d = 0.5) => b ? s.Length : (int)(d * 4); } public class B : A, I { }", "I i = new B(); var b = new B(); return i.M(new byte[] { 1, 2 }) * 100 + b.M(new byte[1]) * 10 + i.M(new byte[3], false) + n;", TestName = "a span and default values")]
  [TestCase("public struct V { public int X; public int Y; } public interface I { V P { get; set; } } public class A { public V P { get; set; } } public class B : A, I { }", "I i = new B(); var v = new V(); v.X = n; v.Y = 2; i.P = v; return i.P.X * 10 + i.P.Y;", TestName = "a struct")]
  [TestCase(Get + "public class A { private int v = 2; private static int s = 3; private int W => v * 2; private int G(int k) => k + s; public int P { get { var t = 0; for (var i = 0; i < 3; ++i) t += G(i) + W; return t; } } } public class B : A, I { }", "I i = new B(); return i.P + n;", TestName = "an accessor that uses private members")]
  [TestCase("public interface I { int P { set; } int Q { get; } } public class A { public int P { get; set; } public int Q => P + 1; } public class B : A, I { }", "I i = new B(); i.P = n; return i.Q;", TestName = "a setter alone")]
  [TestCase("public interface I { int P { get; init; } } public class A { public int P { get; init; } = 4; } public class B : A, I { }", "I i = new B { P = n }; I j = new B(); return i.P * 10 + j.P;", TestName = "get and init")]
  public void Member_ImplementsTheInterface(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: where the member stands in the hierarchy, and how it is dispatched there.</summary>
  [TestCase(Call + "public class A { public int M(int k) => k + 1; } public class B : A { } public class C : B, I { }", "I i = new C(); return i.M(n);", TestName = "two classes above")]
  [TestCase(Call + "public class A { public int M(int k) => k + 1; } public class B : A, I { } public class C : B { } public class D : A, I { }", "I i = new C(); I j = new D(); A a = new A(); return i.M(n) * 100 + j.M(n) * 10 + a.M(n);", TestName = "two classes that borrow it")]
  [TestCase(Call + "public interface J { int M(int k); } public class A { public int M(int k) => k + 1; } public class B : A, I { } public class C : B, J { }", "J j = new C(); I i = new C(); return j.M(n) * 10 + i.M(n);", TestName = "a second interface further down")]
  [TestCase(Call + "public interface J { int M(int k); } public class A { public int M(int k) => k + 1; } public class B : A, I, J { }", "var b = new B(); I i = b; J j = b; return i.M(n) * 10 + j.M(n);", TestName = "two interfaces at once")]
  [TestCase(Call + "public interface J : I { int N(); } public class A { public int M(int k) => k + 1; } public class B : A, J { public int N() => M(2); }", "J j = new B(); return j.M(n) * 10 + j.N();", TestName = "an inherited interface, one member of the class itself")]
  [TestCase(Call + "public class A { public virtual int M(int k) => k + 1; } public class B : A, I { } public class C : B { public override int M(int k) => k * 3; }", "I i = new B(); I j = new C(); return i.M(n) * 100 + j.M(n);", TestName = "a virtual method overridden further down")]
  [TestCase(Call + "public class A { public virtual int M(int k) => k + 1; } public class B : A { public override int M(int k) => base.M(k) * 2; } public class C : B, I { }", "I i = new C(); return i.M(n);", TestName = "an override")]
  [TestCase(Call + "public abstract class A { public abstract int M(int k); } public class B : A, I { public override int M(int k) => k * 7; }", "I i = new B(); return i.M(n);", TestName = "an abstract method the class overrides")]
  [TestCase(Call + "public abstract class A { public abstract int M(int k); } public abstract class B : A, I { } public class C : B { public override int M(int k) => k * 7; }", "I i = new C(); return i.M(n);", TestName = "an abstract method a class further down overrides")]
  [TestCase(Call + "public class A : I { public int M(int k) => k + 1; } public class B : A, I { }", "I i = new B(); return i.M(n);", TestName = "a base class that names the interface too")]
  [TestCase(Call + "public class A { public int S; public A() { S = M(4); } public int M(int k) => k + S; } public class B : A, I { public int Q = 5; }", "I i = new B(); return i.M(n);", TestName = "called by the constructor of the base class")]
  [TestCase(Call + "public class A { public int M(int k) => k + 1; } public class B : A, I { public int N(int k) => base.M(k) * 10 + M(k) + this.M(1); }", "return new B().N(n);", TestName = "called through base")]
  [TestCase(Call + "public class A { public int S; public int M(int k) { S += k; return S; } } public class B : A, I { public B(int k) { S = M(k) * 2; } }", "I i = new B(n); return i.M(1);", TestName = "called by the constructor of the class itself")]
  [TestCase(Call + "public abstract class A { public abstract int M(int k); } public abstract class B : A, I { } public class C : B { public override int M(int k) => k * 7; } public class D : C { public override int M(int k) => base.M(k) + 1; }", "I i = new C(); I j = new D(); return i.M(n) * 100 + j.M(n);", TestName = "an abstract method overridden twice further down")]
  public void Member_StandsInAHierarchy(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: the shape in the IR - a slot of the base class, filled by a call of it - and a class that borrows nothing.</summary>
  [Test]
  public void BorrowedMethod_IsOverriddenByACallOfIt() {
    var module = AgreesWithDotNet(Call + "public class A { public int M(int k) => k + 1; public int N() => 2; } public class B : A, I { }", "I i = new B(); return i.M(n);");
    var (lent, kept) = (ClassOf(module, "A").Methods[0], ClassOf(module, "A").Methods[1]);
    var made = ClassOf(module, "B").Methods.Single();
    Assert.Multiple(() => {
      Assert.That(lent.Dispatch, Is.EqualTo(IrDispatch.Virtual));
      Assert.That(kept.Dispatch, Is.EqualTo(IrDispatch.Instance));
      Assert.That(made.Dispatch, Is.EqualTo(IrDispatch.Override));
      Assert.That(made.Overrides, Is.SameAs(lent));
      Assert.That(made.Implements.Single().Name, Is.EqualTo("M"));
      Assert.That(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, Does.Contain("public override int M(int k) => base.M(k);"));
    });
  }

  /// <summary>Test design 4: members no override can be written for.</summary>
  [TestCase(Call + "public class A { public virtual int M(int k) => k; } public class B : A { public sealed override int M(int k) => 2; } public class C : B, I { }", "I i = new C(); return i.M(n);", "a sealed override of a base class that implements I.M")]
  [TestCase("public interface I { System.Threading.Tasks.Task<int> M(int k); } public class A { public async System.Threading.Tasks.Task<int> M(int k) { await System.Threading.Tasks.Task.Yield(); return k; } } public class B : A, I { }", "return n;", "a async method")]
  [TestCase("public interface I { System.Collections.Generic.IEnumerable<int> M(int k); } public class A { public System.Collections.Generic.IEnumerable<int> M(int k) { yield return k; } } public class B : A, I { }", "return n;", "an iterator of a base class that implements a member of an interface")]
  [TestCase(Get + "public class Z { public int Q => 1; } public class A : Z { public int P => base.Q; } public class B : A, I { }", "return n;", "a property of a base class that implements I.P with 'base' or a private type")]
  [TestCase(Get + "public class A { private enum K { X } public int P => (int)K.X; } public class B : A, I { }", "return n;", "a property of a base class that implements I.P with 'base' or a private type")]
  [TestCase("public interface I { string Message { get; } } public class E : Exception, I { public E() : base(\"x\") { } }", "I i = new E(); return i.Message.Length;", "a member of Exception that implements I.Message")]
  [TestCase("public interface I { int M(int k); event Action E; } public class A { public int M(int k) => k; public event Action E; } public class B : A, I { }", "return n;", "an event")]
  public void Member_IsRefused(string types, string body, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", $"using System; {types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}");
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{reason}' is not supported yet"));
  }

}
