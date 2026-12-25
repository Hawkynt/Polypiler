using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using Polypiler.Tests.Backends.VisualBasic;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in Visual Basic (#1756). Visual Basic .NET writes them as C# does: the reference
/// type itself, <c>Nothing</c>, <c>Is Nothing</c> and <c>If(x, fallback)</c>. Classic Visual Basic has
/// no <c>Nothing</c> for a string or an array, so their optional is a <c>Variant</c> that is
/// <c>Empty</c> for none.
/// </summary>
[TestFixture]
public sealed class VisualBasicOptionalReferenceTests {

  private static string Net(IrModule module) {
    var translated = VbNetFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    return translated.Source!;
  }

  private static string Classic(IrModule module) {
    var translated = VisualBasicFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    return translated.Source!;
  }

  /// <summary>Test design 4: the kinds Visual Basic .NET has, compiled and run.</summary>
  [TestCase("array")]
  [TestCase("string")]
  [TestCase("object")]
  [TestCase("list")]
  [TestCase("function")]
  public void EveryKindVbNetHas_IsItsReferenceOrNothing(string kind) {
    var text = Net(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Contain("Is Nothing"), text);
    var method = VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F");
    Assert.That((method.Invoke(null, [true]), method.Invoke(null, [false])), Is.EqualTo((false, true)));
  }

  /// <summary>A kind Visual Basic has no type for is refused by that type, not by its optional.</summary>
  [TestCase("map", "map<str, i32, insertion>")]
  public void AKindVbLacks_IsRefusedByItsType(string kind, string type) {
    foreach (var problems in new[] { VbNetFixtures.Translate(OptionalReferenceModules.SomeOrNone(kind)).Problems, VisualBasicFixtures.Translate(OptionalReferenceModules.SomeOrNone(kind)).Problems }) {
      Assert.That(problems, Has.Some.Contains($"'{type}'"));
      Assert.That(problems, Has.None.Contains("'Some'").And.None.Contains("'IsNone'").And.None.Contains($"'{type}?'"));
    }
  }

  /// <summary>Classic Visual Basic has no list and no function value, which it refuses by that type; Visual Basic .NET has both (#3220, #3293).</summary>
  [TestCase("list", "list<i32>")]
  [TestCase("function", "fn(i32) -> i32")]
  public void AKindClassicVisualBasicLacks_IsRefusedByItsType(string kind, string type) {
    var problems = VisualBasicFixtures.Translate(OptionalReferenceModules.SomeOrNone(kind)).Problems;
    Assert.That(problems, Has.Some.Contains($"'{type}'").And.None.Contains($"'{type}?'"));
  }

  /// <summary>Test design 7 in Visual Basic .NET: the array made optional is the array changed afterwards.</summary>
  [Test]
  public void TheAliasedArray_IsSeenThroughTheOptional() {
    var assembly = VbNetFixtures.Load(Net(OptionalReferenceModules.AliasedArray()));
    Assert.That(VbNetFixtures.Procedure(assembly, "F").Invoke(null, []), Is.EqualTo(7));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(Net(OptionalReferenceModules.Rebound())), "F").Invoke(null, []), Is.EqualTo(2));
  }

  /// <summary><c>??</c> is <c>If(x, fallback)</c>; the unwrap is the reference, as in C#.</summary>
  [Test]
  public void Coalesce_IsTheIfOperator() {
    var text = Net(OptionalReferenceModules.Coalesced());
    Assert.That(text, Does.Contain("If(Made(given), "), text);
    var assembly = VbNetFixtures.Load(text);
    var count = VbNetFixtures.Procedure(assembly, "Count");
    Assert.That((count.Invoke(null, [true]), count.Invoke(null, [false]), VbNetFixtures.Procedure(assembly, "Unwrapped").Invoke(null, [true])), Is.EqualTo((1, 0, 1)));
  }

  /// <summary>Classic Visual Basic: a string or an array optional is a <c>Variant</c>, <c>Empty</c> for none.</summary>
  [TestCase("array")]
  [TestCase("string")]
  public void EveryKindClassicHas_IsAVariant(string kind) {
    var text = Classic(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Contain("As Variant").And.Contain("Empty").And.Contain("IsEmpty("), text);
  }

  /// <summary>Classic Visual Basic: <c>??</c> holds the optional once and gives the fallback where it is <c>Empty</c>; an unwrapped array is read through a typed array.</summary>
  [Test]
  public void ClassicCoalesce_TestsForEmpty() {
    var text = Classic(OptionalReferenceModules.Coalesced());
    Assert.That(text, Does.Contain("If IsEmpty(held) Then"), text);
    Assert.That(text, Does.Contain("PlyLen_Long(tmp)"), text);
  }

  /// <summary>Classic Visual Basic: the optional of an array variable would hold a copy, which is refused as the assignment of one is.</summary>
  [Test]
  public void ClassicSomeOfAnArrayVariable_IsRefused()
    => Assert.That(VisualBasicFixtures.Translate(OptionalReferenceModules.AliasedArray()).Problems,
      Has.Some.Contains("the optional of an array variable would hold a copy of it in Visual Basic"));

}
