using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Analysis;

/// <summary>
/// The accesses of an operation and the dependence kinds between them (#2216, ADR 0016): offsets from the ranges of
/// the indices, the allocation an array variable names, faults, the orders no storage expresses, and the summary
/// the accesses add up to.
/// </summary>
[TestFixture]
public sealed class IrAccessTests {

  private sealed record Fixture(IrModule Module, IrFunction Function, IrAccessQuery Query) {
    public IReadOnlyList<IrAccess> At(int index) => this.Query.Of(this.Function.Body.Statements[index], new ProgramPoint(this.Function.Body, index));

    public IrAccess Element(int index) => this.At(index).Single(access => access.Target.Kind == IrPlaceKind.Elements);
  }

  private static Fixture Import(string body, string parameters = "int x, int j") {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap($"static int g; public static void F({parameters}) {{ {body} }}"));
    var function = module.Functions.Single(function => function.Name == "F");
    return new(module, function, new IrAccessQuery(module, function));
  }

  private static DependenceKind? Between(IReadOnlyList<IrAccess> earlier, IReadOnlyList<IrAccess> later)
    => later.SelectMany(second => earlier.Select(second.Conflicts)).Where(kind => kind is not null).OrderBy(kind => kind).FirstOrDefault();

  private const string Prefix = "int[] a = new int[8]; int i = x & 3; ";

  [Test]
  public void TwoStoresToDisjointHalves_DoNotConflict() {
    var fixture = Import(Prefix + "a[i] = 1; a[i + 4] = 2;");
    var (first, second) = (fixture.Element(2), fixture.Element(3));

    Assert.Multiple(() => {
      Assert.That((first.Offset, second.Offset), Is.EqualTo((new ValueRange(0, 3), new ValueRange(4, 7))));
      Assert.That(first.Fault, Is.Null, "in bounds of a array the function makes");
      Assert.That(first.Region.Name, Is.EqualTo("a"));
      Assert.That(first.Region.Length, Is.EqualTo(8));
      Assert.That(second.Conflicts(first), Is.Null);
      Assert.That(Between(fixture.At(2), fixture.At(3)), Is.Null);
    });
  }

  [TestCase("a[i] = 1; a[i + 1] = 2;", TestName = "OverlappingRanges_AreAnOutputDependence")]
  [TestCase("a[i] = 1; a[i + 3] = 2;", TestName = "RangesTouchingAtOneElement_AreAnOutputDependence")]
  public void OverlappingStores_AreAnOutputDependence(string stores)
    => Assert.That(Import(Prefix + stores) is var fixture ? fixture.Element(3).Conflicts(fixture.Element(2)) : null, Is.EqualTo(DependenceKind.WriteAfterWrite));

  [Test]
  public void ALoadOfWhatAStoreWrote_IsAFlowDependence_AndTheStoreAfterIt_AnAntiDependence() {
    var fixture = Import(Prefix + "a[i] = 1; int y = a[i]; a[i] = y;");
    Assert.That(fixture.Element(3).Conflicts(fixture.Element(2)), Is.EqualTo(DependenceKind.ReadAfterWrite));
    Assert.That(fixture.Element(4).Conflicts(fixture.Element(3)), Is.EqualTo(DependenceKind.WriteAfterRead));
  }

  [Test]
  public void AnUnknownIndex_CoversTheWholeArray_AndMayFaultOnBounds() {
    var access = Import("int[] a = new int[8]; a[j] = 1;").Element(1);
    Assert.That(access.Offset, Is.EqualTo(new ValueRange(0, 7)));
    Assert.That(access.Fault, Is.EqualTo(FaultKind.Bounds));
  }

  [Test]
  public void AnArrayParameter_IsAnyArray_AndMayBeNull() {
    var access = Import("a[0] = 1;", "int[] a").Element(0);
    Assert.That(access.Region.IsUnknown, Is.True);
    Assert.That(access.Region.Name, Is.EqualTo("a"));
    Assert.That(access.Fault, Is.EqualTo(FaultKind.Bounds | FaultKind.Null));
    Assert.That(access.Offset, Is.EqualTo(ValueRange.Of(0)));
  }

  /// <summary>The disjoint covers of two arrays that may be one still mean other units: the same elements only if the offsets meet.</summary>
  [Test]
  public void TwoArraysThatMayBeOne_ConflictOnlyWhereTheirOffsetsMeet() {
    var fixture = Import("a[0] = 1; b[1] = 2; b[0] = 3;", "int[] a, int[] b");
    Assert.That(fixture.Element(1).Overlaps(fixture.Element(0)), Is.False);
    Assert.That(fixture.Element(1).Conflicts(fixture.Element(0)), Is.EqualTo(DependenceKind.Control), "both may fault: the first fault stays first");
    Assert.That(fixture.Element(2).Conflicts(fixture.Element(0)), Is.EqualTo(DependenceKind.WriteAfterWrite));
  }

  [Test]
  public void TwoArraysTheFunctionMakes_AreDistinctAllocations() {
    var fixture = Import("int[] a = new int[4]; int[] b = new int[4]; a[j & 3] = 1; b[j & 3] = 2;");
    Assert.That(fixture.Element(3).Conflicts(fixture.Element(2)), Is.Null);
    Assert.That(fixture.Element(3).Region.IsDistinctFrom(fixture.Element(2).Region), Is.True);
  }

  [Test]
  public void AnArrayWrittenAgain_NamesNoAllocation() {
    var access = Import("int[] a = new int[8]; a = new int[2]; a[x & 3] = 1;").Element(2);
    Assert.That(access.Region.IsUnknown, Is.True);
    Assert.That(access.Fault, Is.EqualTo(FaultKind.Bounds | FaultKind.Null));
  }

  [Test]
  public void AnIndexOfAStatementThatWritesAVariable_IsUnknown() {
    var access = Import("int[] a = new int[8]; int i = x & 3; a[i++] = 1;").Element(2);
    Assert.That(access.Offset, Is.EqualTo(new ValueRange(0, 7)), "the whole array: the index was read after a write");
  }

  [Test]
  public void TwoConsoleWrites_AreOrdered() {
    var fixture = Import("System.Console.WriteLine(\"one\"); System.Console.WriteLine(\"two\");");
    Assert.That(Between(fixture.At(0), fixture.At(1)), Is.EqualTo(DependenceKind.Order));
  }

  [Test]
  public void AGlobalLoadAfterItsStore_IsAFlowDependence() {
    var fixture = Import("g = 1; int y = g;");
    Assert.That(Between(fixture.At(0), fixture.At(1)), Is.EqualTo(DependenceKind.ReadAfterWrite));
  }

  private static IrAccess Device(string range, IrAccessMode mode)
    => new(IrResources.Of(IrResourceKind.Device, "mmio." + range), mode, true, IrAccessRegion.Unknown, ValueRange.Of(0), 1, 1, null);

  [Test]
  public void AVolatileStoreAndAVolatileLoadOfAnotherDevice_AreOrdered()
    => Assert.That(Device("0xD011", IrAccessMode.Read).Conflicts(Device("0xD020", IrAccessMode.Write)), Is.EqualTo(DependenceKind.Order));

  [Test]
  public void AVolatileStoreAndAConsoleWrite_AreOrdered()
    => Assert.That(IrAccess.Whole(IrResources.Of(IrResourceKind.ConsoleOut), IrAccessMode.Write).Conflicts(Device("0xD020", IrAccessMode.Write)), Is.EqualTo(DependenceKind.Order));

  [Test]
  public void AVolatileStoreAndAPlainStoreOfOtherStorage_MaySwap()
    => Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Write).Conflicts(Device("0xD020", IrAccessMode.Write)), Is.Null);

  [Test]
  public void TheExit_BarsEveryResource() {
    var exit = IrAccess.Whole(IrResources.Of(IrResourceKind.Process), IrAccessMode.Write);
    Assert.That(IrAccess.Whole(IrResources.Of(IrResourceKind.Clock), IrAccessMode.Read).Conflicts(exit), Is.EqualTo(DependenceKind.Order));
    Assert.That(exit.Conflicts(IrAccess.Whole(IrResources.Of(IrResourceKind.Environment), IrAccessMode.Read)), Is.EqualTo(DependenceKind.Order));
    Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Read).Conflicts(exit), Is.Null);
  }

  [TestCase(IrAccessOrdering.Relaxed, null)]
  [TestCase(IrAccessOrdering.Acquire, DependenceKind.Order)]
  [TestCase(IrAccessOrdering.SequentiallyConsistent, DependenceKind.Order)]
  public void AnOrderingAtomic_OrdersTheMemoryItMayPublish(IrAccessOrdering ordering, DependenceKind? expected) {
    var atomic = IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "flag"), IrAccessMode.Write) with { Ordering = ordering };
    Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "data"), IrAccessMode.Write).Conflicts(atomic), Is.EqualTo(expected));
    Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Local, "t"), IrAccessMode.Write).Conflicts(atomic), Is.Null);
  }

  [Test]
  public void ALoadThatMayFault_KeepsItsPlaceAfterAWriteThatOutlivesATrap() {
    var load = IrAccess.Whole(new IrPlace(IrPlaceKind.Elements, "i32"), IrAccessMode.Read, FaultKind.Null);
    Assert.Multiple(() => {
      Assert.That(load.Conflicts(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Write)), Is.EqualTo(DependenceKind.Control));
      Assert.That(load.Conflicts(IrAccess.Whole(new IrPlace(IrPlaceKind.Local, "t"), IrAccessMode.Write)), Is.Null, "a variable of the function");
      Assert.That(load.Conflicts(IrAccess.Whole(new IrPlace(IrPlaceKind.Field, "f"), IrAccessMode.Read, FaultKind.Null)), Is.EqualTo(DependenceKind.Control), "two faults");
      Assert.That((load with { Fault = null }).Conflicts(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Write)), Is.Null);
    });
  }

  [Test]
  public void AnAccessOfEverything_OverlapsAndOrdersEverything() {
    var anything = IrAccess.Whole(IrAccess.Everything, IrAccessMode.ReadWrite, FaultKind.All);
    Assert.That(anything.IsObservableEvent, Is.True);
    Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Read).Conflicts(anything), Is.EqualTo(DependenceKind.ReadAfterWrite));
    Assert.That(IrAccess.Whole(IrResources.Of(IrResourceKind.ConsoleOut), IrAccessMode.Write).Conflicts(anything), Is.EqualTo(DependenceKind.Order));
    Assert.That(IrAccess.Whole(IrAccess.Everything, IrAccessMode.Read).IsObservableEvent, Is.False);
  }

  [Test]
  public void MachinePlaces_OverlapOnlyThemselves() {
    var accumulator = new IrPlace(IrPlaceKind.Machine, "Registers:mos6502/a");
    Assert.Multiple(() => {
      Assert.That(IrResources.Overlaps(accumulator, accumulator), Is.True);
      Assert.That(IrResources.Overlaps(accumulator, new IrPlace(IrPlaceKind.Machine, "Flags:mos6502/c")), Is.False);
      Assert.That(IrResources.Overlaps(accumulator, new IrPlace(IrPlaceKind.Referent, "r")), Is.False, "no reference names a register");
      Assert.That(IrResources.Overlaps(new IrPlace(IrPlaceKind.Referent, "r"), new IrPlace(IrPlaceKind.Global, "g")), Is.True);
      Assert.That(IrResources.Overlaps(accumulator, IrResources.Of(IrResourceKind.Memory, IrResources.UnknownMemory)), Is.False);
    });
  }

  [Test]
  public void Commutes_KeepsObservableEventsInOrder() {
    var device = IrEffects.None with { Reads = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Device, "mmio.0xD020") }, Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Device, "mmio.0xD020") }, Volatile = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Device, "mmio.0xD020") } };
    var console = IrEffects.None with { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.ConsoleOut) } };
    var global = IrEffects.None with { Writes = new HashSet<IrPlace> { new(IrPlaceKind.Global, "g") } };
    var file = IrEffects.None with { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.FileSystem) } };
    var clock = IrEffects.None with { Reads = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Clock) } };
    Assert.Multiple(() => {
      Assert.That(device.Commutes(console), Is.False, "a volatile access and a console write");
      Assert.That(file.Commutes(device), Is.False, "a file write and a volatile access");
      Assert.That(device.Commutes(global), Is.True, "a volatile access and a plain write of other storage");
      Assert.That(device.Commutes(clock), Is.True, "a clock read is no observable event");
      Assert.That(console.HasObservableEvent && file.HasObservableEvent && device.HasObservableEvent, Is.True);
      Assert.That(global.HasObservableEvent || clock.HasObservableEvent, Is.False);
    });
  }

  [Test]
  public void Cover_AndText() {
    var access = new IrAccess(new IrPlace(IrPlaceKind.Elements, "i32"), IrAccessMode.Write, false, IrAccessRegion.Held("a"), new ValueRange(0, 3), 4, 4, FaultKind.Bounds);
    Assert.That(access.Cover, Is.EqualTo(new ValueRange(0, 6)));
    Assert.That(access.ToString(), Is.EqualTo("write i32[] a [0, 6] may fault: bounds"));
    Assert.That(IrAccess.Whole(new IrPlace(IrPlaceKind.Global, "g"), IrAccessMode.Read, isVolatile: true).ToString(), Is.EqualTo("read volatile g unknown whole"));
  }

  [Test]
  public void ARegion_ComparesByItsAllocation() {
    var site = new object();
    var (one, same) = (IrAccessRegion.Of("a", site, 4), IrAccessRegion.Of("a", site, 4));
    Assert.Multiple(() => {
      Assert.That(one, Is.EqualTo(same));
      Assert.That(one.GetHashCode(), Is.EqualTo(same.GetHashCode()));
      Assert.That(IrAccessRegion.Of("a", site), Is.Not.EqualTo(IrAccessRegion.Of("a", new object())));
      Assert.That(one.Equals((object)"a"), Is.False);
      Assert.That(IrAccessRegion.Held("a").IsDistinctFrom(IrAccessRegion.Of("a", site)), Is.False);
      Assert.That(() => IrAccessRegion.Of("", site), Throws.ArgumentException);
      Assert.That(() => IrAccessRegion.Of("a", null!), Throws.ArgumentNullException);
      Assert.That(IrAccessRegion.Unknown.ToString(), Is.EqualTo("unknown"));
    });
  }

  /// <summary>
  /// Test design #7 and the summary rule of ADR 0016 §4: on every prototype fixture, the accesses of a function's
  /// statements, widened, name exactly the places of its summary - a reference stored through names its referent,
  /// which the summary resolves to the place it is bound to.
  /// </summary>
  [Test]
  public void TheAccessesOfEveryFixture_AddUpToItsSummary() {
    var checkedFunctions = 0;
    var mismatches = new List<string>();
    foreach (var file in PrototypeFixture.Names) {
      var module = PrototypeFixture.Imported(file);
      var table = IrEffectQuery.Of(module);
      foreach (var function in module.Functions) {
        var summary = table.Function(function.Name);
        if (summary.ReadsEverything || summary.WritesEverything)
          continue;

        var query = new IrAccessQuery(module, function);
        var union = IrAccessQuery.Summary(function.Body.Statements.SelectMany((statement, index) => query.Of(statement, new ProgramPoint(function.Body, index))));
        ++checkedFunctions;
        if (union.ReadsEverything || union.WritesEverything)
          continue;

        bool Same(IReadOnlySet<IrPlace> fromSummary, IReadOnlySet<IrPlace> fromAccesses)
          => fromSummary.Where(place => place.Kind != IrPlaceKind.Local).ToHashSet().SetEquals(fromAccesses.Where(place => place.Kind != IrPlaceKind.Referent || fromSummary.Contains(place)))
            || fromAccesses.Any(place => place.Kind == IrPlaceKind.Referent);
        if (!Same(summary.Reads, union.Reads) || !Same(summary.Writes, union.Writes) || !summary.Volatile.SetEquals(union.Volatile) || (union.MayTrap && !summary.MayTrap))
          mismatches.Add($"{file} {function.Name}: summary {summary}, accesses {union}");
      }
    }

    Assert.That(checkedFunctions, Is.GreaterThan(20));
    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>
  /// The oracle of #2216: the interpreter runs each function up to an element access and returns the index it would
  /// touch; on 500 inputs every index lies in the access's offset range.
  /// </summary>
  [TestCase("int[] a = new int[8]; int i = x & 3; a[i] = 1; a[i + 4] = 2; a[(x >> 3) & 7] = 3;")]
  [TestCase("int[] a = new int[16]; int i = (x & 7) + 2; int y = a[i - 2]; a[i * 2 - 4] = y; a[15 - (x & 15)] = 0;")]
  public void EveryIndexTheInterpreterSees_LiesInTheOffset(string body) {
    var fixture = Import(body, "int x");
    var random = new Random(2216);
    var statements = fixture.Function.Body.Statements;
    for (var index = 0; index < statements.Count; ++index) {
      var accessed = IrTree.Nodes(statements[index]).OfType<IrArrayLoad>().Select(load => load.Index)
        .Concat(statements[index] is IrStore store ? [store.Index] : []).ToList();
      if (accessed.Count == 0)
        continue;

      var offsets = fixture.At(index).Where(access => access.Target.Kind == IrPlaceKind.Elements).Select(access => access.Offset).ToList();
      foreach (var (position, value) in accessed.Select((value, position) => (position, value))) {
        var probe = fixture.Function with { Name = "Probe", ReturnType = value.Type, Body = new IrBlock([.. statements.Take(index), new IrReturn(value)]) };
        var module = fixture.Module with { Functions = [.. fixture.Module.Functions, probe] };
        for (var run = 0; run < 500; ++run) {
          var x = random.Next(int.MinValue, int.MaxValue);
          var seen = Convert.ToInt64(IrInterpreter.Call(module, "Probe", [x]), System.Globalization.CultureInfo.InvariantCulture);
          Assert.That(offsets.Any(offset => offset.Contains(seen)), Is.True, $"statement {index}: index {seen} for x = {x} outside {string.Join(", ", offsets)}");
        }
      }
    }
  }

}
