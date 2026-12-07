using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// The effect query consults the compatibility contract (ADR 0014 step 2, #1999): a volatile access keeps
/// its width and its order at every level, the contract decides about ordinary memory, and under the
/// strictest available level no device access is reordered.
/// </summary>
[TestFixture]
public sealed class ContractEffectTests {

  private static readonly IrLocal _status = new("status", IrType.Span(IrType.I32).Volatile());

  private static readonly IrLocal _plain = new("plain", IrType.Span(IrType.I32));

  private static readonly IrLocal _other = new("other", IrType.Span(IrType.I64));

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static IrConst Zero => new(IrType.I32, 0);

  private static IrArrayLoad Load(IrLocal view) => new(new IrLocalRef(view), Zero);

  private static IrFunction Function(params IrStmt[] statements)
    => new("F", true, IrType.Void, [_status, _plain, _other, _a], [], new IrBlock([.. statements, new IrReturn(null)]));

  private static IrEffects Of(params IrStmt[] statements) => IrEffectQuery.Of(new IrModule("M", [Function()])).Statements(statements);

  private static IrEffects Volatile => Of(new IrAssign(_a, Load(_status)));

  private static IrEffects Plain => Of(new IrAssign(_a, Load(_plain)));

  private static IrEffects OtherPlain => Of(new IrStore(new IrLocalRef(_other), Zero, new IrConst(IrType.I64, 1)));

  /// <summary>Code that touches no storage, not even a variable, and cannot trap.</summary>
  private static IrEffects Arithmetic => Of(new IrExprStmt(new IrBinary(IrBinaryOp.Add, Zero, Zero)));

  private static IEnumerable<CompatibilityContract> Available => [CompatibilityContract.Semantic, CompatibilityContract.Hardware];

  [Test]
  public void TheStatementsOfAFunction_HaveTheEffectsOfTheirAccesses() {
    Assert.That(Volatile.Volatile, Is.Not.Empty);
    Assert.That(Plain.Volatile, Is.Empty);
    Assert.That(Plain.ReadsAnything, Is.True);
    Assert.That(Of().Same(IrEffects.None), Is.True);
  }

  /// <summary>A volatile access keeps its width at every level; ordinary memory keeps it where the contract keeps access widths; code that touches no storage has no width to keep.</summary>
  [TestCase(CompatibilityLevel.Semantic, false, true, true)]
  [TestCase(CompatibilityLevel.Hardware, false, false, true)]
  [TestCase(CompatibilityLevel.Timing, false, false, true)]
  public void MayResize_FollowsTheVolatileQualifierAndTheContract(CompatibilityLevel level, bool volatileAccess, bool plain, bool arithmetic) {
    var contract = CompatibilityContract.Of(level);
    Assert.That(VolatileContract.MayResize(Volatile, contract), Is.EqualTo(volatileAccess));
    Assert.That(VolatileContract.MayResize(Plain, contract), Is.EqualTo(plain));
    Assert.That(VolatileContract.MayResize(Arithmetic, contract), Is.EqualTo(arithmetic));
  }

  /// <summary>The boundary of the issue: under the strictest available level no device access swaps with another access, only with code that touches no storage.</summary>
  [Test]
  public void UnderTheStrictestAvailableLevel_NoDeviceAccessIsReordered() {
    var strictest = Available.Last();
    Assert.That(strictest, Is.SameAs(CompatibilityContract.Hardware));
    Assert.That(VolatileContract.MayReorder(Volatile, Plain, strictest), Is.False);
    Assert.That(VolatileContract.MayReorder(Plain, Volatile, strictest), Is.False);
    Assert.That(VolatileContract.MayReorder(Volatile, Volatile, strictest), Is.False);
    Assert.That(VolatileContract.MayReorder(Volatile, Arithmetic, strictest), Is.True);
  }

  /// <summary>Every available level keeps memory at effect points and the order of external effects, so the contract allows the reorderings the effect model allows.</summary>
  [Test]
  public void TheAvailableLevels_ReorderAsTheEffectModel() {
    var summaries = new[] { Volatile, Plain, OtherPlain, Arithmetic, IrEffects.Unknown };
    foreach (var contract in Available)
      foreach (var first in summaries)
        foreach (var second in summaries)
          Assert.That(VolatileContract.MayReorder(first, second, contract), Is.EqualTo(VolatileContract.MayReorder(first, second)), $"{contract.Name}: {first} / {second}");
  }

  [Test]
  public void TheQuestions_RefuseNull() {
    Assert.That(() => VolatileContract.MayResize(Plain, null!), Throws.ArgumentNullException);
    Assert.That(() => VolatileContract.MayReorder(Plain, Plain, null!), Throws.ArgumentNullException);
    Assert.That(() => IrEffectQuery.Of(new IrModule("M", [Function()])).Statements(null!), Throws.ArgumentNullException);
  }

  /// <summary>A rule asks its context before it resizes accesses: a volatile access refuses at every level, ordinary memory where the contract keeps widths, and a note says which.</summary>
  [TestCase(CompatibilityLevel.Semantic, true, null)]
  [TestCase(CompatibilityLevel.Hardware, false, "O0140 not applied: the hardware compatibility contract keeps the width of every memory access")]
  public void ARuleThatResizesOrdinaryMemory_AsksTheContract(CompatibilityLevel level, bool allowed, string? note) {
    var notes = new List<string>();
    var context = new RuleContext(Function(), RuleTarget.Neutral) { Contract = CompatibilityContract.Of(level), Note = notes.Add };
    Assert.That(context.MayResize("O0140", context.Effects.Statements([new IrExprStmt(Load(_plain))])), Is.EqualTo(allowed));
    Assert.That(notes, Is.EqualTo(note is null ? [] : new[] { note }));
  }

  [TestCase(CompatibilityLevel.Semantic)]
  [TestCase(CompatibilityLevel.Hardware)]
  public void ARuleThatResizesAVolatileAccess_IsRefusedAtEveryLevel(CompatibilityLevel level) {
    var notes = new List<string>();
    var remarks = new List<RefusedRemark>();
    var context = new RuleContext(Function(), RuleTarget.Neutral) { Contract = CompatibilityContract.Of(level), Note = notes.Add, Remark = remarks.Add };
    Assert.That(context.MayResize("O0141", context.Effects.Statements([new IrStore(new IrLocalRef(_status), Zero, Zero)])), Is.False);
    Assert.That(notes, Is.EqualTo(new[] { "O0141 not applied: a volatile access keeps its width" }));
    Assert.That(remarks.Select(remark => (remark.Rule, remark.Site.Function, remark.Reason)), Is.EqualTo(new[] { ("O0141", "F", RefusalReason.Volatility) }));
  }

}
