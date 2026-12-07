using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize;

/// <summary>
/// What a rule may know about the target before the backend runs: the answers of the backend's
/// capability table to the questions a rule asks.
/// </summary>
/// <param name="RemainderFromQuotient">
/// Whether the target computes <c>a - (a / b) * b</c> from a quotient it already has faster than a
/// second division for <c>a % b</c>.
/// </param>
public sealed record RuleTarget(bool RemainderFromQuotient) {

  /// <summary>A target that has said nothing: every question is answered no.</summary>
  public static RuleTarget Neutral { get; } = new(false);

}

/// <summary>A block around the statements a rule is asked about.</summary>
/// <param name="Statements">The statements of the enclosing block.</param>
/// <param name="Index">The position of the statement that holds the inner block.</param>
public sealed record RuleFrame(IReadOnlyList<IrStmt> Statements, int Index) {

  /// <summary>The statement that holds the inner block.</summary>
  public IrStmt Owner => this.Statements[this.Index];

}

/// <summary>
/// The function a rule works in and the facts about its variables that every rule may rely on: which
/// variables never change after their declaration and what they hold, and - for the statements a
/// rule is asked about - the blocks around them.
/// </summary>
public sealed class RuleContext {

  private readonly Dictionary<IrLocal, int> _writes = [];
  private readonly Dictionary<IrLocal, IrExpr> _initializers = [];
  private readonly HashSet<IrLocal> _parameters;
  private readonly List<RuleFrame> _frames = [];
  private IrEffectTable? _effects;
  private string? _proofNote;
  private string? _proof;
  private string? _proven;
  private Func<string>? _position;

  /// <summary>The reason codes of the refusals the rules state in words; a refusal not listed is one of <see cref="RefusalReason.Shape"/>.</summary>
  private static readonly Dictionary<string, RefusalReason> _reasons = new(StringComparer.Ordinal) {
    ["operand may trap or have effects"] = RefusalReason.Effects,
    ["loop body has effects"] = RefusalReason.Effects,
    ["checked arithmetic"] = RefusalReason.TrapOrder,
    ["non-wrapping arithmetic"] = RefusalReason.TrapOrder,
    ["input may be zero"] = RefusalReason.Bounds,
    ["reciprocal is not exact for the operand range"] = RefusalReason.Bounds,
    ["multiplication may wrap"] = RefusalReason.Bounds,
    ["divisor out of range"] = RefusalReason.Bounds,
    ["expression too large"] = RefusalReason.Profitability,
    ["coefficient is trivial"] = RefusalReason.Profitability
  };

  /// <summary>The detail of a refuted proof: a counterexample exists.</summary>
  public const string NotEquivalent = "not equivalent";

  /// <summary>Collects the facts of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="target">What the target says about the costs a rule asks for.</param>
  public RuleContext(IrFunction function, RuleTarget target) {
    this.Function = function;
    this.Target = target;
    this._parameters = [.. function.Parameters];
    foreach (var statement in IrStatements.All(function.Body)) {
      switch (statement) {
        case IrAssign assign:
          this.Count(assign.Local);
          break;
        case IrFieldStore store when IrStatements.Root(store.Target) is { } changed:
          // A struct whose field is written holds another value afterwards.
          this.Count(changed);
          break;
        case IrDeclare declare:
          this.Count(declare.Local);
          if (declare.Initializer is null)
            this.Count(declare.Local);
          else
            this._initializers[declare.Local] = declare.Initializer;

          break;
        case IrUsing scope:
          // A resource holds what its scope acquired, which no rule may compute again in its place: no initializer is recorded.
          this.Count(scope.Resource);
          break;
      }
    }

    foreach (var step in IrStatements.AllExpressions(function.Body).SelectMany(IrShape.Nodes).OfType<IrStep>())
      if (step.Target is IrLocalRef reference)
        this.Count(reference.Local);

    // An assignment inside an expression writes its variable as well.
    foreach (var bind in IrStatements.AllExpressions(function.Body).SelectMany(IrShape.Nodes).OfType<IrBind>())
      this.Count(bind.Local);

    // A variable a closure captures may be written by the closure whenever it is called: it holds no one value.
    foreach (var captured in IrClosures.Captured(function.Body)) {
      this.Count(captured);
      this.Count(captured);
    }
  }

  /// <summary>The function.</summary>
  public IrFunction Function { get; }

  /// <summary>What the target says about costs.</summary>
  public RuleTarget Target { get; }

  /// <summary>The host's equivalence prover; absent means proof-dependent rules cannot fire.</summary>
  public IRecognitionProver? Prover { get; init; }

  /// <summary>Receives proof verdicts and precondition refusals.</summary>
  public Action<string>? Note { get; init; }

  /// <summary>Receives the structured remark of every refusal (#1998).</summary>
  public Action<RefusedRemark>? Remark { get; init; }

  /// <summary>The reason code of a refusal a rule states in words.</summary>
  /// <param name="detail">The words.</param>
  /// <returns>Its code: <see cref="RefusalReason.Shape"/> unless the words name another check.</returns>
  public static RefusalReason ReasonOf(string detail) => _reasons.TryGetValue(detail, out var reason) ? reason : RefusalReason.Shape;

  /// <summary>Reports that a rule refuses its candidate, with the reason code its words have (<see cref="ReasonOf"/>).</summary>
  /// <param name="id">The rule.</param>
  /// <param name="detail">What the check found.</param>
  public void Refuse(string id, string detail) => this.Refuse(id, ReasonOf(detail), detail);

  /// <summary>Reports that a rule refuses its candidate: a note for <c>--explain-opt</c> and a structured remark.</summary>
  /// <param name="id">The rule.</param>
  /// <param name="reason">The code of the check.</param>
  /// <param name="detail">What the check found.</param>
  public void Refuse(string id, RefusalReason reason, string detail) {
    this.Note?.Invoke($"{id} not applied: {detail}");
    this.Remark?.Invoke(new(id, this.Site, reason, detail));
  }

  /// <summary>Where the current attempt is: the function, and the statement the pipeline said when it began the attempt.</summary>
  public RemarkSite Site => new(this.Function.Name, this._position?.Invoke() ?? "");

  /// <summary>Which observable behaviour the translation keeps (ADR 0014); <see cref="CompatibilityContract.Semantic"/> unless said.</summary>
  public CompatibilityContract Contract { get; init; } = CompatibilityContract.Default;

  /// <summary>
  /// Whether the contract forbids a rewrite that changes a dimension it keeps; a refusal is reported
  /// with the reason code <see cref="RefusalReason.Contract"/> and names the contract.
  /// </summary>
  /// <param name="id">The rule.</param>
  /// <param name="dimension">What the rewrite changes.</param>
  /// <returns><see langword="true"/> when the rewrite must not apply.</returns>
  public bool Forbids(string id, CompatibilityDimension dimension) {
    if (!this.Contract.Keeps(dimension))
      return false;

    this.Refuse(id, RefusalReason.Contract, $"the {this.Contract.Name} compatibility contract keeps {CompatibilityContract.Describe(dimension)}");
    return true;
  }

  /// <summary>The effect summaries of the function, for the questions a rule asks of the accesses it would replace (ADR 0012).</summary>
  public IrEffectTable Effects => this._effects ??= IrEffectQuery.Of(new IrModule(this.Function.Name, [this.Function]));

  /// <summary>
  /// Whether a rule may replace accesses by accesses of another width (ADR 0014): never a volatile access,
  /// and ordinary memory not where the contract keeps the width of every access. A refusal is reported
  /// with the reason code <see cref="RefusalReason.Volatility"/> or <see cref="RefusalReason.Contract"/>.
  /// </summary>
  /// <param name="id">The rule.</param>
  /// <param name="accesses">The summary of the accesses it would replace (<see cref="IrEffectTable.Statements"/>).</param>
  /// <returns><see langword="true"/> when the rule may apply.</returns>
  public bool MayResize(string id, IrEffects accesses) {
    ArgumentNullException.ThrowIfNull(accesses);
    if (!VolatileContract.MayResize(accesses)) {
      this.Refuse(id, RefusalReason.Volatility, "a volatile access keeps its width");
      return false;
    }

    return VolatileContract.MayResize(accesses, this.Contract) || !this.Forbids(id, CompatibilityDimension.AccessWidths);
  }

  /// <summary>Starts a rule attempt, discarding any uncommitted proof report from the previous attempt.</summary>
  /// <param name="position">The path of the statement the attempt is at, computed only when a remark needs it; none outside a pipeline.</param>
  public void BeginAttempt(Func<string>? position = null) {
    this._proofNote = null;
    this._proof = null;
    this._proven = null;
    this._position = position;
  }

  /// <summary>Reports the proof of a replacement only after the host has committed that replacement.</summary>
  /// <returns>The proof of the replacement and what it showed, or two <see langword="null"/>s for one that needed none.</returns>
  public (string? Proof, string? Detail) ReportApplication() {
    if (this._proofNote is { } note)
      this.Note?.Invoke(note);

    var report = (this._proof, this._proven);
    this._proofNote = null;
    this._proof = null;
    this._proven = null;
    return report;
  }

  /// <summary>Proves a replacement; refusals are immediate, while success is reported by <see cref="ReportApplication"/>.</summary>
  /// <param name="id">The rule.</param>
  /// <param name="before">The candidate.</param>
  /// <param name="after">The replacement.</param>
  /// <param name="description">The recovered operation and source form for the report.</param>
  /// <param name="refutation">
  /// What a refuted proof means for this candidate, reported instead of <c>not equivalent</c>; a rule whose
  /// structure is fixed and whose only open condition is a range states that condition here.
  /// </param>
  /// <returns>The replacement only when proved.</returns>
  public IrExpr? Confirm(string id, IrExpr before, IrExpr after, string description, string? refutation = null) {
    var proof = this.Prover?.Prove(id, before, after, this) ?? new RecognitionProof(false, "proof unavailable");
    if (proof.Proved) {
      this._proofNote = $"{id} applied: {description} [proof: {proof.Detail}]";
      this._proof = proof.Detail;
      this._proven = description;
    } else {
      this.Refuse(id, RefusalReason.Proof, refutation is not null && proof.Detail == NotEquivalent ? refutation : proof.Detail);
    }

    return proof.Proved ? after : null;
  }

  /// <summary>
  /// Accepts a replacement on a checked certificate instead of a solver run, for a rule whose precondition is
  /// itself the proof; like a proved replacement, it is reported only by <see cref="ReportApplication"/>.
  /// </summary>
  /// <param name="id">The rule.</param>
  /// <param name="after">The replacement.</param>
  /// <param name="description">The recovered operation and the certificate's numbers.</param>
  /// <param name="proofClass">The proof class the certificate belongs to.</param>
  /// <returns>The replacement.</returns>
  public IrExpr Certify(string id, IrExpr after, string description, string proofClass) {
    this._proofNote = $"{id} applied: {description} [proof: {proofClass}]";
    this._proof = proofClass;
    this._proven = description;
    return after;
  }

  /// <summary>The blocks around the statements a rule is asked about, the outermost first; empty for the body of the function.</summary>
  public IReadOnlyList<RuleFrame> Frames => this._frames;

  private void Count(IrLocal local) => this._writes[local] = this._writes.GetValueOrDefault(local) + 1;

  /// <summary>
  /// Whether a variable holds one value wherever it can be read: a parameter that is never written,
  /// or a local whose declaration gives it its value and that nothing writes afterwards.
  /// </summary>
  /// <param name="local">The variable.</param>
  /// <returns><see langword="true"/> when every read sees the value it started with.</returns>
  public bool IsStable(IrLocal local)
    => this._writes.GetValueOrDefault(local) == (this._parameters.Contains(local) ? 0 : 1) && (this._parameters.Contains(local) || this._initializers.ContainsKey(local));

  /// <summary>
  /// What a stable local holds, as an expression that may stand for every read of it: its
  /// initializer, or the value a usable fact gives it (<see cref="Facts"/>), when that has no effect, cannot
  /// trap and reads only stable variables. A parameter has no definition but what a fact gives it.
  /// </summary>
  /// <param name="local">The variable.</param>
  /// <returns>The expression, or <see langword="null"/>.</returns>
  public IrExpr? Definition(IrLocal local)
    => this.IsStable(local) && (this._initializers.GetValueOrDefault(local) ?? this.Fact(local)) is { } value && IrShape.IsTrapFree(value)
      && IrShape.Locals(value).All(this.IsStable) ? value : null;

  /// <summary>The facts about the values of variables that a frontend, a recovery or the user supplied (#1998).</summary>
  public IReadOnlyList<IrValueFact> Facts { get; init; } = [];

  /// <summary>The sources of assumed facts the run authorises; an assumed fact from any other source drives no rewrite.</summary>
  public IReadOnlySet<string> Authorised { get; init; } = new HashSet<string>(StringComparer.Ordinal);

  /// <summary>The value a usable fact gives a variable: a proven one, or an assumed one whose source is authorised; never a hypothesised one.</summary>
  private IrExpr? Fact(IrLocal local) => this.Facts.FirstOrDefault(fact => fact.Local == local && fact.Enables(this.Authorised))?.Value;

  /// <summary>Enters a block that a statement holds; the pipeline calls this as it descends.</summary>
  /// <param name="frame">The enclosing statements and the position of the statement that holds the block.</param>
  public void Enter(RuleFrame frame) => this._frames.Add(frame);

  /// <summary>Leaves the innermost block entered.</summary>
  public void Leave() => this._frames.RemoveAt(this._frames.Count - 1);

  /// <summary>
  /// Whether no statement can read a variable once the statements of the current block from a
  /// position on have run - so that what it holds afterwards does not matter. Conservative: any
  /// mention later on, or an enclosing loop, makes it live.
  /// </summary>
  /// <param name="local">The variable.</param>
  /// <param name="statements">The statements of the current block.</param>
  /// <param name="from">The position of the first statement that runs afterwards.</param>
  /// <returns><see langword="true"/> when the value is dead.</returns>
  public bool IsDeadAfter(IrLocal local, IReadOnlyList<IrStmt> statements, int from) {
    for (var level = this._frames.Count; ; --level) {
      if (statements.Skip(from).Any(statement => IrStatements.Mentions(statement, local)))
        return false;

      if (statements.Take(from).Any(statement => statement is IrDeclare declare && declare.Local == local))
        return true;

      if (level == 0)
        return true;

      var frame = this._frames[level - 1];
      // A loop runs its statements again; a catch clause or a finally block may read what a try's body wrote before it threw,
      // and a resource scope is a try.
      if (frame.Owner is IrWhile or IrDoWhile or IrFor or IrTry or IrUsing or IrForEachCollection or IrForEachSequence)
        return false;

      statements = frame.Statements;
      from = frame.Index + 1;
    }
  }

}
