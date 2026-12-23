using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// The effects of a volatile access (#146, ADR 0012 decision 2): a read and a write of its target, recorded
/// as volatile; never removable, never side-effect free; ordered against every access of its target and
/// every other volatile access. <see cref="VolatileContract"/> answers what a transformation may do with it.
/// </summary>
[TestFixture]
public sealed class VolatileEffectTests {

  private static readonly IrType _words = IrType.Span(IrType.I32).Volatile();

  private static readonly IrLocal _status = new("status", _words);

  private static readonly IrLocal _plain = new("plain", IrType.Span(IrType.I32));

  private static readonly IrLocal _bytes = new("bytes", IrType.Span(IrType.U8).Volatile());

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static IrConst Zero => new(IrType.I32, 0);

  private static IrArrayLoad Load(IrLocal view) => new(new IrLocalRef(view), Zero);

  private static IrStmt Store(IrLocal view, IrExpr value) => new IrStore(new IrLocalRef(view), Zero, value);

  /// <summary>The summary of a function of one statement and a return, over the locals of the tests.</summary>
  private static IrEffects Of(params IrStmt[] statements) {
    var function = new IrFunction("F", true, IrType.Void, [_status, _plain, _bytes, _a], [], new IrBlock([.. statements, new IrReturn(null)]));
    return IrEffectQuery.Of(new IrModule("M", [function]), "F");
  }

  private static IrPlace Elements(IrType element) => new(IrPlaceKind.Elements, element.ToString());

  /// <summary>Test design 2: a volatile load reads and writes its target, and is a volatile access of it.</summary>
  [Test]
  public void AVolatileLoad_IsAReadAndAWriteOfItsTarget() {
    var effects = Of(new IrAssign(_a, Load(_status)));
    Assert.That(effects.Volatile, Is.EquivalentTo(new[] { Elements(IrType.I32) }));
    Assert.That(effects.Reads, Is.EquivalentTo(new[] { Elements(IrType.I32) }));
    Assert.That(effects.Writes, Is.EquivalentTo(new[] { Elements(IrType.I32) }));
    Assert.That(effects.IsRemovable, Is.False);
    Assert.That(effects.ToString(), Is.EqualTo("writes, traps reading i32[] writing i32[] volatile i32[]"));
  }

  [Test]
  public void AVolatileStore_IsAVolatileAccessOfItsTarget() {
    var effects = Of(Store(_status, new IrConst(IrType.I32, 4)));
    Assert.That(effects.Volatile, Is.EquivalentTo(new[] { Elements(IrType.I32) }));
    Assert.That(effects.Reads, Is.EquivalentTo(new[] { Elements(IrType.I32) }));
  }

  /// <summary>Test design 5: an access of a plain view is no volatile access, and a load of one goes when nobody reads it.</summary>
  [Test]
  public void APlainAccess_IsNoVolatileAccess() {
    var effects = Of(new IrAssign(_a, Load(_plain)), Store(_plain, new IrConst(IrType.I32, 4)));
    Assert.That(effects.Volatile, Is.Empty);
    Assert.That(effects.ToString(), Is.EqualTo("writes, traps reading i32[] writing i32[]"));
    Assert.That(IrPurity.IsSideEffectFreeNode(Load(_plain)), Is.True);
  }

  /// <summary>A volatile load is not side-effect free: no rule of the optimizer merges, moves or drops it.</summary>
  [Test]
  public void AVolatileLoad_IsNotSideEffectFree() {
    Assert.That(IrPurity.IsSideEffectFreeNode(Load(_status)), Is.False);
    Assert.That(IrShape.IsSideEffectFree(Load(_status)), Is.False);
    Assert.That(IrShape.IsTrapFree(Load(_status)), Is.False);
    Assert.That(IrPurity.IsPure(Load(_status)), Is.False);
  }

  private static IrIntrinsic PointerLoad(IrType pointer) => new(IrIntrinsicOp.PointerLoad, IrType.I32, [new IrLocalRef(new IrLocal("p", pointer))]);

  /// <summary>A load through a volatile pointer is a volatile access too, and not side-effect free; one through a plain pointer is neither.</summary>
  [Test]
  public void ALoadThroughAVolatilePointer_IsAVolatileAccess() {
    var volatilePointer = IrType.Pointer(IrType.I32).Volatile();
    var load = PointerLoad(volatilePointer);
    var effects = IrEffectQuery.Of(new IrModule("M", [new IrFunction("F", true, IrType.I32, [new IrLocal("p", volatilePointer)], [], new IrBlock([new IrReturn(load)]))]), "F");
    Assert.That(effects.Volatile, Is.Not.Empty);
    Assert.That(effects.ReadsEverything, Is.True);
    Assert.That(IrPurity.IsSideEffectFreeNode(load), Is.False);
    Assert.That(IrPurity.IsSideEffectFreeNode(PointerLoad(IrType.Pointer(IrType.I32))), Is.True);

    var plain = IrEffectQuery.Of(new IrModule("M", [new IrFunction("F", true, IrType.I32, [new IrLocal("p", IrType.Pointer(IrType.I32))], [], new IrBlock([new IrReturn(PointerLoad(IrType.Pointer(IrType.I32)))]))]), "F");
    Assert.That(plain.Volatile, Is.Empty);
  }

  private static IEnumerable<TestCaseData> Pairs() {
    var load = Of(new IrAssign(_a, Load(_status)));
    var plainStore = Of(Store(_plain, new IrConst(IrType.I32, 1)));
    var otherVolatile = Of(new IrExprStmt(Load(_bytes)));
    var arithmetic = Of(new IrAssign(_a, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrConst(IrType.I32, 1))));
    var plainLoad = Of(new IrAssign(_a, Load(_plain)));
    var otherPlainLoad = Of(new IrAssign(_a, new IrConvert(IrType.I32, new IrArrayLoad(new IrLocalRef(new IrLocal("bytes", IrType.Span(IrType.U8))), Zero), IrConversion.Wrap)));
    yield return new TestCaseData(load, plainStore, false).SetName("Commutes_AVolatileLoadNotAcrossAStoreOfItsTarget");
    yield return new TestCaseData(load, plainLoad, false).SetName("Commutes_AVolatileLoadNotAcrossALoadOfItsTarget");
    yield return new TestCaseData(load, otherVolatile, false).SetName("Commutes_TwoVolatileAccessesOfTwoTargetsKeepTheirOrder");
    yield return new TestCaseData(otherVolatile, load, false).SetName("Commutes_TwoVolatileAccessesInTheOtherOrder");
    yield return new TestCaseData(load, arithmetic, true).SetName("Commutes_AVolatileLoadAcrossArithmeticOnLocals");
    yield return new TestCaseData(load, otherPlainLoad, true).SetName("Commutes_AVolatileLoadAcrossALoadOfAnotherTarget");
    yield return new TestCaseData(plainLoad, otherPlainLoad, true).SetName("Commutes_TwoPlainLoads");
  }

  /// <summary>Test design 3 and 4: what a volatile access commutes with.</summary>
  [TestCaseSource(nameof(Pairs))]
  public void AVolatileAccess_CommutesOnlyWithWhatTouchesNeitherItsTargetNorAnotherVolatileAccess(IrEffects first, IrEffects second, bool commutes)
    => Assert.That(first.Commutes(second), Is.EqualTo(commutes));

  [Test]
  public void TheVolatileTargets_AreJoinedAndCompared() {
    var load = Of(new IrAssign(_a, Load(_status)));
    var other = Of(new IrExprStmt(Load(_bytes)));
    var both = load.With(other);
    Assert.That(both.Volatile, Is.EquivalentTo(new[] { Elements(IrType.I32), Elements(IrType.U8) }));
    Assert.That(both.Same(Of(new IrAssign(_a, Load(_status)), new IrExprStmt(Load(_bytes)))), Is.True);
    Assert.That(load.Same(load with { Volatile = new HashSet<IrPlace>() }), Is.False);
  }

  private static IrEffects Volatile => Of(new IrAssign(_a, Load(_status)));

  private static IrEffects Plain => Of(new IrAssign(_a, Load(_plain)));

  private static IrEffects Pure => IrEffects.None;

  /// <summary>Test design 1: a volatile access is never eliminated, duplicated or resized; a plain one may be.</summary>
  [Test]
  public void TheContract_KeepsEveryVolatileAccess() {
    Assert.That(VolatileContract.MayEliminate(Volatile), Is.False);
    Assert.That(VolatileContract.MayEliminate(Pure), Is.True);
    Assert.That(VolatileContract.MayEliminate(Of(Store(_plain, Zero))), Is.False);
    Assert.That(VolatileContract.MayDuplicate(Volatile), Is.False);
    Assert.That(VolatileContract.MayDuplicate(Plain), Is.True);
    Assert.That(VolatileContract.MayResize(Volatile), Is.False);
    Assert.That(VolatileContract.MayResize(Plain), Is.True);
  }

  [Test]
  public void TheContract_ForwardsNoStoreToOrFromAVolatileAccess() {
    var volatileStore = Of(Store(_status, Zero));
    var plainStore = Of(Store(_plain, Zero));
    Assert.That(VolatileContract.MayForward(volatileStore, Plain), Is.False);
    Assert.That(VolatileContract.MayForward(plainStore, Volatile), Is.False);
    Assert.That(VolatileContract.MayForward(plainStore, Plain), Is.True);
  }

  /// <summary>Test design 2 to 4: a volatile access swaps only with code that touches no storage and cannot trap.</summary>
  [Test]
  public void TheContract_ReordersAVolatileAccessOnlyWithCodeThatTouchesNothing() {
    var arithmetic = Of(new IrAssign(_a, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrConst(IrType.I32, 1))));
    var otherVolatile = Of(new IrExprStmt(Load(_bytes)));
    var otherPlain = Of(new IrAssign(_a, new IrConvert(IrType.I32, new IrArrayLoad(new IrLocalRef(new IrLocal("bytes", IrType.Span(IrType.U8))), Zero), IrConversion.Wrap)));
    var trapping = new IrEffects { MayTrap = true };
    Assert.That(VolatileContract.MayReorder(Volatile, arithmetic), Is.True);
    Assert.That(VolatileContract.MayReorder(arithmetic, Volatile), Is.True);
    Assert.That(VolatileContract.MayReorder(Volatile, otherVolatile), Is.False);
    Assert.That(VolatileContract.MayReorder(Volatile, otherPlain), Is.False);
    Assert.That(VolatileContract.MayReorder(Volatile, new IrEffects { Writes = new HashSet<IrPlace> { new(IrPlaceKind.Global, "g") } }), Is.False);
    Assert.That(VolatileContract.MayReorder(Volatile, trapping), Is.False);
    Assert.That(VolatileContract.MayReorder(Plain, otherPlain), Is.True);
    Assert.That(VolatileContract.MayReorder(Plain, Of(Store(_plain, Zero))), Is.False);
  }

  [Test]
  public void TheContract_RefusesNoSummary() {
    Assert.That(() => VolatileContract.MayEliminate(null!), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayDuplicate(null!), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayResize(null!), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayForward(null!, Pure), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayForward(Pure, null!), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayReorder(null!, Pure), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayReorder(Pure, null!), Throws.ArgumentNullException);
  }

  /// <summary>
  /// Every device stands behind the device of any name; two named devices are apart as storage, but a write of each is an
  /// observable event, and two events keep their order (ADR 0016 §2).
  /// </summary>
  [Test]
  public void AnyDevice_OverlapsEveryDevice() {
    static IrEffects Writing(string device) => new() { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Device, device) } };
    Assert.That(Writing(IrResources.AnyDevice).Commutes(Writing("mmio.vga")), Is.False);
    Assert.That(Writing("mmio.vga").Commutes(Writing(IrResources.AnyDevice)), Is.False);
    Assert.That(IrResources.Overlaps(IrResources.Of(IrResourceKind.Device, "mmio.vga"), IrResources.Of(IrResourceKind.Device, "keyboard")), Is.False);
    Assert.That(Writing("mmio.vga").Commutes(Writing("keyboard")), Is.False);
    Assert.That(Writing("mmio.vga").Commutes(new IrEffects { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Memory, "ram") } }), Is.True);
    Assert.That(new IrEffects { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Environment) } }.Commutes(new IrEffects { Writes = new HashSet<IrPlace> { IrResources.Of(IrResourceKind.Process) } }), Is.False);
  }

}
