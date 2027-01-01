using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize.Capabilities;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.Capabilities;

/// <summary>
/// The capability query of a backend in a profile (ADR 0302, #2200): the probe that <c>RuleTarget.Legalized</c>
/// asked, moved into the legalization layer, and the levels it answers besides Native.
/// </summary>
[TestFixture]
public sealed class BackendCapabilityQueryTests {

  private static readonly IrLocal _x = new("x", IrType.U32);
  private static readonly IrIntrinsic _rotate = new(IrIntrinsicOp.RotateLeft, IrType.U32, [new IrLocalRef(_x), new IrConst(IrType.I32, 8)]);
  private static readonly IrType[] _types = [IrType.U8, IrType.U16, IrType.U32, IrType.U64, IrType.I32, IrType.I64];

  /// <summary>A legalization that replaces every intrinsic of one operator by a constant, a sequence of no helper.</summary>
  private static Func<IrModule, IrModule> Replacing(IrIntrinsicOp op, List<IrModule>? asked = null) => module => {
    asked?.Add(module);
    return module with {
      Functions = [.. module.Functions.Select(function => function with {
        Body = new IrBlock([.. function.Body.Statements.Select(statement => statement is IrReturn { Value: IrIntrinsic intrinsic } && intrinsic.Op == op
          ? new IrReturn(new IrConst(intrinsic.Type, 0)) : statement)])
      })]
    };
  };

  /// <summary>A legalization that replaces every return by a call of a helper it copies into the module, as a library does.</summary>
  private static IrModule CallingHelper(IrModule module) {
    var helper = new IrFunction("Polypiler_Rotate", false, IrType.U32, [_x], [], new IrBlock([new IrReturn(new IrLocalRef(_x))]));
    var probe = module.Functions.Single();
    var called = probe with { Body = new IrBlock([new IrReturn(new IrCall(helper.Name, IrType.U32, [new IrLocalRef(probe.Parameters[0])]))]) };
    return module with { Functions = [called, helper], Implementations = [(helper.Name, "RotateLeft32")] };
  }

  private static BackendCapabilityQuery Translating(string to, string profile)
    => TranslateCommand.CapabilityQuery(new Dictionary<string, string> { ["--to"] = to, ["--profile"] = profile });

  [Test]
  public void For_RefusesANullLegalization()
    => Assert.That(() => BackendCapabilityQuery.For(null!), Throws.ArgumentNullException);

  [Test]
  public void AnOperationTheLegalizationKeeps_IsNative() {
    var query = BackendCapabilityQuery.For(module => module);
    Assert.That(query.Level(_rotate), Is.EqualTo(CapabilityLevel.Native));
    Assert.That(query.Native(_rotate), Is.True);
    Assert.That(query.Representable(_rotate), Is.True);
    Assert.That(query.Legalizable(_rotate), Is.Null);
    Assert.That(query.Observable(_rotate), Is.True);
  }

  [Test]
  public void AnOperationTheLegalizationReplaces_IsLegalizableAsASequence() {
    var query = BackendCapabilityQuery.For(Replacing(IrIntrinsicOp.RotateLeft));
    Assert.That(query.Level(_rotate), Is.EqualTo(CapabilityLevel.Legalizable));
    Assert.That(query.Native(_rotate), Is.False);
    Assert.That(query.Representable(_rotate), Is.True);
    Assert.That(query.Legalizable(_rotate), Is.EqualTo(ITargetCapabilityQuery.Sequence));
    Assert.That(query.Native(_rotate with { Op = IrIntrinsicOp.RotateRight }), Is.True);
  }

  [Test]
  public void AHelperOfALibrary_IsNamedByItsLibraryName() {
    var query = BackendCapabilityQuery.For(CallingHelper);
    Assert.That(query.Level(_rotate), Is.EqualTo(CapabilityLevel.Legalizable));
    Assert.That(query.Legalizable(_rotate), Is.EqualTo("RotateLeft32"));
  }

  [Test]
  public void AProbe_KeepsItsConstantsAndMakesTheRestParameters() {
    var asked = new List<IrModule>();
    BackendCapabilityQuery.For(Replacing(IrIntrinsicOp.PopCount, asked)).Level(_rotate);
    var probe = asked.Single().Functions.Single();
    Assert.That(probe.Parameters, Has.Count.EqualTo(1));
    Assert.That(probe.Body.Statements.Single(), Is.TypeOf<IrReturn>().With.Property(nameof(IrReturn.Value)).Matches<IrIntrinsic>(
      intrinsic => intrinsic.Arguments[0] is IrLocalRef { Local.Type.Kind: IrTypeKind.U32 } && intrinsic.Arguments[1] is IrConst { Value: 8 }));
  }

  [Test]
  public void ABinaryOperation_IsAskedWithParameterOperands() {
    var asked = new List<IrModule>();
    var query = BackendCapabilityQuery.For(module => {
      asked.Add(module);
      return module with { Functions = [] };
    });
    var multiply = new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(new("a", IrType.I64)), new IrLocalRef(new("b", IrType.I64)));
    Assert.That(query.Native(multiply), Is.False);
    var probe = asked.Single().Functions.Single();
    Assert.That(probe.Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I64, IrType.I64 }));
    Assert.That(probe.ReturnType, Is.EqualTo(IrType.I64));
  }

  /// <summary>Test design #7: one probe per operator, type and constants, whatever is asked of it.</summary>
  [Test]
  public void EachSignature_IsProbedOnce() {
    var asked = new List<IrModule>();
    var query = BackendCapabilityQuery.For(Replacing(IrIntrinsicOp.RotateLeft, asked));
    query.Level(_rotate);
    query.Native(_rotate with { Arguments = [new IrLocalRef(new("y", IrType.U32)), new IrConst(IrType.I32, 8)] });
    query.Legalizable(_rotate);
    query.Observable(_rotate);
    Assert.That(asked, Has.Count.EqualTo(1));
    Assert.That(query.Probes, Is.EqualTo(1));
    query.Level(_rotate with { Arguments = [new IrLocalRef(_x), new IrConst(IrType.I32, 9)] });
    Assert.That(asked, Has.Count.EqualTo(2));
    Assert.That(query.Probes, Is.EqualTo(2));
  }

  /// <summary>Test design #4: a legalization that cannot take the probe decides nothing, as before.</summary>
  [Test]
  public void ALegalizationThatCannotTakeTheProbe_DecidesNothing() {
    foreach (var exception in new Exception[] { new InvalidOperationException(), new NotSupportedException(), new ArgumentException() })
      Assert.That(BackendCapabilityQuery.For(_ => throw exception).Level(_rotate), Is.EqualTo(CapabilityLevel.Native));
  }

  [Test]
  public void AnyOtherFailure_IsNotSwallowed()
    => Assert.That(() => BackendCapabilityQuery.For(_ => throw new IndexOutOfRangeException()).Level(_rotate), Throws.TypeOf<IndexOutOfRangeException>());

  [Test]
  public void AnyOtherExpression_IsNativeWithoutAProbe() {
    var query = BackendCapabilityQuery.For(_ => throw new IndexOutOfRangeException());
    Assert.That(query.Level(new IrLocalRef(_x)), Is.EqualTo(CapabilityLevel.Native));
    Assert.That(query.Probes, Is.Zero);
    Assert.That(() => query.Level(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void ALegalizationThatLeavesAnotherStatement_IsNotNative() {
    var query = BackendCapabilityQuery.For(module => module with {
      Functions = [module.Functions.Single() with { Body = new IrBlock([new IrReturn(null)]) }]
    });
    Assert.That(query.Native(_rotate), Is.False);
  }

  [Test]
  public void ALegalizationThatDropsTheProbe_IsASequence() {
    var query = BackendCapabilityQuery.For(module => module with { Functions = [] });
    Assert.That(query.Legalizable(_rotate), Is.EqualTo(ITargetCapabilityQuery.Sequence));
    Assert.That(query.Observable(_rotate), Is.False, "nothing of the probe is left to tell what it does");
  }

  /// <summary>A store has no value: its probe is a statement of its own.</summary>
  [Test]
  public void AnOperationOfNoValue_IsProbedAsAStatement() {
    var store = new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void,
      [new IrLocalRef(new("b", IrType.Array(IrType.U8))), new IrLocalRef(new("i", IrType.I32)), new IrLocalRef(new("v", IrType.U16))]);
    var asked = new List<IrModule>();
    Assert.That(BackendCapabilityQuery.For(module => {
      asked.Add(module);
      return module;
    }).Native(store), Is.True);
    Assert.That(asked.Single().Functions.Single().Body.Statements.Single(), Is.TypeOf<IrExprStmt>());
  }

  /// <summary>What legalization keeps is native only when the check accepts it, unless the check refuses the module around it anyway.</summary>
  [TestCase(true, true, CapabilityLevel.Native)]
  [TestCase(false, true, CapabilityLevel.Unrepresentable)]
  [TestCase(false, false, CapabilityLevel.Native)]
  public void TheCheck_DecidesWhatLegalizationKeeps(bool acceptsProbe, bool acceptsEmpty, CapabilityLevel level) {
    var query = BackendCapabilityQuery.For(module => module,
      module => module.Functions.Single().Body.Statements.Count == 0 ? acceptsEmpty : acceptsProbe);
    Assert.That(query.Level(_rotate), Is.EqualTo(level));
    Assert.That(query.Representable(_rotate), Is.EqualTo(level != CapabilityLevel.Unrepresentable));
    Assert.That(query.Observable(_rotate), Is.EqualTo(level != CapabilityLevel.Unrepresentable));
  }

  /// <summary>What legalization replaced is legalizable unless the check refuses it; it is never native.</summary>
  [TestCase(true, true, CapabilityLevel.Legalizable)]
  [TestCase(false, true, CapabilityLevel.Unrepresentable)]
  [TestCase(false, false, CapabilityLevel.Legalizable)]
  public void TheCheck_DecidesWhatLegalizationReplaced(bool acceptsProbe, bool acceptsEmpty, CapabilityLevel level) {
    var query = BackendCapabilityQuery.For(Replacing(IrIntrinsicOp.RotateLeft),
      module => module.Functions.Single().Body.Statements is [IrReturn { Value: IrConst }] ? acceptsProbe : acceptsEmpty);
    Assert.That(query.Level(_rotate), Is.EqualTo(level));
    Assert.That(query.Legalizable(_rotate), Is.EqualTo(level == CapabilityLevel.Legalizable ? ITargetCapabilityQuery.Sequence : null));
  }

  /// <summary>A check that refuses the parameters of the probe but not a function of nothing refuses the types of the operands.</summary>
  [TestCase(true, CapabilityLevel.Unrepresentable)]
  [TestCase(false, CapabilityLevel.Native)]
  public void TheCheck_RefusesTheTypesOfTheOperands(bool acceptsShell, CapabilityLevel level) {
    var query = BackendCapabilityQuery.For(module => module,
      module => module.Functions.Single().Parameters.Count == 0 && acceptsShell);
    Assert.That(query.Level(_rotate), Is.EqualTo(level));
  }

  [Test]
  public void ACheckThatCannotTakeTheProbe_DecidesNothing() {
    Assert.That(BackendCapabilityQuery.For(module => module, _ => throw new NotSupportedException()).Level(_rotate), Is.EqualTo(CapabilityLevel.Native));
    Assert.That(BackendCapabilityQuery.For(Replacing(IrIntrinsicOp.RotateLeft), _ => throw new NotSupportedException()).Level(_rotate), Is.EqualTo(CapabilityLevel.Legalizable));
  }

  /// <summary>A volatile store that legalization turns into a plain one keeps its value but not what the contract observes.</summary>
  [Test]
  public void ALegalizationThatDropsAVolatileAccess_IsNotObservable() {
    var pointer = new IrLocal("p", IrType.Pointer(IrType.U8).Volatile());
    var store = new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [new IrLocalRef(pointer), new IrLocalRef(new("v", IrType.U8))]);
    Assert.That(BackendCapabilityQuery.For(module => module).Observable(store), Is.True);
    var plain = BackendCapabilityQuery.For(module => module with {
      Functions = [module.Functions.Single() with { Body = new IrBlock([]) }]
    });
    Assert.That(plain.Level(store), Is.EqualTo(CapabilityLevel.Legalizable));
    Assert.That(plain.Observable(store), Is.False);
  }

  [Test]
  public void Profitable_IsAskedOfTheCostModel() {
    Assert.That(BackendCapabilityQuery.For(module => module).Profitable([new("native", new Cost(1, 1))], Objective.Speed), Is.Null);
    var costs = new Ranking();
    var query = BackendCapabilityQuery.For(module => module, costs: costs);
    Assert.That(query.Costs, Is.SameAs(costs));
    var decision = query.Profitable([new("helper", new Cost(14, 3)), new("original", new Cost(3, 2))], Objective.Speed);
    Assert.That(decision?.Form, Is.EqualTo("original"));
    Assert.That(() => ((ITargetCapabilityQuery)null!).Profitable([], Objective.Speed), Throws.ArgumentNullException);
  }

  /// <summary>Test design #1, #2 and #5: the levels the backends answer through translate.</summary>
  [TestCase("csharp", "net10.0", CapabilityLevel.Native, null)]
  [TestCase("csharp", "net2.0", CapabilityLevel.Legalizable, "RotateLeft32")]
  [TestCase("javascript", "es2022", CapabilityLevel.Legalizable, "RotateLeft32")]
  public void Translate_AnswersTheRotate(string to, string profile, CapabilityLevel level, string? helper) {
    var query = Translating(to, profile);
    Assert.That(query.Level(_rotate), Is.EqualTo(level));
    Assert.That(query.Legalizable(_rotate), Is.EqualTo(helper));
  }

  [TestCase("u8")]
  [TestCase("u64")]
  public void Translate_AnswersTheNarrowestAndTheWidestType(string type) {
    var parsed = _types.Single(candidate => candidate.ToString() == type);
    var count = new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [new IrLocalRef(new("x", parsed))]);
    Assert.That(Translating("csharp", "net10.0").Representable(count), Is.True);
  }

  /// <summary>Test design #3: Batch has no pointer to store through, volatile or not.</summary>
  [Test]
  public void Translate_RefusesAVolatileStoreInBatch() {
    var pointer = new IrLocal("p", IrType.Pointer(IrType.U8).Volatile());
    var store = new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [new IrLocalRef(pointer), new IrLocalRef(new("v", IrType.U8))]);
    Assert.That(Translating("batch", "dos622").Representable(store), Is.False);
  }

  /// <summary>
  /// Test design #6: the query answers Native as the probe of <see cref="RuleTarget.Legalized"/> does, for every
  /// binary operator and every intrinsic of one, two or three operands of six integer types, on two profiles.
  /// </summary>
  [TestCase("csharp", "net10.0")]
  [TestCase("javascript", "es5")]
  public void Native_AgreesWithTheOldProbe(string to, string profile) {
    var options = new Dictionary<string, string> { ["--to"] = to, ["--profile"] = profile };
    var query = TranslateCommand.CapabilityQuery(options);
    var (lower, accepts) = TranslateCommand.Probing(options);
    var oracle = RuleTarget.Neutral.Legalized(lower, accepts).Native!;
    var operations = Operations().ToList();
    var differences = operations.Where(operation => Answer(() => query.Native(operation)) != Answer(() => oracle(operation))).Select(RuleTarget.Describe).ToList();
    Assert.That(differences, Is.Empty);
    Assert.That(operations, Has.Count.GreaterThan(300));
  }

  private static string Answer(Func<bool> ask) {
    try {
      return ask() ? "native" : "missing";
    } catch (Exception exception) {
      return exception.GetType().Name;
    }
  }

  private static IEnumerable<IrExpr> Operations() {
    foreach (var type in _types) {
      IrExpr Operand(int index) => new IrLocalRef(new($"a{index}", type));
      foreach (var op in Enum.GetValues<IrBinaryOp>())
        yield return new IrBinary(op, Operand(0), Operand(1));

      foreach (var op in Enum.GetValues<IrIntrinsicOp>()) {
        yield return new IrIntrinsic(op, type, [Operand(0)]);
        yield return new IrIntrinsic(op, type, [Operand(0), Operand(1)]);
        yield return new IrIntrinsic(op, type, [Operand(0), new IrConst(IrType.I32, 3)]);
        yield return new IrIntrinsic(op, type, [Operand(0), Operand(1), Operand(2)]);
      }
    }
  }

  /// <summary>A cost model that ranks by the objective alone.</summary>
  private sealed class Ranking : ICostModel {

    public Cost Of(OperationKey op) => new(1, 1);

    public Decision Choose(IReadOnlyList<Alternative> alternatives, Objective objective) => CostModel.Rank(alternatives, objective);

    public bool IsAvailable(string form) => true;

  }

}
