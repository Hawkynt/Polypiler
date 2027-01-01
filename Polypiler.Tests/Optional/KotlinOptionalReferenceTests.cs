using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in Kotlin (#1756): the nullable type of the reference, none <c>null</c>, some
/// the reference itself; <c>x!!</c> where the frontend tested the value, and the IR's
/// <c>MissingValue</c> as <c>IllegalStateException("missing value")</c> where it did not.
/// </summary>
[TestFixture]
public sealed class KotlinOptionalReferenceTests {

  private static string Emit(IrModule module) {
    var translated = KotlinFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    return translated.Source!;
  }

  /// <summary>Test design 4: the kinds Kotlin has, each its nullable type.</summary>
  [TestCase("array", "IntArray?")]
  [TestCase("string", "String?")]
  public void EveryKindKotlinHas_IsItsNullableReference(string kind, string type) {
    var text = Emit(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Contain($"held: {type} = if (give)").And.Contain("else null").And.Contain("held == null"), text);
  }

  /// <summary>A kind Kotlin has no type for is refused by that type, not by its optional.</summary>
  [TestCase("map", "map<str, i32, insertion>")]
  [TestCase("list", "list<i32>")]
  [TestCase("function", "fn(i32) -> i32")]
  public void AKindKotlinLacks_IsRefusedByItsType(string kind, string type) {
    var problems = KotlinFixtures.Translate(OptionalReferenceModules.SomeOrNone(kind)).Problems;
    Assert.That(problems, Has.Some.Contains($"'{type}'"));
    Assert.That(problems, Has.None.Contains("'Some'").And.None.Contains("'IsNone'").And.None.Contains($"'{type}?'"));
  }

  /// <summary>Test design 7: some of an array is the array.</summary>
  [Test]
  public void SomeOfAnArray_IsTheArray() {
    var text = Emit(OptionalReferenceModules.AliasedArray());
    Assert.That(text, Does.Contain("held: IntArray? = array").And.Not.Contain("copyOf"), text);
  }

  /// <summary><c>??</c> is the elvis operator; an unwrap not tested throws <c>IllegalStateException("missing value")</c>.</summary>
  [Test]
  public void UnwrapAndCoalesce_AreElvis() {
    var text = Emit(OptionalReferenceModules.Coalesced());
    Assert.That(text, Does.Contain("?: IntArray(0)").And.Contain("?: (throw IllegalStateException(\"missing value\"))"), text);
  }

  /// <summary>An unwrap the frontend tested is <c>x!!</c>; a variable declared without a value starts as <c>null</c>.</summary>
  [Test]
  public void ATestedUnwrap_IsNotNull() {
    var held = new IrLocal("held", IrType.Optional(IrType.String));
    var later = new IrLocal("later", IrType.Optional(IrType.String));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.String, [held], [later], new IrBlock([
      new IrDeclare(later, null),
      new IrIf(new IrIsNone(new IrLocalRef(held)), new IrBlock([new IrReturn(new IrCoalesce(new IrLocalRef(later), new IrStrConst("")))]), null),
      new IrReturn(new IrUnwrap(new IrLocalRef(held)) { IsTested = true })]))]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("later: String? = null"), text);
    Assert.That(text, Does.Contain("return held!!"), text);
  }

}
