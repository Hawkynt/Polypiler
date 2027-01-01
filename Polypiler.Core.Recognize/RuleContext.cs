using System;
using System.Collections.Concurrent;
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

  private const string ProbeName = "probe";

  /// <summary>A target that has said nothing: every question of cost is answered no, and every operation is native.</summary>
  public static RuleTarget Neutral { get; } = new(false);

  /// <summary>Whether a wrapping 32-bit product and a comparison are cheaper than a remainder by a constant, which the optimization O0627 asks.</summary>
  public bool DivisibilityByProduct { get; init; }

  /// <summary>Whether one unsigned comparison of a difference is cheaper than two comparisons and what joins them, which the optimization O0633 asks.</summary>
  public bool RangeByOneComparison { get; init; }

  /// <summary>Where a truth value used as a number is cheaper than a choice between two, which the optimization O0632 asks; <see langword="null"/> means nowhere.</summary>
  public TruthValueForm? TruthValues { get; init; }

  /// <summary>
  /// The widest signed division without a remainder a shift and a wrapping product are cheaper for, which the optimization
  /// O0628 asks; 0 for none.
  /// </summary>
  public int ExactDivisionBits { get; init; }

  /// <summary>
  /// The widest integer a comparison and a choice are cheaper for than a remainder by a number that is no power of two, which
  /// the optimization O0625 asks; 0 for none.
  /// </summary>
  public int WrapByComparisonBits { get; init; }

  /// <summary>
  /// The widest integer a comparison is cheaper for than the conversion to a floating-point number, the operations on it and
  /// their comparison, which the optimization O0613 asks; 0 for none.
  /// </summary>
  public int FloatThresholdBits { get; init; }

  /// <summary>
  /// Whether the target has the exact math functions in single precision, as cheap as those in double precision without the two
  /// conversions around them, which the optimization O0615 asks.
  /// </summary>
  public bool NarrowMathCalls { get; init; }

  /// <summary>
  /// Whether the target has a native form of an operation, asked with the operation whose operands are
  /// parameters or constants; <see langword="null"/> means every operation is native.
  /// </summary>
  public Func<IrExpr, bool>? Native { get; init; }

  /// <summary>
  /// Whether an element of a constant table is cheaper than a switch that only chooses a constant, which the
  /// optimization O0630 asks; not where the compiler of the target makes that table itself.
  /// </summary>
  public bool ValueTables { get; init; }

  /// <summary>Whether one loop over the elements of a nest is cheaper than the nest, which the optimization O0623 asks.</summary>
  public bool FlatLoopNests { get; init; }

  /// <summary>
  /// Whether a list is made with the room its elements will need where <see cref="IrCollectionOp.ListNew"/> has an operand, which the
  /// optimization O0648 asks; not where the backend makes the room itself or its lists have none to give.
  /// </summary>
  public bool ListCapacities { get; init; }

  /// <summary>Whether a loop over blocks of passes with one remainder behind each is cheaper than a remainder in every pass, which the optimization O0624 asks.</summary>
  public bool DelayedReductions { get; init; }

  /// <summary>
  /// The target whose capability set is what the backend's legalization leaves as it is and its check
  /// accepts: an operation is native when legalizing a function that only computes it keeps that function
  /// unchanged and the check accepts the result, and missing when legalizing replaces it, by a library
  /// helper or by a sequence of other operations, or when the check refuses what legalization left. A
  /// check that refuses even the same function without the operation - a module that lacks an entry
  /// point, say - decides nothing, and neither does a legalization or a check that cannot take the
  /// function on its own: the operation counts as native. Each answer is asked once.
  /// <para>
  /// The translation asks the capability query of <c>Polypiler.Core.Legalize</c> instead (ADR 0302, #2200),
  /// which this layer cannot reference; its Native answers are these, and this probe is what the query is
  /// compared with until the gate goes (#2196).
  /// </para>
  /// </summary>
  /// <param name="lower">The backend's legalization for the chosen profile.</param>
  /// <param name="accepts">The backend's check for the chosen profile, whether it can emit a legalized module; absent accepts every module.</param>
  /// <returns>The target with its capability set.</returns>
  public RuleTarget Legalized(Func<IrModule, IrModule> lower, Func<IrModule, bool>? accepts = null) {
    ArgumentNullException.ThrowIfNull(lower);
    var answers = new ConcurrentDictionary<string, bool>();
    return this with { Native = operation => answers.GetOrAdd(Signature(operation), _ => Survives(operation, lower, accepts ?? (_ => true))) };
  }

  /// <summary>Whether the target has a native form of an intrinsic of the operands and the result given.</summary>
  /// <param name="operation">The intrinsic.</param>
  /// <returns><see langword="true"/> when it has.</returns>
  public bool Has(IrIntrinsic operation) => this.Asks(operation);

  /// <summary>Whether the target has a native form of a binary operator on operands of a type.</summary>
  /// <param name="op">The operator.</param>
  /// <param name="type">The type of both operands.</param>
  /// <returns><see langword="true"/> when it has.</returns>
  public bool Has(IrBinaryOp op, IrType type) => this.Asks(new IrBinary(op, new IrLocalRef(new("p0", type)), new IrLocalRef(new("p1", type))));

  /// <summary>Whether the target has a native form of an intrinsic or binary operation; any other expression is native.</summary>
  /// <param name="operation">The operation, its operands as the rule produced them.</param>
  /// <returns><see langword="true"/> when it has.</returns>
  public bool Has(IrExpr operation) => operation switch {
    IrIntrinsic or IrBinary => this.Asks(operation),
    _ => true
  };

  /// <summary>Names an intrinsic or binary operation by its operator and its result type, as a refusal reports it.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The name, or <see langword="null"/> for any other expression.</returns>
  public static string? Describe(IrExpr operation) => operation switch {
    IrIntrinsic intrinsic => $"{intrinsic.Op} of {intrinsic.Type}",
    IrBinary binary => $"{binary.Op} of {binary.Left.Type}",
    _ => null
  };

  private bool Asks(IrExpr operation) => this.Native is not { } native || native(Probe(operation));

  /// <summary>The operation with each operand that is not a constant replaced by a parameter of its type.</summary>
  private static IrExpr Probe(IrExpr operation) {
    var operands = IrShape.Operands(operation);
    var probes = operands.Select((operand, index) => operand is IrConst ? operand : new IrLocalRef(new($"p{index}", operand.Type))).ToList();
    return IrShape.With(operation, probes);
  }

  private static string Signature(IrExpr operation)
    => $"{Describe(operation)}({string.Join(", ", IrShape.Operands(operation).Select(operand => operand is IrConst constant ? $"{constant.Type} {constant.Value}" : operand.Type.ToString()))})";

  private static bool Survives(IrExpr operation, Func<IrModule, IrModule> lower, Func<IrModule, bool> accepts) {
    var parameters = IrShape.Operands(operation).OfType<IrLocalRef>().Select(reference => reference.Local).ToList();
    // An operation of no value, such as a store, is a statement of its own.
    IrStmt statement = operation.Type == IrType.Void ? new IrExprStmt(operation) : new IrReturn(operation);
    var probe = new IrFunction(ProbeName, true, operation.Type, parameters, [], new IrBlock([statement]));
    // The same parameters and nothing done with them: what the check says of the module around the operation.
    var empty = new IrModule(ProbeName, [new IrFunction(ProbeName, true, IrType.Void, parameters, [], new IrBlock([]))]);
    try {
      var lowered = lower(new IrModule(ProbeName, [probe]));
      var kept = lowered.Functions.FirstOrDefault(function => function.Name == ProbeName) is { Body.Statements: [var single] }
        && single switch {
          IrExprStmt { Expression: var value } => IrShape.Same(value, operation),
          IrReturn { Value: { } value } => IrShape.Same(value, operation),
          _ => false
        };
      return kept && (accepts(lowered) || !accepts(empty));
    } catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException) {
      return true;
    }
  }

}

/// <summary>How a target uses a truth value as a number (O0632).</summary>
/// <param name="WidestBits">The widest integer it is converted to for less than a branch.</param>
/// <param name="Scaled">
/// Whether a shift or a negation of it is cheaper than a branch too, in every sum and every operation on bits; else it is only
/// added to a variable that keeps the sum, <c>n += c</c>, and any other choice stays as it is easier to read.
/// </param>
/// <param name="OnlyInLoops">Whether a choice outside every loop stays: a branch that runs once costs nothing and is easier to read.</param>
public sealed record TruthValueForm(int WidestBits, bool Scaled, bool OnlyInLoops = false);

/// <summary>A block around the statements a rule is asked about.</summary>
/// <param name="Statements">The statements of the enclosing block.</param>
/// <param name="Index">The position of the statement that holds the inner block.</param>
public sealed record RuleFrame(IReadOnlyList<IrStmt> Statements, int Index) {

  /// <summary>The statement that holds the inner block.</summary>
  public IrStmt Owner => this.Statements[this.Index];

  /// <summary>
  /// Which block of <see cref="Owner"/> the rule is asked about, as a position in <see cref="IrStatements.Blocks"/>
  /// order (for an <c>if</c>: 0 the then-arm, 1 the else-arm); -1 while it is asked about the owner's own
  /// expressions, or when the host does not say.
  /// </summary>
  public int Block { get; init; } = -1;

  /// <summary>The check that holds inside the block: for the arm of an <c>if</c>, its condition and which arm; none otherwise.</summary>
  public IrGuard? Guard => this.Owner is IrIf conditional && this.Block is 0 or 1 ? new IrGuard(conditional.Condition, this.Block == 0) : null;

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
  private string? _rule;
  private Func<IRuleFacts?>? _flow;
  private readonly SortedSet<string> _facts = new(StringComparer.Ordinal);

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
    // The statements in the body of a block value write their variables as well (#2019).
    foreach (var statement in IrStatements.Executed(function.Body)) {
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

  /// <summary>
  /// Whether a rewrite would produce an operation the target has no native form of: an intrinsic or a
  /// binary operation of the replacement whose operator and type the replaced code did not hold already.
  /// A refusal is reported with the reason <c>target-capability</c>, and the uncommitted proof report of
  /// the attempt is dropped.
  /// </summary>
  /// <param name="id">The rule.</param>
  /// <param name="before">The expressions the rewrite replaces.</param>
  /// <param name="after">The expressions that replace them.</param>
  /// <returns><see langword="true"/> when the rewrite must not apply.</returns>
  public bool Lacks(string id, IEnumerable<IrExpr> before, IEnumerable<IrExpr> after) {
    if (this.Target.Native is null)
      return false;

    var held = before.SelectMany(IrShape.Nodes).Select(RuleTarget.Describe).OfType<string>().ToHashSet();
    var missing = after.SelectMany(IrShape.Nodes).FirstOrDefault(node => RuleTarget.Describe(node) is { } name && !held.Contains(name) && !this.Target.Has(node));
    if (missing is null)
      return false;

    this._proofNote = null;
    this._proof = null;
    var detail = $"the target has no native {RuleTarget.Describe(missing)} ('{this.Function.Name}')";
    this.Note?.Invoke($"{id} not applied: target-capability: {detail}");
    this.Remark?.Invoke(new(id, this.Site, RefusalReason.TargetCapability, detail));
    return true;
  }

  /// <summary>What the flow of the function says of the values at the place of the attempt; <see langword="null"/> where no host answers.</summary>
  public IRuleFacts? Flow => this._flow?.Invoke();

  /// <summary>Starts a rule attempt, discarding any uncommitted proof report from the previous attempt.</summary>
  /// <param name="position">The path of the statement the attempt is at, computed only when a remark needs it; none outside a pipeline.</param>
  /// <param name="rule">The rule attempting, named in the refusal of a fact it may not use here; none outside a pipeline.</param>
  /// <param name="flow">What the flow of the function says at that statement, asked only by a rule that needs it; none outside a pipeline.</param>
  public void BeginAttempt(Func<string>? position = null, string? rule = null, Func<IRuleFacts?>? flow = null) {
    this._flow = flow;
    this._proofNote = null;
    this._proof = null;
    this._proven = null;
    this._position = position;
    this._rule = rule;
    this._facts.Clear();
  }

  /// <summary>Reports the proof of a replacement only after the host has committed that replacement.</summary>
  /// <remarks>A fact other than a proven one that the replacement relied on is named after what was shown: <c>[fact: k=8 guarded:3]</c> (ADR 0200 §4).</remarks>
  /// <returns>The proof of the replacement and what it showed, or two <see langword="null"/>s for one that needed neither a proof nor a fact.</returns>
  public (string? Proof, string? Detail) ReportApplication() {
    var facts = this._facts.Count == 0 ? null : $"[fact: {string.Join(", ", this._facts)}]";
    if (this._proofNote is { } note)
      this.Note?.Invoke(facts is null ? note : $"{note} {facts}");

    var report = (this._proof, this._proven is { } proven && facts is not null ? $"{proven} {facts}" : this._proven ?? facts);
    this._proofNote = null;
    this._proof = null;
    this._proven = null;
    this._facts.Clear();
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

  /// <summary>The checks that hold where the rule is asked: the arms of the enclosing <c>if</c>s, the outermost first.</summary>
  public IReadOnlyList<IrGuard> Guards => [.. this._frames.Select(frame => frame.Guard).OfType<IrGuard>()];

  /// <summary>
  /// The value a usable fact gives a variable here (ADR 0200 §3): the strongest that enables a rewrite at this point
  /// - a proven one, then a guarded one in its scope, then an assumed one whose source is authorised; never an
  /// observed or a hypothesised one. A fact passed over because of its scope or its status is reported as a
  /// refusal of the rule asking, with the reason <see cref="RefusalReason.Proof"/>.
  /// </summary>
  private IrExpr? Fact(IrLocal local) {
    var guards = this.Guards;
    IrValueFact? best = null;
    foreach (var fact in this.Facts.Where(fact => fact.Local == local))
      if (fact.Enables(this.Authorised, guards, IrShape.Comparer)) {
        if (best is null || Rank(fact.Status) < Rank(best.Status))
          best = fact;
      } else if (Unused(fact) is { } detail) {
        this.Refuse(this._rule ?? "fact", RefusalReason.Proof, detail);
      }

    if (best is not null && best.Status != FactStatus.Proven)
      this._facts.Add(best.Describe());

    return best?.Value;
  }

  /// <summary>The order of ADR 0200 §3 for statuses that may drive a rewrite: proven, then guarded, then assumed.</summary>
  private static int Rank(FactStatus status) => status switch {
    FactStatus.Proven => 0,
    FactStatus.Guarded => 1,
    _ => 2
  };

  /// <summary>Why a fact that exists does not drive a rewrite here, when that is not the run's choice: out of its scope, or only observed.</summary>
  private static string? Unused(IrValueFact fact) => fact.Status switch {
    FactStatus.Guarded when fact.Scope.Site is null => $"fact '{fact.Local.Name}' is guarded and names no site of its check",
    FactStatus.Guarded => $"fact '{fact.Local.Name}' is guarded at '{fact.Scope.Site}' and not in scope here",
    FactStatus.Observed => $"fact '{fact.Local.Name}' is Observed ({fact.Source}) and drives no rewrite",
    _ => null
  };

  /// <summary>Enters a block that a statement holds; the pipeline calls this as it descends.</summary>
  /// <param name="frame">The enclosing statements and the position of the statement that holds the block.</param>
  public void Enter(RuleFrame frame) => this._frames.Add(frame);

  /// <summary>Says which block of the innermost entered statement the pipeline descends into next (<see cref="RuleFrame.Block"/>).</summary>
  /// <param name="block">The position of the block in <see cref="IrStatements.Blocks"/> order.</param>
  public void Descend(int block) => this._frames[^1] = this._frames[^1] with { Block = block };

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
