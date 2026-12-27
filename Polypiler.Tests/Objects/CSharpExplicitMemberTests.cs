using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// Explicit implementations of the members of an interface: a property is one like a method is, named as
/// the property of the interface, and one that shares its name with another member, which C# keeps apart
/// and the IR does not, is refused by name instead of being called for it (#3313).
/// </summary>
[TestFixture]
public sealed class CSharpExplicitMemberTests {

  private const string _counter = "public interface I { int P { get; set; } } ";

  private static string Source(string types, string body) => $"public static class Snippet {{ public static int F(int n) {{ {body} }} }} {types}";

  /// <summary>The source by the interpreter and, written back as C#, by the C# compiler's build, against the build of the source.</summary>
  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = Source(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string[] Refusals(string types, string body = "return n;") {
    var result = CSharpFrontend.Import("Snippet.cs", Source(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
    return [.. result.Diagnostics.Select(diagnostic => diagnostic.Message)];
  }

  /// <summary>Test design 1 to 3: the forms of a property, read and written through the interface.</summary>
  [TestCase("public interface I { uint P { get; } } public sealed class A : I { public ulong Q => 0x1_0000_0007UL; uint I.P => (uint)this.Q; }",
    "var a = new A(); I i = a; return (int)i.P + (int)(a.Q >> 32) * 10 + n;", TestName = "an arrow beside a wider property")]
  [TestCase(_counter + "public sealed class A : I { int _v; int I.P { get { return _v + 1; } set { _v = value * 2; } } }", "I i = new A(); i.P = n; i.P += 3; return i.P;", TestName = "accessors with blocks")]
  [TestCase(_counter + "public sealed class A : I { int _v; int I.P { get => _v + 1; set => _v = value * 2; } }", "I i = new A(); i.P = n; ++i.P; return i.P;", TestName = "accessors with arrows")]
  [TestCase("public interface I { int P { set; } } public sealed class A : I { public int V; int I.P { set => V = value; } }", "var a = new A(); I i = a; i.P = n; return a.V;", TestName = "a setter alone")]
  [TestCase("public interface I { int P { get; } } public interface J : I { } public sealed class A : J { int I.P => 4; }", "J j = new A(); return j.P + n;", TestName = "a property of an inherited interface")]
  [TestCase("public interface I { int P { get; } } public interface J { int Q { get; } } public sealed class A : I, J { int I.P => 4; int J.Q => 9; }",
    "var a = new A(); I i = a; J j = a; return i.P * 10 + j.Q + n;", TestName = "properties of two interfaces")]
  [TestCase("public interface I { int P { get; } } public sealed class A : I { int I.P => 4; } public sealed class B : I { public int P => 6; }",
    "I a = new A(); I b = new B(); return a.P * 10 + b.P + n;", TestName = "beside a class with an implicit implementation")]
  [TestCase("public interface I { int P { get; } } public class A : I { int I.P => 4; } public sealed class B : A { public int Q => 6; }",
    "var b = new B(); I i = b; return i.P * 10 + b.Q + n;", TestName = "inherited by a class without a member of the name")]
  public void Property_AgreesWithDotNet(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 4: the property and its accessors have the name of the property of the interface and are public, as an explicit method is.</summary>
  [Test]
  public void Property_IsNamedAsThePropertyOfTheInterface() {
    var module = AgreesWithDotNet(_counter + "public sealed class A : I { int I.P { get => 1; set { } } }", "I i = new A(); return i.P + n;");
    var type = module.Types.OfType<IrClassType>().Single(type => type.Name == "A");
    Assert.That(type.Properties.Select(property => (property.Name, property.Visibility)), Is.EqualTo(new[] { ("P", IrVisibility.Public) }));
    Assert.That(type.Methods.Select(method => (method.Name, method.Function, method.Implements.Count)), Is.EqualTo(new[] { ("P", "A.get_P", 1), ("P", "A.set_P", 1) }));
  }

  /// <summary>Test design 5: overloads of a method that is implemented explicitly keep their own parameters.</summary>
  [TestCase("public interface I { int M(); } public sealed class A : I { int I.M() => 1; public int M(int x) => x; }", "var a = new A(); I i = a; return i.M() * 10 + a.M(n);")]
  [TestCase("public interface I { int M(int x); } public sealed class A : I { int I.M(int x) => 1; public int M(uint x) => 2; }", "var a = new A(); I i = a; return i.M(n) * 10 + a.M((uint)n);")]
  public void Overload_OfAnExplicitMethod_AgreesWithDotNet(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 6: an explicit implementation and a member of its name in the same class.</summary>
  [TestCase("public interface I { int P { get; } } public sealed class A : I { public int P => 2; int I.P => 1; }", "P")]
  [TestCase("public interface I { int P { get; } } public sealed class A : I { int I.P => 1; public int P { get; set; } }", "P")]
  [TestCase("public interface I { int P { get; } } public sealed class A : I { int I.P => 1; public int P; }", "P")]
  [TestCase("public interface I { int P { get; } } public sealed class A : I { int I.P => 1; public int P() => 2; }", "P")]
  [TestCase("public interface I { int P { get; } } public interface J { int P { get; } } public sealed class A : I, J { int I.P => 1; int J.P => 2; }", "P")]
  [TestCase("public interface I { int M(); } public sealed class A : I { int I.M() => 1; public int M() => 2; }", "M")]
  [TestCase("public interface I { int M(); } public sealed class A : I { int I.M() => 1; public int M => 2; }", "M")]
  [TestCase("public interface I { int M(); } public interface J { int M(); } public sealed class A : I, J { int I.M() => 1; int J.M() => 2; }", "M")]
  public void Implementation_BesideAMemberOfItsName_IsRefused(string types, string name)
    => Assert.That(Refusals(types), Has.Some.EqualTo($"'an explicit implementation beside a member of its name, {name}' is not supported yet"));

  /// <summary>Test design 7: an explicit implementation and a member of its name in a base class, either way round.</summary>
  [TestCase("public interface I { int P { get; } } public class A : I { int I.P => 1; } public sealed class B : A { public int P => 2; }")]
  [TestCase("public interface I { int P { get; } } public class A : I { public int P => 1; } public sealed class B : A, I { int I.P => 2; }")]
  [TestCase("public interface I { int P { get; } } public class A : I { int I.P => 1; } public sealed class B : A, I { int I.P => 2; }")]
  [TestCase("public interface I { int P { get; } } public class A : I { int I.P => 1; } public sealed class B : A { public int P; }")]
  [TestCase("public interface I { int M(); } public class A : I { int I.M() => 1; } public class B : A { } public sealed class D : B { public int M() => 2; }")]
  [TestCase("public interface I { int M(); } public class A : I { public int M() => 1; } public sealed class B : A, I { int I.M() => 2; }")]
  [TestCase("public interface I { int M(); } public class A : I { int I.M() => 1; } public sealed class B : A, I { int I.M() => 2; }")]
  public void Implementation_OverAMemberOfItsName_IsRefused(string types)
    => Assert.That(Refusals(types), Has.Some.EqualTo("'new member hiding' is not supported yet"));

  /// <summary>Test design 8: an automatic property stays refused, explicit or not.</summary>
  [TestCase("public sealed class A : I { int I.P { get; set; } }")]
  [TestCase("public sealed class A : I { public int P { get; set; } }")]
  public void AutomaticProperty_IsRefused(string type)
    => Assert.That(Refusals(_counter + type), Has.Some.EqualTo("'an auto-property that implements a property of an interface' is not supported yet"));

}
