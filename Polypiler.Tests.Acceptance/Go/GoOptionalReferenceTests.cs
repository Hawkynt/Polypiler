using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// Optional references in Go (#1756), built and run by the pinned <c>go</c> after <c>go vet</c> and
/// <c>gofmt -l</c>: each kind holds some and none, the slice made optional is the slice changed
/// afterwards, and the outcomes agree with the interpreter's.
/// </summary>
[TestFixture, Layer("go")]
[Category("EndToEnd")]
public sealed class GoOptionalReferenceTests {

  private static IReadOnlyList<string> Run(IrModule module, params PrototypeCall[] calls) {
    var translated = GoFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    var outcomes = GoDriver.Outcomes(translated.Files!, translated.Names!, calls);
    Assert.That(outcomes, Is.EqualTo(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call))), "the interpreter");
    return outcomes;
  }

  [TestCase("array")]
  [TestCase("string")]
  [TestCase("function")]
  [TestCase("list")]
  [TestCase("map")]
  [TestCase("object")]
  public void EveryKind_HoldsSomeAndNone(string kind)
    => Assert.That(Run(OptionalReferenceModules.SomeOrNone(kind), new("F", [true]), new("F", [false])), Is.EqualTo(new[] { "false", "true" }));

  [Test]
  public void TheSliceMadeOptional_IsTheSliceChangedAfterwards()
    => Assert.That(Run(OptionalReferenceModules.AliasedArray(), new PrototypeCall("F", [])), Is.EqualTo(new[] { "7" }));

  [Test]
  public void TheReboundVariable_LeavesTheOptional()
    => Assert.That(Run(OptionalReferenceModules.Rebound(), new PrototypeCall("F", [])), Is.EqualTo(new[] { "2" }));

  [Test]
  public void CoalesceAndUnwrap_RunAsTheInterpreterDoes()
    => Assert.That(Run(OptionalReferenceModules.Coalesced(), new("Count", [true]), new("Count", [false]), new("Unwrapped", [true]), new("Unwrapped", [false])),
      Is.EqualTo(new[] { "1", "0", "1", "trap: missing value" }));

}
