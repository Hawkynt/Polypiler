using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in Rust (#1756): an optional of an array, a string or a function value is the
/// <c>Option</c> the reference that may be null already is, and an optional list an
/// <c>Option&lt;Rc&lt;RefCell&lt;Vec&lt;T&gt;&gt;&gt;&gt;</c> that shares the list.
/// </summary>
[TestFixture]
public sealed class RustOptionalReferenceTests {

  private static string Text(Core.IR.IrModule module) {
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  /// <summary>Every kind Rust has emits, an insertion-ordered map among them (#2788); an exception object is refused by its type.</summary>
  [TestCase("list", true)]
  [TestCase("array", true)]
  [TestCase("string", true)]
  [TestCase("function", true)]
  [TestCase("map", true)]
  [TestCase("object", false)]
  public void EveryKindRustHas_Emits(string kind, bool emits) {
    var problems = RustCrates.Check(OptionalReferenceModules.SomeOrNone(kind)).Select(problem => problem.Message).ToList();
    Assert.That(problems, emits ? Is.Empty : Is.Not.Empty);
    Assert.That(problems, Has.None.Contains("'Some'").And.None.Contains("'IsNone'"));
  }

  /// <summary>An optional list holds the list itself, shared, and its <c>??</c> clones only the <c>Rc</c>.</summary>
  [Test]
  public void AnOptionalList_SharesTheList() {
    Assert.That(Text(OptionalReferenceModules.Aliased()), Does.Contain("Option<Rc<RefCell<Vec<i32>>>>"));
    var text = Text(OptionalReferenceModules.CoalescedList());
    Assert.That(text, Does.Contain(".unwrap_or_else(||").And.Contain(".or_else(||").And.Contain("MissingValue"), text);
  }

  /// <summary>An array has one owner: one held by a variable and by an optional is refused, as one held by two variables is.</summary>
  [Test]
  public void TheArrayMadeOptional_IsRefusedAsTwoOwnersAre()
    => Assert.That(RustCrates.Check(OptionalReferenceModules.AliasedArray()).Select(problem => problem.Message),
      Has.Some.Contains("one array shared by the variables 'array' and 'held'"));

}
