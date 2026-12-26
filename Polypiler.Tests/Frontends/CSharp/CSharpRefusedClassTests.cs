using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Code that creates an object of a class the import refuses (#3139): the refusal of the class is reported with
/// the place that needs it, not an internal error.
/// </summary>
[TestFixture]
public sealed class CSharpRefusedClassTests {

  private const string _refused = "public sealed class A { protected int v; public int Z { get; set; } } ";

  /// <summary>Test design 2 to 5: every way to create the object, and a member a refused base class declares.</summary>
  [TestCase(_refused, "var a = new A { Z = n }; return n;", "a new object of A, which is refused", TestName = "an object initializer of a local")]
  [TestCase(_refused, "A a; a = new A { Z = n }; return n;", "a new object of A, which is refused", TestName = "an object initializer that is assigned")]
  [TestCase(_refused, "A a = new() { Z = n }; return n;", "a new object of A, which is refused", TestName = "a target-typed object initializer")]
  [TestCase(_refused, "var a = new A(); return n;", "a new object of A, which is refused", TestName = "a creation without an initializer")]
  [TestCase(_refused + "public static class M { public static X Make<X>() where X : new() => new X(); } ", "var a = M.Make<A>(); return n;", "a new object of A, which is refused", TestName = "new T() in a generic method")]
  [TestCase(_refused + "public sealed class B<X> where X : new() { public X V = new X(); } ", "var b = new B<A>(); return n;", "a new object of A, which is refused", TestName = "new T() in a generic class")]
  [TestCase("public class B { protected int v; public int Z; } public sealed class A : B { public A() { } } ", "var a = new A { Z = n }; return n;", "which is refused", TestName = "a member of a refused base class")]
  public void ObjectOfARefusedClass_ReportsTheRefusal(string types, string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo("PLY1002"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a protected field").And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Test design 1: the same creations of a class that is not refused compute what the C# compiler's build does.</summary>
  [TestCase("", "var a = new A { Z = n }; return a.Z;"), TestCase("", "A a; a = new A { Z = n }; return a.Z;"), TestCase("static class M { public static X Make<X>() where X : new() => new X(); } ", "var a = M.Make<A>(); return a.Z + n;")]
  public void ObjectOfASupportedClass_AgreesWithDotNet(string types, string body) {
    var source = Source("public sealed class A { public int Z { get; set; } } " + types, body);
    var call = new PrototypeCall("F", [5]);
    Assert.That(PrototypeFixture.InterpretedOutcome(PrototypeFixture.Import("Snippet.cs", source), call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>A class derived from a refused class, directly or not, with an implicit and a written base call, is refused with it (#3214).</summary>
  [TestCase("public class C : B { } ", "deriving from B, which is refused", TestName = "an implicit base call")]
  [TestCase("public class C : B { public C() : base() { } } ", "deriving from B, which is refused", TestName = "a written base call")]
  [TestCase("public class D : B { } public class C : D { } ", "deriving from B, which is refused", TestName = "a refused class two levels above")]
  public void ClassDerivedFromARefusedClass_ReportsTheRefusal(string derived, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source("public class A { public int M(int[] a) => 1; public int M(string s) => 2; } public class B : A { public int M(int x) => x; } " + derived, "return new C().M(n);"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo("PLY1002"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("new member hiding").And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

  /// <summary>The same hierarchy without the overloads that hide each other imports and computes what the C# compiler's build does (#3214).</summary>
  [Test]
  public void ClassDerivedFromASupportedClass_AgreesWithDotNet() {
    var source = Source("public class A { public int N(int[] a) => 1; } public class B : A { public int M(int x) => x; } public class C : B { } ", "return new C().M(n);");
    var call = new PrototypeCall("F", [5]);
    Assert.That(PrototypeFixture.InterpretedOutcome(PrototypeFixture.Import("Snippet.cs", source), call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>The class <c>Snippet</c> stands first: the first public static class is the module.</summary>
  private static string Source(string types, string body) => $"public static class Snippet {{ public static int F(int n) {{ {body} }} }} {types}";

}
