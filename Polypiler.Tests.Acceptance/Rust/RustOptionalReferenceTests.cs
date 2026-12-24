using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Optional references in Rust (#1756), built and run by the pinned toolchain: each kind holds some
/// and none, an array or a list made optional is the one changed afterwards, and the outcomes agree
/// with the interpreter's.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustOptionalReferenceTests {

  private static async Task<IReadOnlyList<string>> Run(IrModule module, params PrototypeCall[] calls) {
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic);
    Assert.That(outcomes, Is.EqualTo(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call))), "the interpreter");
    return outcomes;
  }

  [TestCase("list")]
  [TestCase("array")]
  [TestCase("string")]
  [TestCase("function")]
  [TestCase("map")]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task EveryKindRustHas_HoldsSomeAndNone(string kind)
    => Assert.That(await Run(OptionalReferenceModules.SomeOrNone(kind), new("F", [true]) { Returns = typeof(bool) }, new("F", [false]) { Returns = typeof(bool) }),
      Is.EqualTo(new[] { "false", "true" }));

  [Test, RequiresToolchain(RustRunner.Toolchain)]
  public async Task TheListMadeOptional_IsTheOneChangedAfterwards()
    => Assert.That(await Run(OptionalReferenceModules.Aliased(), new PrototypeCall("F", []) { Returns = typeof(int) }), Is.EqualTo(new[] { "7" }));

  [Test, RequiresToolchain(RustRunner.Toolchain)]
  public async Task TheReboundVariable_LeavesTheOptional()
    => Assert.That(await Run(OptionalReferenceModules.Rebound(), new PrototypeCall("F", []) { Returns = typeof(int) }), Is.EqualTo(new[] { "2" }));

  [Test, RequiresToolchain(RustRunner.Toolchain)]
  public async Task Coalesce_RunsAsTheInterpreterDoes()
    => Assert.That(await Run(OptionalReferenceModules.Coalesced(),
      new("Count", [true]) { Returns = typeof(int) }, new("Count", [false]) { Returns = typeof(int) }, new("Unwrapped", [true]) { Returns = typeof(int) }),
      Is.EqualTo(new[] { "1", "0", "1" }));

  [Test, RequiresToolchain(RustRunner.Toolchain)]
  public async Task CoalesceOfAList_RunsAsTheInterpreterDoes()
    => Assert.That(await Run(OptionalReferenceModules.CoalescedList(),
      new("Count", [true]) { Returns = typeof(int) }, new("Count", [false]) { Returns = typeof(int) }, new("Unwrapped", [true]) { Returns = typeof(int) },
      new("Unwrapped", [false]) { Returns = typeof(int) }, new("Either", [false, true]) { Returns = typeof(bool) }, new("Either", [false, false]) { Returns = typeof(bool) }),
      Is.EqualTo(new[] { "1", "0", "1", "trap: missing value", "false", "true" }));

}
