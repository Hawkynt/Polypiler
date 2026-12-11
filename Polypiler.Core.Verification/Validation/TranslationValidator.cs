using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Core.Verification.Proofs.Obligations;

namespace Polypiler.Core.Verification.Validation;

/// <summary>
/// Translation validation of the optimizer's rewrites (#2240, method after Lopes et al., Alive2, PLDI 2021): the
/// function before and after a rule or a pass is walked in step, and every changed expression of a pure,
/// loop-free region is encoded on both sides with the encoding of <see cref="SmtRecognitionProver"/> and checked
/// by the solver under <see cref="ProofBudget.SolverWork"/>. The value a variable got earlier in the region is
/// put in for it, so that a propagated constant is checked against its definition; the conditions of the
/// branches the region lies in are preconditions. What the walk cannot follow - loops, memory, a statement
/// added or removed - is a fresh input on both sides, and every change it touches is recorded as
/// <see cref="RewriteEvidence.Tested"/>, never as a failure.
/// </summary>
/// <remarks>
/// A counterexample is a defect of the rule (<c>PLY0309</c>) only where it is one the program can meet: every
/// input of the obligation is a parameter as the function received it, every condition of the path was encoded,
/// and no assumed fact drove the change. A counterexample over a fresh input may lie outside what the program can
/// reach - a loop counter that never goes negative - and is recorded as tested.
/// </remarks>
/// <param name="solver">The solver; <see langword="null"/> selects the pinned Z3 binding.</param>
public sealed class TranslationValidator(ISmtSolver? solver = null) : IRewriteValidator {

  /// <summary>The detail of a verdict whose solver could not be loaded.</summary>
  public const string Unavailable = "proof unavailable";

  /// <summary>The detail of a change the encoding does not reach.</summary>
  public const string OutsideEncoding = "outside the encoding";

  /// <summary>The detail of a change whose statements were added, removed or reshaped.</summary>
  public const string Reshaped = "statements added, removed or reshaped";

  /// <summary>The detail of a change that reads a value the two sides may hold differently.</summary>
  public const string Diverged = "reads a value an unproved change wrote";

  /// <summary>The detail of a counterexample the program may not reach.</summary>
  public const string Abstracted = "refuted only over an abstracted input";

  private static readonly RuleContext NoDefinitions = new(new IrFunction("validation", false, IrType.I32, [], [], new IrBlock([])), RuleTarget.Neutral);

  /// <summary>The solver, or <see langword="null"/> for the pinned Z3 binding.</summary>
  private ISmtSolver? Solver { get; } = solver;

  /// <summary>What the solver may spend on one region; running out of it records the region as tested.</summary>
  public ProofBudget Budget { get; init; } = ProofBudget.Default;

  /// <inheritdoc/>
  /// <exception cref="TranslationValidationException">A change is shown wrong for an input the function can be called with (<c>PLY0309</c>).</exception>
  public IReadOnlyList<RewriteValidation> Validate(string rule, IrFunction before, IrFunction after, bool assumed) {
    ArgumentException.ThrowIfNullOrWhiteSpace(rule);
    ArgumentNullException.ThrowIfNull(before);
    ArgumentNullException.ThrowIfNull(after);
    if (ReferenceEquals(before.Body, after.Body))
      return [];

    var walk = new Walk(this, rule, before, assumed);
    walk.Block(before.Body, after.Body, "", Scope.Entry);
    return walk.Results;
  }

  /// <summary>The conditions known where a region lies, and whether a counterexample there is one the program meets.</summary>
  private sealed record Scope(IReadOnlyList<IrExpr> Conditions, bool Reachable) {

    public static Scope Entry { get; } = new([], true);

    public Scope With(IrExpr? condition) => condition is null ? this with { Reachable = false } : this with { Conditions = [.. this.Conditions, condition] };

  }

  /// <summary>The two sides of a function, walked in step.</summary>
  private sealed class Walk(TranslationValidator owner, string rule, IrFunction function, bool assumed) {

    private readonly HashSet<IrLocal> _parameters = [.. function.Parameters];
    private readonly HashSet<IrLocal> _fresh = [];
    private readonly HashSet<IrLocal> _diverged = [];
    private readonly HashSet<IrLocal> _unequal = [];
    private Dictionary<IrLocal, IrExpr> _before = [];
    private Dictionary<IrLocal, IrExpr> _after = [];
    private bool _memoryDiverged;

    public List<RewriteValidation> Results { get; } = [];

    public void Block(IrBlock before, IrBlock after, string path, Scope scope) {
      if (before.Statements.Count != after.Statements.Count) {
        this.Reshape(before.Statements, after.Statements, path);
        return;
      }

      for (var index = 0; index < before.Statements.Count; ++index)
        this.Statement(before.Statements[index], after.Statements[index], Path(path, index), scope);
    }

    private void Statement(IrStmt before, IrStmt after, string path, Scope scope) {
      var expressions = IrTree.Expressions(before);
      var blocks = IrTree.Blocks(before);
      if (!Aligned(before, after)) {
        this.Reshape([before], [after], path);
        return;
      }

      var failures = this.Unproved;
      var loop = before is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence;
      // A loop is entered with every variable it writes fresh on both sides: the walk does not follow its iterations.
      if (loop)
        this.Forget(IrStatements.Writes(before).Concat(IrStatements.Writes(after)), false);

      var afterExpressions = IrTree.Expressions(after);
      IrExpr? condition = null;
      for (var index = 0; index < expressions.Count; ++index) {
        var (left, right) = (this.Value(expressions[index], this._before), this.Value(afterExpressions[index], this._after));
        if (index == 0 && before is IrIf && IrShape.Same(left, right))
          condition = left;
        // An expression the change left as it was is no rewrite, whatever the variables it reads hold on each side.
        if (!IrShape.Same(expressions[index], afterExpressions[index]))
          this.Compare(left, right, $"statement {path} expression {index + 1}", scope, false);
      }

      if (blocks.Count > 0) {
        var afterBlocks = IrTree.Blocks(after);
        for (var index = 0; index < blocks.Count; ++index) {
          var saved = (new Dictionary<IrLocal, IrExpr>(this._before), new Dictionary<IrLocal, IrExpr>(this._after));
          var inner = before is IrIf ? scope.With(Branch(condition, index)) : scope;
          this.Block(blocks[index], afterBlocks[index], $"{path}.{index + 1}", loop ? inner with { Reachable = false } : inner);
          (this._before, this._after) = saved;
        }

        if (this.Unproved > failures)
          this._memoryDiverged = true;
        this.Forget(IrStatements.Writes(before).Concat(IrStatements.Writes(after)), this.Unproved > failures);
        return;
      }

      this.Bind(before, after, this.Unproved > failures);
    }

    /// <summary>
    /// Whether two statements are the same but for their expressions and blocks: the same kind, the same variables,
    /// labels and clauses. A switch and a try hold lists of their own, which are compared by their elements.
    /// </summary>
    private static bool Aligned(IrStmt before, IrStmt after) {
      var (expressions, blocks) = (IrTree.Expressions(before), IrTree.Blocks(before));
      if (before.GetType() != after.GetType() || IrTree.Expressions(after).Count != expressions.Count || IrTree.Blocks(after).Count != blocks.Count)
        return false;

      return (before, after) switch {
        (IrBlock, _) => true,
        (IrSwitch left, IrSwitch right) => left.Sections.Zip(right.Sections).All(pair => pair.First.IsDefault == pair.Second.IsDefault && pair.First.Labels.SequenceEqual(pair.Second.Labels)),
        (IrTry left, IrTry right) => (left.Finally is null) == (right.Finally is null)
          && left.Catches.Zip(right.Catches).All(pair => Equals(pair.First with { Filter = null, Body = Empty }, pair.Second with { Filter = null, Body = Empty })),
        _ => Equals(IrTree.With(after, expressions, blocks), before)
      };
    }

    private static readonly IrBlock Empty = new([]);

    /// <summary>The condition of the branch of an if: its condition for the first block, its negation for the second.</summary>
    private static IrExpr? Branch(IrExpr? condition, int index)
      => condition is null ? null : index == 0 ? condition : new IrUnary(IrUnaryOp.LogicalNot, condition);

    /// <summary>What a simple statement leaves in its variables, on each side.</summary>
    private void Bind(IrStmt before, IrStmt after, bool failed) {
      var target = before switch {
        IrDeclare declare => declare.Local,
        IrAssign assign => assign.Local,
        _ => null
      };
      var writes = IrStatements.Writes(before).Concat(IrStatements.Writes(after)).Where(local => local != target).ToList();
      var (left, right) = (Assigned(before), Assigned(after));
      // A change that was not proved may have written memory differently, unless all it computes is a value.
      if (failed && !(left is not null && right is not null && IsValue(left) && IsValue(right)))
        this._memoryDiverged = true;

      this.Forget(writes, failed);
      if (target is null)
        return;

      if (left is not null)
        left = this.Value(left, this._before);
      if (right is not null)
        right = this.Value(right, this._after);
      if (target.IsReference || left is null || right is null || !IsValue(left) || !IsValue(right)) {
        var same = left is not null && right is not null && IrShape.Same(left, right) && !this._memoryDiverged;
        this._unequal.Remove(target);
        this.Forget([target], failed || !same);
        return;
      }

      // The two sides keep what each computes, so that a later use is checked against exactly that.
      this._before[target] = left;
      this._after[target] = right;
      if (failed && !IrShape.Same(left, right))
        this._unequal.Add(target);
      else
        this._unequal.Remove(target);
    }

    private static IrExpr? Assigned(IrStmt statement) => statement switch {
      IrDeclare declare => declare.Initializer,
      IrAssign assign => assign.Value,
      _ => null
    };

    /// <summary>The changes that were not proved so far; a compound statement compares the count before and after it.</summary>
    private int Unproved => this.Results.Count(result => result.Evidence != RewriteEvidence.Proved);

    /// <summary>A block whose statements do not line up: the change is recorded as tested, and what either side writes in it is fresh and diverged.</summary>
    private void Reshape(IReadOnlyList<IrStmt> before, IReadOnlyList<IrStmt> after, string path) {
      this.Results.Add(new(rule, function.Name, path.Length == 0 ? "body" : $"statement {path}", RewriteEvidence.Tested, Reshaped));
      this.Forget(before.Concat(after).SelectMany(IrStatements.Writes), true);
      this._memoryDiverged = true;
    }

    /// <summary>Makes variables fresh inputs, the same on both sides; diverged when the two sides may hold them differently.</summary>
    private void Forget(IEnumerable<IrLocal> locals, bool diverged) {
      foreach (var local in locals.Distinct()) {
        // Values the two sides hold differently, or that read a diverged input, are not the same fresh input.
        var differs = diverged || this._unequal.Remove(local) || this.ReadsDiverged(this._before.GetValueOrDefault(local)) || this.ReadsDiverged(this._after.GetValueOrDefault(local));
        var fresh = new IrLocal($"{local.Name}@{this._fresh.Count.ToString(CultureInfo.InvariantCulture)}", local.Type);
        this._fresh.Add(fresh);
        this._before[local] = this._after[local] = new IrLocalRef(fresh);
        if (differs)
          this._diverged.Add(fresh);
      }
    }

    private bool ReadsDiverged(IrExpr? value) => value is not null && IrShape.Nodes(value).OfType<IrLocalRef>().Any(reference => this._diverged.Contains(reference.Local));

    /// <summary>An expression with the value each variable holds at this point put in for it.</summary>
    private IrExpr Value(IrExpr expression, Dictionary<IrLocal, IrExpr> values)
      => IrShape.Map(expression, node => node is IrLocalRef reference && values.TryGetValue(reference.Local, out var value) ? value : null);

    /// <summary>
    /// Whether an expression is a value the walk may carry to a later use: built only of what the encoding models,
    /// reading no memory but constant tables and no variable through a reference.
    /// </summary>
    private static bool IsValue(IrExpr expression) => IrShape.Nodes(expression).All(node => node switch {
      IrConst or IrConvert or IrUnary or IrBinary or IrConditional => true,
      IrLocalRef reference => !reference.Local.IsReference,
      IrArrayLoad load => IrShape.IsTableRead(load),
      IrConstRef => true,
      IrIntrinsic { Type.IsArray: false } => true,
      _ => false
    }) && IrShape.IsSideEffectFree(expression) && IrShape.IsTrapFree(expression);

    /// <summary>Checks one changed expression; one outside the encoding is followed into its operands where its node is unchanged.</summary>
    private void Compare(IrExpr before, IrExpr after, string region, Scope scope, bool descended) {
      if (IrShape.Same(before, after))
        return;

      if (this.ReadsDiverged(before) || this.ReadsDiverged(after) || (this._memoryDiverged && !(IsValue(before) && IsValue(after)))) {
        this.Record(region, RewriteEvidence.Tested, Diverged);
        return;
      }

      var (obligation, atoms, dropped) = IrShape.IsSideEffectFree(before) && IrShape.IsSideEffectFree(after)
        ? SmtRecognitionProver.CreateObligation(rule, before, after, scope.Conditions, NoDefinitions) : (null, [], 0);
      if (obligation is null) {
        var operands = IrShape.Operands(before);
        var others = IrShape.Operands(after);
        if (before.GetType() == after.GetType() && operands.Count == others.Count && operands.Count > 0 && Equals(IrShape.With(after, operands), before)) {
          for (var index = 0; index < operands.Count; ++index)
            this.Compare(operands[index], others[index], $"{region}.{index + 1}", scope, true);
          return;
        }

        this.Record(region, RewriteEvidence.Tested, OutsideEncoding);
        return;
      }

      ProofResult result;
      try {
        result = new SmtBitvectorProver([Math.Max(1, before.Type.Bits)], owner.Solver).Prove(obligation, owner.Budget);
      } catch (ProverUnavailableException) {
        this.Record(region, RewriteEvidence.Tested, Unavailable);
        return;
      }

      switch (result) {
        case ProofResult.Proved:
          this.Record(region, RewriteEvidence.Proved, SmtBitvectorProver.ProofClass);
          return;
        case ProofResult.Refuted refuted when scope.Reachable && dropped == 0 && !assumed && !descended && atoms.All(this.IsInput):
          throw new TranslationValidationException(Diagnostic.Create(TranslationValidationException.NotEquivalent, null, rule, function.Name,
            Counterexample(obligation, atoms, refuted, before.Type)));
        case ProofResult.Refuted:
          this.Record(region, RewriteEvidence.Tested, Abstracted);
          return;
        case ProofResult.Inconclusive inconclusive:
          this.Record(region, RewriteEvidence.Tested, inconclusive.Reason);
          return;
        case ProofResult.Unsupported unsupported:
          this.Record(region, RewriteEvidence.Tested, $"{OutsideEncoding}: {unsupported.Operation}");
          return;
        default:
          this.Record(region, RewriteEvidence.Tested, OutsideEncoding);
          return;
      }
    }

    /// <summary>Whether an input of an obligation is a parameter as the function received it.</summary>
    private bool IsInput(IrExpr atom) => atom is IrLocalRef reference && this._parameters.Contains(reference.Local) && !reference.Local.IsReference;

    private void Record(string region, RewriteEvidence evidence, string detail) => this.Results.Add(new(rule, function.Name, region, evidence, detail));

    private static string Path(string path, int index) => path.Length == 0 ? (index + 1).ToString(CultureInfo.InvariantCulture) : $"{path}.{(index + 1).ToString(CultureInfo.InvariantCulture)}";

  }

  /// <summary>
  /// The counterexample as the message names it: each input by its variable and its value, the smallest found - the
  /// solver's model is moved, one input at a time, to the first of 0, 1, -1, 2, -2, ... 16, -16 that still refutes.
  /// </summary>
  private static string Counterexample(ProofObligation obligation, IReadOnlyList<IrExpr> atoms, ProofResult.Refuted refuted, IrType result) {
    var program = SmtEncoder.Parse(obligation, Math.Max(1, refuted.Width));
    var lowered = IrObligation.Lower(program);
    var values = program.Inputs.Select(input => refuted.Inputs.GetValueOrDefault(input.Name) & input.Type.Mask).ToArray();
    for (var index = 0; index < values.Length; ++index) {
      var mask = program.Inputs[index].Type.Mask;
      foreach (var candidate in Enumerable.Range(0, 17).SelectMany(step => step == 0 ? new[] { 0UL } : [(ulong)step & mask, unchecked((ulong)-step) & mask])) {
        var trial = (ulong[])values.Clone();
        trial[index] = candidate;
        if (Refutes(lowered, trial)) {
          values = trial;
          break;
        }
      }
    }

    var arguments = lowered.Arguments(values);
    var before = lowered.Evaluate(IrObligation.BeforeFunction, arguments);
    var after = lowered.Evaluate(IrObligation.AfterFunction, arguments);
    var inputs = string.Join(", ", atoms.Select((atom, index) => $"{Name(atom)} = {Format(values[index], atom.Type)}"));
    return $"{inputs} (before {Format(before.Value, result)}, after {(after.IsValid ? Format(after.Value, result) : after.Fault)})";
  }

  private static bool Refutes(IrObligation lowered, ulong[] values) {
    var arguments = lowered.Arguments(values);
    var holds = Enumerable.Range(0, lowered.PreconditionCount).Select(index => lowered.Evaluate(IrObligation.PreconditionFunction(index), arguments)).All(value => value.IsValid && value.Value != 0);
    var before = lowered.Evaluate(IrObligation.BeforeFunction, arguments);
    var after = lowered.Evaluate(IrObligation.AfterFunction, arguments);
    return holds && before.IsValid && (!after.IsValid || after.Value != before.Value);
  }

  private static string Name(IrExpr atom) => atom is IrLocalRef reference ? reference.Local.Name : atom.GetType().Name;

  /// <summary>A bit pattern as a value of a type: signed when the type is, a truth value as one.</summary>
  private static string Format(ulong bits, IrType type) {
    if (type.Representation == IrType.Bool)
      return bits != 0 ? "true" : "false";

    var width = Math.Clamp(type.Bits, 1, 64);
    if (!type.IsSigned || width == 64)
      return type.IsSigned ? unchecked((long)bits).ToString(CultureInfo.InvariantCulture) : bits.ToString(CultureInfo.InvariantCulture);

    var shift = 64 - width;
    return (unchecked((long)(bits << shift)) >> shift).ToString(CultureInfo.InvariantCulture);
  }

}
