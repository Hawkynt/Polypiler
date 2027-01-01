using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>
/// The steps of <c>tests/features/intrinsics/ana-operation-accesses.feature</c> (#2216): C# statements imported into the
/// IR, an array of length 8 the method makes, an index whose range the method states with a mask, and the accesses
/// <see cref="IrAccessQuery"/> computes for the statements.
/// </summary>
[Binding, Scope(Feature = "Accesses of an operation")]
public sealed class OperationAccessSteps {

  private IrFunction? _function;
  private IrAccessQuery? _query;
  private int _first;
  private List<IrAccess> _accesses = [];
  private DependenceKind? _kind;

  private void Import(string prefix, string statements) {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap($"public static void F(int x, int j) {{ {prefix} {statements} }}"));
    this._function = module.Functions.Single();
    this._query = new IrAccessQuery(module, this._function);
    this._first = this._function.Body.Statements.Count - statements.Count(character => character == ';');
  }

  private IEnumerable<IrAccess> Stores() => Enumerable.Range(this._first, this._function!.Body.Statements.Count - this._first)
    .Select(index => this._query!.Of(this._function.Body.Statements[index], new ProgramPoint(this._function.Body, index)).Single(access => access.Target.Kind == IrPlaceKind.Elements && access.Writes));

  [Given("^the C# statements \"(.*)\" with i in \\[0, 3\\] and a of length 8$")]
  public void Statements(string statements) => this.Import("int[] a = new int[8]; int i = x & 3;", statements);

  [Given("^the statement \"(.*)\" with j unknown$")]
  public void Statement(string statement) => this.Import("int[] a = new int[8];", statement);

  [When("^the accesses of both stores are computed$")]
  [When("^its access is computed$")]
  public void Computed() => this._accesses = [.. this.Stores()];

  [Then("^their offset ranges are \\[(\\d+), (\\d+)\\] and \\[(\\d+), (\\d+)\\]$")]
  public void OffsetRanges(int firstMin, int firstMax, int secondMin, int secondMax)
    => Assert.That(this._accesses.Select(access => access.Offset), Is.EqualTo(new[] { new ValueRange(firstMin, firstMax), new ValueRange(secondMin, secondMax) }));

  [Then("^Conflicts returns none$")]
  public void NoConflict() => Assert.That(this._accesses[1].Conflicts(this._accesses[0]), Is.Null);

  [Then("^the offset range is the whole array and MayFault is \"(.*)\"$")]
  public void WholeArray(string fault) {
    var access = this._accesses.Single();
    Assert.That(access.Offset, Is.EqualTo(new ValueRange(0, access.Region.Length!.Value - 1)));
    Assert.That(access.Fault?.ToString().ToLowerInvariant(), Is.EqualTo(fault));
  }

  [Given("^a volatile store to device range (0x[0-9A-F]+) and a volatile load from (0x[0-9A-F]+)$")]
  public void DeviceAccesses(string stored, string loaded) => this._accesses = [Device(stored, IrAccessMode.Write), Device(loaded, IrAccessMode.Read)];

  [When("^Conflicts is asked$")]
  public void Asked() => this._kind = this._accesses[1].Conflicts(this._accesses[0]);

  [Then("^it returns \"order\"$")]
  public void ReturnsOrder() => Assert.That(this._kind, Is.EqualTo(DependenceKind.Order));

  private static IrAccess Device(string range, IrAccessMode mode)
    => new(IrResources.Of(IrResourceKind.Device, "mmio." + range), mode, true, IrAccessRegion.Unknown, ValueRange.Of(0), 1, 1, FaultKind.Device);

}
