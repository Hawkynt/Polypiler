using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A property of a class without a declared type whose initializer names an object with supertypes (#4337): the
/// object's class is the field's type while the types of the fields are worked out, before its global exists. The
/// outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinFieldObjectsTests {

  private const string Fields = "class T {\n    private val v = S.P.X\n    private val w = S.Y\n    private val probe = { x: Int -> if (x < 0) S.P.X else S.P.Z(x) }\n    fun g(): String = \"${v == S.P.X} $v ${w.n} ${probe(-1) == S.P.X} ${probe(2) is S.P.Z}\"\n}\nclass S {\n    sealed interface P {\n        data object X : P\n        data class Z(val k: Int) : P\n    }\n    object Y : R { val n = 4; override fun r() = n }\n}\ninterface R { fun r(): Int }\nfun f(): String = T().g()\n";

  private const string Expected = "true X 4 true true";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // A data object two levels down, an object with a property one level down, both in a lambda with a data class.
  [Test]
  public void FieldsOfObjects_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Fields), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void ANestedNameThatIsNoObject_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "class T {\n  private val v = S.Q\n  fun g(): Int = 1\n}\nclass S {\n  class Q\n}\nfun f(): Int = T().g()\n").Diagnostics.Select(diagnostic => diagnostic.Message)),
      Does.Contain("'S' has no property 'Q'"));

  [Test]
  public void InCSharp_FieldsOfObjectsAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Fields), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
