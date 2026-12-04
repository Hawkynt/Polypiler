using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// Optional references in Kotlin (#1756), compiled by the pinned <c>kotlinc</c> and run on the pinned
/// JDK: each kind Kotlin has holds some and none, the array made optional is the array changed
/// afterwards, and the outcomes agree with the interpreter's.
/// </summary>
[TestFixture, Layer("jvm")]
[Category("EndToEnd")]
public sealed class KotlinOptionalReferenceTests {

  private static async Task<IReadOnlyList<string>> Run(IrModule module, params PrototypeCall[] calls) {
    var translated = KotlinFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    var jar = await KotlinDriver.BuildAsync([new KotlinUnit(translated.Source!, translated.Package!, translated.Module!, translated.Names!)]);
    var outcomes = await KotlinDriver.OutcomesAsync(jar, translated.Package!, calls);
    Assert.That(outcomes, Is.EqualTo(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call))), "the interpreter");
    return outcomes;
  }

  [TestCase("array")]
  [TestCase("string")]
  [RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task EveryKindKotlinHas_HoldsSomeAndNone(string kind)
    => Assert.That(await Run(OptionalReferenceModules.SomeOrNone(kind), new("F", [true]), new("F", [false])), Is.EqualTo(new[] { "false", "true" }));

  [Test, RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task TheArrayMadeOptional_IsTheArrayChangedAfterwards() {
    Assert.That(await Run(OptionalReferenceModules.AliasedArray(), new PrototypeCall("F", [])), Is.EqualTo(new[] { "7" }));
    Assert.That(await Run(OptionalReferenceModules.Rebound(), new PrototypeCall("F", [])), Is.EqualTo(new[] { "2" }));
  }

  [Test, RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task Coalesce_RunsAsTheInterpreterDoes()
    => Assert.That(await Run(OptionalReferenceModules.Coalesced(), new("Count", [true]), new("Count", [false]), new("Unwrapped", [true]), new("Unwrapped", [false])),
      Is.EqualTo(new[] { "1", "0", "1", "trap: missing value" }));

}
