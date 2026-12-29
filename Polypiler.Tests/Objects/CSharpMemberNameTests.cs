using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// The names of the functions of overloads in a class beside members that end in a number (#3070): what the
/// module computes against the C# compiler's build of the same source, and the names themselves.
/// </summary>
[TestFixture]
public sealed class CSharpMemberNameTests {

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = $"{types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var call = new PrototypeCall("F", [5]);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
    return module;
  }

  private static string[] Names(IrModule module) => [.. module.Functions.Select(function => function.Name).Where(name => name.StartsWith("A."))];

  /// <summary>Test design 1 to 3: the declared name wins wherever it stands; the overload takes the next number.</summary>
  [TestCase("public int Get() => 1; public int Get(int x) => x; public int Get2() => 3;", "A.Get A.Get3 A.Get2 A.ctor", TestName = "a method after the overloads")]
  [TestCase("public int Get2() => 3; public int Get() => 1; public int Get(int x) => x;", "A.Get2 A.Get A.Get3 A.ctor", TestName = "a method before them")]
  [TestCase("public int Get() => 1; public int Get(int x) => x; public int Get2() => 3; public int Get3() => 4;", "A.Get A.Get4 A.Get2 A.Get3 A.ctor", TestName = "two numbers taken")]
  [TestCase("public int Get() => 1; public int Get(int x) => x; public int Get2() => 3; public int Get2(int x) => x * 9;", "A.Get A.Get3 A.Get2 A.Get22 A.ctor", TestName = "overloads of both names")]
  [TestCase("public int Get() => 1; public int Get(int x) => x; static int Get2 = 3; public int Use() => Get2++;", "A.Get A.Get3 A.Use A.ctor", TestName = "a static field")]
  [TestCase("public int Get() => 1; public int Get(int x) => x; public int Get(long x) => (int)x + 1;", "A.Get A.Get2 A.Get3 A.ctor", TestName = "no name taken")]
  public void Overload_LeavesADeclaredNameAlone(string members, string names) {
    var module = AgreesWithDotNet($"public sealed class A {{ {members} }}", $"var a = new A(); return a.Get() + a.Get(n) * 10 {(members.Contains("Get2()") ? "+ a.Get2() * 100" : "")};");
    Assert.That(string.Join(" ", Names(module)), Is.EqualTo(names));
  }

  /// <summary>Test design 4: constructors beside members called <c>ctor</c> and <c>ctor2</c>.</summary>
  [TestCase("public int ctor2() => _v; public int Get() => ctor2();", "A.ctor2 A.Get A.ctor A.ctor3")]
  [TestCase("public int ctor() => _v; public int Get() => ctor();", "A.ctor A.Get A.ctor2 A.ctor3")]
  [TestCase("static int ctor = 7; public int Get() => ctor++ + _v;", "A.Get A.ctor2 A.ctor3")]
  public void Constructor_LeavesADeclaredNameAlone(string members, string names) {
    var module = AgreesWithDotNet($"public sealed class A {{ int _v; {members} public A() {{ _v = 1; }} public A(int v) {{ _v = v; }} }}", "return new A().Get() * 10 + new A(n).Get();");
    Assert.That(string.Join(" ", Names(module)), Is.EqualTo(names));
  }

  /// <summary>Test design 5: the methods of an interface and of the classes behind it, an explicit implementation among them.</summary>
  [TestCase("public int Get2() => 3;")]
  [TestCase("int I.Get2() => 4;")]
  public void Interface_LeavesADeclaredNameAlone(string second)
    => AgreesWithDotNet($"public interface I {{ int Get(); int Get(int x); int Get2(); }} public sealed class A : I {{ public int Get() => 1; public int Get(int x) => x; {second} }}",
      "I a = new A(); return a.Get() + a.Get(n) * 10 + a.Get2() * 100;");

}
