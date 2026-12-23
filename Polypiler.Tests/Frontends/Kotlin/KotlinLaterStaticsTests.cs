using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The initializer of a property of a class that reads a static the file lowers later (#2595): a
/// constant of the class's companion declared after the property, or one of the object a nested class
/// stands in. The type of the property is worked out before the statics are lowered, so the static's
/// type comes from its declaration or its own initializer. What kotlinc 2.4.21 prints for the same
/// classes is the expected outcome.
/// </summary>
[TestFixture]
public sealed class KotlinLaterStaticsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Companion = "class N(rate: Int) {\n  private val attack = (ATTACK * rate).toFloat()\n  val qualified = N.KNEE + KNEE\n"
    + "  val chained = SCALED + rate\n  val big = HUGE + rate\n  fun a(): Float = attack\n  private companion object {\n    const val ATTACK = 0.5\n"
    + "    const val KNEE = 3\n    val SCALED = KNEE * 1000L\n    val HUGE: Long = 1L shl 40\n  }\n}\n";

  private const string Outer = "object M {\n  private const val LOG2 = 4\n  val NAME = \"m\"\n  class E(val width: Int) {\n    val wide = width shr LOG2\n    val label = NAME + wide\n  }\n}\n";

  // A constant of the companion by its name and through the class; a val of it
  // computed from another, and one with a declared type; of the outer object, a private constant and a
  // string.
  [TestCase(Companion + "fun f(a: Int): Int = (N(a).a() * 2).toInt()", 3, "3")]
  [TestCase(Companion + "fun f(a: Int): Int = N(a).qualified", 3, "6")]
  [TestCase(Companion + "fun f(a: Int): Long = N(a).chained", 3, "3003")]
  [TestCase(Companion + "fun f(a: Int): Long = N(a).big", 3, "1099511627779")]
  [TestCase(Outer + "fun f(a: Int): Int = M.E(a).wide", 100, "6")]
  [TestCase(Outer + "fun f(a: Int): String = M.E(a).label", 100, "m6")]
  public void APropertyReadingALaterStatic_HasItsType(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void ThePropertysType_IsTheStaticsType() {
    var module = Import(Companion);
    var fields = module.Types.Single(type => type.Name == "N").Fields.ToDictionary(field => field.Name, field => field.Type);
    Assert.Multiple(() => {
      Assert.That(fields["attack"], Is.EqualTo(IrType.F32));
      Assert.That(fields["qualified"], Is.EqualTo(IrType.I32));
      Assert.That(fields["chained"], Is.EqualTo(IrType.I64));
      Assert.That(fields["big"], Is.EqualTo(IrType.I64));
    });
  }

  // Two statics that read each other have no type to work out; one without initializer or type, and
  // a name no container declares, stay refused.
  [TestCase("class C {\n  val x = A\n  companion object {\n    val A = B\n    val B = A\n  }\n}", "needed before it is declared")]
  [TestCase("class C {\n  val x = MISSING\n  companion object {\n    val A = 1\n  }\n}", "the name 'MISSING' is not declared")]
  [TestCase("class C {\n  val x = C.MISSING\n  companion object {\n    val A = 1\n  }\n}", "has no property 'MISSING'")]
  public void WithoutAType_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Code == "PLY1630").Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
