using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in Batch (#1756): an optional holds the handle of the reference, as a variable
/// does, and none is the token of its own; every kind is written.
/// </summary>
[TestFixture]
public sealed class BatchOptionalReferenceTests {

  private static string Emit(IrModule module) {
    var legalized = BatchEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(BatchEmitter.Check(legalized).Select(problem => problem.Message), Is.Empty);
    return BatchEmitter.Emit(legalized).Single().Content;
  }

  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void EveryKind_IsWritten(string kind)
    => Assert.That(Emit(OptionalReferenceModules.SomeOrNone(kind)), Is.Not.Empty);

  [Test]
  public void AliasingAndCoalesce_AreWritten() {
    Assert.That(Emit(OptionalReferenceModules.Aliased()), Is.Not.Empty);
    Assert.That(Emit(OptionalReferenceModules.AliasedArray()), Is.Not.Empty);
    Assert.That(Emit(OptionalReferenceModules.Rebound()), Is.Not.Empty);
    Assert.That(Emit(OptionalReferenceModules.Coalesced()), Does.Contain("MissingValue"));
    Assert.That(Emit(OptionalReferenceModules.CoalescedList()), Is.Not.Empty);
  }

}
