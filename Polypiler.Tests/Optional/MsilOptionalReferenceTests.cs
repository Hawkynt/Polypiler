using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using Polypiler.Tests.Backends.Msil;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in MSIL (#1756): the reference itself, <c>null</c> for none, as the C# backend
/// writes it; the emitted assembly is loaded and agrees with the interpreter.
/// </summary>
[TestFixture]
public sealed class MsilOptionalReferenceTests {

  private static IrModule Legalized(IrModule module) {
    var legalized = MsilEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(MsilEmitter.Check(legalized).Select(problem => problem.Message), Is.Empty);
    return legalized;
  }

  private static void Agrees(IrModule module, string function, params object?[] arguments)
    => Assert.That(MsilTestHarness.Invoke(Legalized(module), function, arguments), Is.EqualTo(IrInterpreter.Call(module, function, arguments!)), $"{function}({string.Join(", ", arguments)})");

  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void EveryKind_HoldsSomeAndNone(string kind) {
    Agrees(OptionalReferenceModules.SomeOrNone(kind), "F", true);
    Agrees(OptionalReferenceModules.SomeOrNone(kind), "F", false);
  }

  [Test]
  public void TheReferenceMadeOptional_IsTheOneChangedAfterwards() {
    Agrees(OptionalReferenceModules.Aliased(), "F");
    Agrees(OptionalReferenceModules.AliasedArray(), "F");
    Agrees(OptionalReferenceModules.Rebound(), "F");
  }

  [Test]
  public void Coalesce_RunsAsTheInterpreterDoes() {
    foreach (var module in new[] { OptionalReferenceModules.Coalesced(), OptionalReferenceModules.CoalescedList() }) {
      Agrees(module, "Count", true);
      Agrees(module, "Count", false);
      Agrees(module, "Unwrapped", true);
    }

    Agrees(OptionalReferenceModules.CoalescedList(), "Either", false, true);
    Agrees(OptionalReferenceModules.CoalescedList(), "Either", false, false);
  }

  [Test]
  public void AnUntestedUnwrapOfNone_Throws()
    => Assert.That(() => MsilTestHarness.Invoke(Legalized(OptionalReferenceModules.Coalesced()), "Unwrapped", false), Throws.Exception);

}
