using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Imports of types nested in a class by their full name (#4320): <c>import p.q.Outer.Inner</c> makes <c>Inner</c> name
/// <c>Outer.Inner</c>, at any depth, for an enum class, a class and an object. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinNestedImportsTests {

  private const string Outer = "package p.q\n\nclass Outer {\n  enum class Inner { A, B }\n  class Box(val v: Int) { class Deep(val w: Int) }\n  object Single { const val K = 7 }\n}\n";

  private const string Main = "package p.q\n\nimport p.q.Outer.Inner\nimport p.q.Outer.Box\nimport p.q.Outer.Box.Deep\nimport p.q.Outer.Single\n\nfun f(): String = \"${Inner.B.name} ${Inner.values().size} ${Box(3).v} ${Deep(4).w} ${Single.K} ${Outer.Inner.A.name} ${listOf<Inner>(Inner.A).size}\"\n";

  private const string Expected = "B 2 3 4 7 A 1";

  private static IrModule Checked(KotlinImportResult result) => result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));

  private static IrModule OneFile() => Checked(KotlinFrontend.Import("Snippet.kt", "package p.q\n\nimport p.q.Outer.Inner\nimport p.q.Outer.Box\nimport p.q.Outer.Box.Deep\nimport p.q.Outer.Single\n\nclass Outer {\n  enum class Inner { A, B }\n  class Box(val v: Int) { class Deep(val w: Int) }\n  object Single { const val K = 7 }\n}\n\n\nfun f(): String = \"${Inner.B.name} ${Inner.values().size} ${Box(3).v} ${Deep(4).w} ${Single.K} ${Outer.Inner.A.name} ${listOf<Inner>(Inner.A).size}\"\n"));

  // An enum class, its values, a class, one nested in it, an object, the old name, a type argument.
  [Test]
  public void ImportedNestedTypes_AreFoundByTheirSimpleNames()
    => Assert.That(PrototypeFixture.InterpretedOutcome(OneFile(), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void TheDeclarationInAnotherFile_IsFoundAsWell() {
    var module = Checked(KotlinFrontend.Import([new KotlinSource("Outer.kt", Outer), new KotlinSource("Main.kt", Main)]));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(Expected));
  }

  [Test]
  public void AnImportOfNothingDeclared_ChangesNothing()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "import p.q.Missing.Inner\nfun f(): Int = Inner.size").Module, Is.Null);

  [Test]
  public void InCSharp_ImportedNestedTypesAreFound() {
    var text = LegalizedCSharp.Emit(OneFile(), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
