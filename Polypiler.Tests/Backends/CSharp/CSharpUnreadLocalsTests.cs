using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// Locals nothing reads are not declared in the generated C# (#3887): the parameter of an inlined Kotlin lambda whose uses were
/// folded was the warning CS0219, which the profiles treat as an error. Every value is what <c>kotlinc</c> 2.4.21 prints.
/// </summary>
[TestFixture]
public sealed class CSharpUnreadLocalsTests {

  private static string Kotlin(string source) => Emitted(KotlinFrontend.Import("Snippet.kt", source).Module!);

  private static string Emitted(IrModule module) => LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;

  private static string Method(string body)
    => string.Join('\n', EmittedCSharp.Body(Emitted(CSharpFrontend.Import("T.cs", "public static class T {\n  static int n;\n  static int G(int k) { n += k; return k; }\n  public static int F(int a) { " + body + " }\n}").Module!), "F"));

  [TestCase("fun f(): Int = 41.also { println(\"x\") } + 1", "42", "int it")]
  [TestCase("fun f(): Int = 5.let { 9 }", "9", "int it")]
  [TestCase("fun f(): Int = java.io.File(\"q\").run { 9 }", "9", "int it")]
  [TestCase("fun f(): Int = 41.also { println(\"x\") } + 42.also { println(it) }", "83", "int it = 41")]
  public void TheParameterALambdaDoesNotRead_IsNotDeclared(string source, string expected, string absent) {
    foreach (var profile in new[] { CSharpProfile.Default, CSharpProfile.All[0] }) {
      var text = LegalizedCSharp.Emit(KotlinFrontend.Import("Snippet.kt", source).Module!, profile)[0].Content;
      Assert.Multiple(() => {
        Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
        Assert.That(text, Does.Not.Contain(absent));
        Assert.That(GeneratedCSharp.Compile(text, false).Outcome(new PrototypeCall("f", [])), Is.EqualTo(expected), text);
      });
    }
  }

  [Test]
  public void ALocalThatIsRead_Stays()
    => Assert.That(Kotlin("fun f(a: Int): Int { var x = a; while (x > 10) { x -= 3 }; return x }"), Does.Contain("var x = a;"));

  /// <summary>A value without an effect goes with its local, a call stays alone, and any other value keeps the declaration.</summary>
  [TestCase("int x = 1; return a;", "return a;")]
  [TestCase("int x = a + 1; int y = x; return a;", "return a;")]
  [TestCase("int x = G(a); return a;", "G(a);\nreturn a;")]
  [TestCase("int x = 1; x = 2; if (a > 1) { x = G(3); } return a;", "if (a > 1) {\nG(3);\n}\nreturn a;")]
  [TestCase("int x = 7 / a; return a;", "var x = 7 / a;\nreturn a;")]
  [TestCase("int x = 1; x = 7 / a; return a;", "int x = 1;\nx = 7 / a;\nreturn a;")]
  [TestCase("int x; x = 1; return a;", "return a;")]
  public void AnUnreadLocal_LeavesTheEffectOfItsValue(string body, string expected)
    => Assert.That(Method(body), Is.EqualTo(expected));

  /// <summary>Two scopes with one local each: only the one that does not read it loses it.</summary>
  [Test]
  public void EachScope_IsDecidedOnItsOwn() {
    var text = Method("if (a > 1) { int x = 5; a += 2; } else { int x = a; a += x; a += x; } return a;");
    Assert.Multiple(() => {
      Assert.That(text, Does.Not.Contain("x = 5"));
      Assert.That(text, Does.Contain("x = a"));
    });
  }

  /// <summary>A variable a closure captures is kept, also where only the closure writes it.</summary>
  [Test]
  public void ACapturedLocal_Stays()
    => Assert.That(Method("int x = 5; System.Action set = () => x = 6; set(); return a;"), Does.Contain("int x = 5;"));

}
