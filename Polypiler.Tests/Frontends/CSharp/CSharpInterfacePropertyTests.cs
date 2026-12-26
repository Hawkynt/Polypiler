using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Automatic properties that implement a property of an interface (#3651): what the module computes, interpreted
/// and written back as C#, against the C# compiler's build of the same source, and the shape they have in the IR.
/// </summary>
[TestFixture]
public sealed class CSharpInterfacePropertyTests {

  private const string Get = "public interface I { int P { get; } } ";
  private const string GetSet = "public interface I { int P { get; set; } } ";

  private static string Snippet(string types, string body) => $"{types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = Snippet(types, body);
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

  /// <summary>Test design 1: the types of the value, given by an initializer or by the constructor.</summary>
  [TestCase("public int P { get; } = 8;", "int")]
  [TestCase("public byte[] P { get; } = { 1, 5, 4 };", "byte[]", "i.P[1] + i.P.Length")]
  [TestCase("public int[] P { get; } = new int[] { 1, 5, 4 };", "int[]", "i.P[2]")]
  [TestCase("public K P { get; } = K.B;", "K", "(int)i.P")]
  [TestCase("public string P { get; } = \"page\";", "string", "i.P.Length * 100 + i.P[1]")]
  [TestCase("public bool P { get; } = true;", "bool", "(i.P ? 1 : 2)")]
  [TestCase("public double P { get; } = 2.5;", "double", "(int)(i.P * 4)")]
  [TestCase("public int P { get; } public A() { P = 3; P = P * 7; }", "int")]
  [TestCase("public string P { get; } public A() { P = \"page\"; }", "string", "i.P.Length")]
  public void Value_IsReadThroughTheInterface(string members, string type, string read = "i.P")
    => AgreesWithDotNet($"public enum K {{ A, B = 4 }} public interface I {{ {type} P {{ get; }} }} public class A : I {{ {members} }}", $"I i = new A(); return {read} + n;");

  /// <summary>Test design 2: the accessors, and how the property comes to implement the one of the interface.</summary>
  [TestCase(GetSet + "public class A : I { public int P { get; set; } = 2; }", "I i = new A(); i.P += n; i.P = i.P * 3; ++i.P; return i.P;", TestName = "get and set")]
  [TestCase(Get + "public class A : I { public int P { get; set; } }", "var a = new A(); a.P = n; I i = a; return i.P;", TestName = "a setter the interface does not have")]
  [TestCase("public interface I { int P { set; } } public class A : I { public int P { get; set; } }", "var a = new A(); I i = a; i.P = n; return a.P + 1;", TestName = "a getter the interface does not have")]
  [TestCase("public interface I { int P { get; init; } } public class A : I { public int P { get; init; } = 4; }", "I i = new A { P = n }; I j = new A(); return i.P * 10 + j.P;", TestName = "get and init")]
  [TestCase(Get + "public class A : I { public int P { get; private set; } public void Set(int v) { P = v; ++P; P -= 4; } }", "var a = new A(); a.Set(n); I i = a; return i.P;", TestName = "get and private set")]
  [TestCase(GetSet + "public class A : I { int I.P { get; set; } = 6; }", "I i = new A(); i.P += n; return i.P;", TestName = "explicit")]
  [TestCase(Get + "public interface J { int P { get; } int Q { get; } } public class A : I, J { public int P { get; } = 3; public int Q { get; } = 5; }",
    "var a = new A(); I i = a; J j = a; return i.P * 100 + j.P * 10 + j.Q + n;", TestName = "two interfaces")]
  [TestCase(Get + "public interface J : I { } public class A : J { public int P { get; } = 3; }", "J j = new A(); return j.P + n;", TestName = "an inherited interface")]
  [TestCase(Get + "public class A(int p) : I { public int P { get; } = p * 2; }", "I i = new A(n); return i.P;", TestName = "a primary constructor")]
  public void Property_ImplementsTheOneOfTheInterface(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: the places a property is read and written from.</summary>
  [TestCase("", "var a = new A(); a.P = n; a.P += 2; a.P++; return a.P;", TestName = "outside")]
  [TestCase("public int G(int n) { P = n; this.P += 2; var before = P++; return before * 100 + --this.P; }", "return new A().G(n);", TestName = "inside")]
  [TestCase("public int G(A o) { o.P = P + 2; o.P *= 3; return o.P - P; }", "return new A().G(new A()) + n;", TestName = "inside, of another object")]
  [TestCase("public static A Of(int n) { var a = new A { P = n }; return a; }", "return A.Of(n).P;", TestName = "inside, in an object initializer")]
  [TestCase("public A Next; public int G() => Next?.P ?? -1;", "var a = new A(); if (n > 0) { var o = new A { P = n }; a.Next = o; } return a.G();", TestName = "inside, of an object that may be null")]
  [TestCase("", "var b = new B(); b.P = n; return b.H() * 10 + b.P;", TestName = "in a derived class")]
  [TestCase("public A O; public int Q; public int G() { Q = P = 4; return Q + P; }", "var a = new A(); a.O = new A(); a.Q = a.O.P = n; return a.O.P * 100 + a.Q + a.G();", TestName = "in a chain of assignments")]
  [TestCase("", "A a = n > 2 ? new A() : null; return a.P;", TestName = "of null")]
  public void Property_IsUsed(string members, string body)
    => AgreesWithDotNet(GetSet + $"public class A : I {{ public int P {{ get; set; }} = 1; {members} }} public class B : A {{ public int H() {{ P += 2; ++this.P; base.P = base.P * 2; return P; }} }}", body);

  /// <summary>Test design 3: a property where its value, its class or its use is of another kind.</summary>
  [TestCase("public struct V { public int X; public int Y; } public interface I { V P { get; } } public class A : I { public V P { get; } = new V { X = 2, Y = 3 }; public int G() => P.X * 10 + this.P.Y; }", "public static int F(int n) { var a = new A(); I i = a; return a.G() * 100 + i.P.X * 10 + a.P.Y + n; }", TestName = "a struct")]
  [TestCase("public interface I { int P { get; } } public class A(int _p) : I { public int P { get; } = _p * 2; public int G() => _p + P; }", "public static int F(int n) { var a = new A(n); return a.G() * 10 + a.P; }", TestName = "a parameter with the name of the field")]
  [TestCase("public interface I { int P { get; } } public abstract class A : I { public int P { get; protected set; } = 1; public abstract int M(); } public class B : A { public override int M() { P = 7; return P; } }", "public static int F(int n) { A a = new B(); I i = a; return i.P * 100 + a.M() * 10 + i.P + n; }", TestName = "an abstract class with a protected setter")]
  [TestCase("public interface I { int P { get; } } public class A : I { public int P { get; } = 4; }", "static int G<T>(T t) where T : I => t.P * 2; public static int F(int n) => G(new A()) + n;", TestName = "through a type argument")]
  [TestCase("public interface I { byte[] P { get; } } public class A : I { public byte[] P { get; } = { 1, 2, 3 }; public int G() { System.Span<byte> s = P; s[0] = 9; return P[0]; } }", "public static int F(int n) { var a = new A(); I i = a; var g = a.G(); i.P[1] += 5; return g * 100 + a.P[1] * 10 + a.P.AsSpan(1).Length + n; }", TestName = "an array viewed and written")]
  [TestCase("public interface I { int P { get; } } public class A : I { public int P { get; } public A(int n) { P = n; P += 2; P++; } }", "public static int F(int n) { I i = new A(n); return i.P; }", TestName = "written and read in the constructor")]
  [TestCase("public interface I { int P { get; } } public class A : I { public int P { get; set; } = 3; } public class B : A, I { public B() { P = 9; } }", "public static int F(int n) { I i = new B(); return i.P + n; }", TestName = "a derived class that names the interface again")]
  public void Property_MeetsOtherConstructs(string types, string members) {
    var source = $"using System; {types} public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }
  }

  /// <summary>An object made with an initializer for a variable of an interface or a base class, which has no field and no accessor of the object.</summary>
  [TestCase("I i = new A { P = n, Q = 2 }; return i.P;")]
  [TestCase("A a = new B { P = n, Q = 2, R = 3 }; a.P += a.Q; return a.P;")]
  [TestCase("A a; a = new B { P = n, R = 3 }; return a.P;")]
  public void ObjectInitializer_OfAVariableOfAnotherType_AgreesWithDotNet(string body)
    => AgreesWithDotNet(GetSet + "public class A : I { public int P { get; set; } public int Q; } public class B : A { public int R; }", body);

  /// <summary>An array written as a list alone, <c>{ 1, 2 }</c>, of a field and of a property, in a derived class and none of its elements among them.</summary>
  [Test]
  public void ArrayInitializer_WithoutATypeName_AgreesWithDotNet() => AgreesWithDotNet(
    "public class A { public int[] V = { 3, 4, 5 }; public byte[] P { get; } = { }; } public class B : A { long[] _w = { 7, 8 }; public int G(int n) { _w[0] += n; return V[2] * 100 + (int)_w[0] + _w.Length + P.Length; } }",
    "return new B().G(n) + new B().G(0);");

  /// <summary>Test design 4: the field has a name nothing else has.</summary>
  [TestCase("int _p = 3; public int P { get; } = 4; public int G() => _p * 10 + P;", "_p2")]
  [TestCase("public int p { get; } = 3; public int P { get; } = 4; public int G() => p * 10 + P;", "_p", "_p2")]
  [TestCase("public int P { get; } = 4; int _p() => 3; int _p2 = 5; public int G() => _p() * 10 + P + _p2;", "_p3")]
  public void Field_HasANameOfItsOwn(string members, params string[] names) {
    var module = AgreesWithDotNet($"public interface I {{ int P {{ get; }} }} public interface J {{ int p {{ get; }} }} public class A : I{(members.Contains("int p ") ? ", J" : "")} {{ {members} }}", "return new A().G() + n;");
    Assert.That(ClassOf(module, "A").Fields.Select(field => field.Name), Is.SupersetOf(names));
  }

  /// <summary>Test design 4: a field of a base class or of a derived class would be the same property of the object below ES2022.</summary>
  [TestCase("public class A { int _p = 3; public int G() => _p; } public class B : A, I { public int P { get; } = 4; }", "B")]
  [TestCase("public class A : I { public int P { get; } = 4; } public class B : A { int _p = 3; public int G() => _p; }", "A")]
  public void Field_HasNoNameOfTheHierarchy(string types, string owner) {
    var module = AgreesWithDotNet(Get + types, "var b = new B(); return b.G() * 10 + b.P + n;");
    Assert.That(ClassOf(module, owner).Fields.Select(field => field.Name), Is.EqualTo(new[] { "_p2" }));
  }

  /// <summary>Test design 5: the class reads its field, other code the accessor, and a private setter is none.</summary>
  [Test]
  public void Property_IsAPrivateFieldWithAccessors() {
    var module = AgreesWithDotNet(Get + "public class A : I { public int P { get; private set; } public int Q { get; set; } public int G(int n) { P = n; return P + Q; } }", "var a = new A(); return a.G(n) + a.P;");
    var type = ClassOf(module, "A");
    Assert.That(type.Fields.Select(field => (field.Name, field.Visibility, field.IsReadOnly)), Is.EqualTo(new[] { ("_p", IrVisibility.Private, false), ("Q", IrVisibility.Public, false) }));
    Assert.That(type.Methods.Select(method => (method.Function, method.Kind, method.Implements.Count)), Is.EqualTo(new[] { ("A.get_P", IrMethodKind.Getter, 1), ("A.G", IrMethodKind.Method, 0) }));
    // Test design 6: the property beside it that implements nothing is a field.
    Assert.That(type.Properties.Select(property => (property.Name, property.BackingField?.Name)), Is.EqualTo(new[] { ("P", null), ("Q", "Q") }));
    Assert.That(Calls("A.G"), Is.Empty);
    Assert.That(Calls("F"), Is.EqualTo(new[] { "A.G", "A.get_P" }));

    string[] Calls(string name) => [.. IrTree.Nodes(module.Functions.Single(function => function.Name == name).Body).OfType<IrMethodCall>().Select(call => call.Method.Function)];
  }

  /// <summary>Test design 5: what nothing but a constructor writes is read-only.</summary>
  [Test]
  public void Field_OfAPropertyWithoutASetter_IsReadOnly()
    => Assert.That(ClassOf(AgreesWithDotNet(Get + "public class A : I { public int P { get; } = 8; }", "I i = new A(); return i.P + n;"), "A").Fields.Single().IsReadOnly, Is.True);

  /// <summary>Test design 7: what stays refused.</summary>
  [TestCase("public class A : I { public virtual int P { get; } = 8; }", "return n;", "a virtual, abstract or overriding property")]
  [TestCase("public class A : I { public int P { get; } = 8; }", "A a = n > 0 ? new A() : null; return a?.P ?? 0;", "a null-conditional access of anything but a length, an element or a field")]
  public void Use_IsRefusedByName(string types, string body, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(Get + types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"{CSharpFrontend.Unsupported} '{reason}' is not supported yet"));
  }

}
