using System;
using System.Collections.Concurrent;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Legalize.Capabilities;

/// <summary>
/// The capability query of a backend in one profile (ADR 0302), answered by its legalization and its
/// check. An operation is asked as a probe: a function that only computes it, its operands that are not
/// constants turned into parameters.
/// - <b>Native</b> when legalizing the probe keeps it unchanged and the check accepts the result.
/// - <b>Legalizable</b> when legalizing replaces it and the check accepts what legalization left. The
///   answer names the helper of the library the result calls, or <see cref="ITargetCapabilityQuery.Sequence"/>.
/// - <b>Unrepresentable</b> when the check refuses what legalization left, and accepts the probe without
///   the operation or a function of no parameters at all: then the operation, or the types of its
///   operands, is what it refuses.
/// A check that refuses even a function of nothing (a module that lacks an entry point, say) decides
/// nothing, and neither does a legalization or a check that cannot take the probe on its own: the
/// operation then counts as native. Native is the answer of the probe <c>RuleTarget.Legalized</c> asked
/// before (#2162 step A), except for operands of a type the check refuses in any function: that probe
/// counted them as native, this query as unrepresentable. Each operator, type and set of constant
/// operands is probed once.
/// </summary>
public sealed class BackendCapabilityQuery : ITargetCapabilityQuery {

  private const string ProbeName = "probe";

  private readonly Func<IrModule, IrModule> _lower;
  private readonly Func<IrModule, bool> _accepts;
  private readonly ConcurrentDictionary<string, Answer> _answers = new(StringComparer.Ordinal);

  private BackendCapabilityQuery(Func<IrModule, IrModule> lower, Func<IrModule, bool> accepts, ICostModel? costs) {
    this._lower = lower;
    this._accepts = accepts;
    this.Costs = costs;
  }

  /// <summary>The query of a backend in a profile.</summary>
  /// <param name="lower">The backend's legalization for the profile.</param>
  /// <param name="accepts">The backend's check for the profile: whether it can emit a legalized module; absent accepts every module.</param>
  /// <param name="costs">The profile's cost model; absent for a profile without a cost profile.</param>
  /// <returns>The query.</returns>
  public static BackendCapabilityQuery For(Func<IrModule, IrModule> lower, Func<IrModule, bool>? accepts = null, ICostModel? costs = null) {
    ArgumentNullException.ThrowIfNull(lower);
    return new(lower, accepts ?? (_ => true), costs);
  }

  /// <inheritdoc />
  public ICostModel? Costs { get; }

  /// <summary>How many probes the query has run, one per signature asked.</summary>
  public int Probes => this._answers.Count;

  /// <inheritdoc />
  public CapabilityLevel Level(IrExpr operation) => this.Ask(operation).Level;

  /// <inheritdoc />
  public bool Representable(IrExpr operation) => this.Level(operation) != CapabilityLevel.Unrepresentable;

  /// <inheritdoc />
  public bool Native(IrExpr operation) => this.Level(operation) == CapabilityLevel.Native;

  /// <inheritdoc />
  public string? Legalizable(IrExpr operation) => this.Ask(operation).Form;

  /// <inheritdoc />
  public bool Observable(IrExpr operation) => this.Ask(operation).Observable;

  private Answer Ask(IrExpr operation) {
    ArgumentNullException.ThrowIfNull(operation);
    if (operation is not (IrIntrinsic or IrBinary))
      return Answer.Native;

    var probe = Probe(operation);
    return this._answers.GetOrAdd(Signature(probe), _ => this.Run(probe));
  }

  /// <summary>The operation with each operand that is not a constant replaced by a parameter of its type.</summary>
  private static IrExpr Probe(IrExpr operation) {
    var operands = IrShape.Operands(operation);
    return IrShape.With(operation, [.. operands.Select((operand, index) => operand is IrConst ? operand : new IrLocalRef(new($"p{index}", operand.Type)))]);
  }

  private static string Signature(IrExpr probe)
    => $"{RuleTarget.Describe(probe)}({string.Join(", ", IrShape.Operands(probe).Select(operand => operand is IrConst constant ? $"{constant.Type} {constant.Value}" : operand.Type.ToString()))})";

  private Answer Run(IrExpr operation) {
    var parameters = IrShape.Operands(operation).OfType<IrLocalRef>().Select(reference => reference.Local).ToList();
    // An operation of no value, such as a store, is a statement of its own.
    IrStmt statement = operation.Type == IrType.Void ? new IrExprStmt(operation) : new IrReturn(operation);
    var module = new IrModule(ProbeName, [new IrFunction(ProbeName, true, operation.Type, parameters, [], new IrBlock([statement]))]);
    // The same parameters and nothing done with them: what the check says of the module around the operation.
    var empty = new IrModule(ProbeName, [new IrFunction(ProbeName, true, IrType.Void, parameters, [], new IrBlock([]))]);
    // Nothing at all: a check that accepts it but refuses the parameters refuses the types of the operands.
    var shell = new IrModule(ProbeName, [new IrFunction(ProbeName, true, IrType.Void, [], [], new IrBlock([]))]);
    IrModule lowered;
    try {
      lowered = this._lower(module);
    } catch (Exception exception) when (Undecided(exception)) {
      return Answer.Native;
    }

    var function = lowered.Functions.FirstOrDefault(candidate => candidate.Name == ProbeName);
    var kept = function is { Body.Statements: [var single] }
      && single switch {
        IrExprStmt { Expression: var value } => IrShape.Same(value, operation),
        IrReturn { Value: { } value } => IrShape.Same(value, operation),
        _ => false
      };
    bool refused;
    try {
      refused = !this._accepts(lowered) && (this._accepts(empty) || this._accepts(shell));
    } catch (Exception exception) when (Undecided(exception)) {
      // A check that cannot take the probe decides nothing: what legalization kept stays native, what it replaced stays replaced.
      refused = false;
    }

    if (refused)
      return Answer.Unrepresentable;

    var observable = Keeps(IrEffectQuery.Of(module, ProbeName), IrEffectQuery.Of(lowered, ProbeName));
    return kept ? Answer.Native with { Observable = observable } : new(CapabilityLevel.Legalizable, Form(lowered, function), observable);
  }

  private static bool Undecided(Exception exception) => exception is InvalidOperationException or NotSupportedException or ArgumentException;

  /// <summary>The helper of the library the legalized probe calls, by its library name; a sequence where it calls none.</summary>
  private static string Form(IrModule lowered, IrFunction? function) {
    var helpers = lowered.Implementations.ToDictionary(pair => pair.Function, pair => pair.Implementation, StringComparer.Ordinal);
    var called = function is null ? null : IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function).FirstOrDefault(helpers.ContainsKey);
    return called is null ? ITargetCapabilityQuery.Sequence : helpers[called];
  }

  /// <summary>Whether the legalized form keeps what the semantic contract observes of the operation: its volatile accesses, its traps and its writes.</summary>
  private static bool Keeps(IrEffects before, IrEffects after)
    => before.Volatile.SetEquals(after.Volatile) && before.MayTrap == after.MayTrap
       && before.WritesEverything == after.WritesEverything && before.Writes.SetEquals(after.Writes);

  private sealed record Answer(CapabilityLevel Level, string? Form, bool Observable) {

    public static Answer Native { get; } = new(CapabilityLevel.Native, null, true);

    public static Answer Unrepresentable { get; } = new(CapabilityLevel.Unrepresentable, null, false);

  }

}
