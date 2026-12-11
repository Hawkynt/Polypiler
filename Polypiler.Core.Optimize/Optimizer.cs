using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize;

/// <summary>One rule application: which rule, where.</summary>
/// <param name="Id">The optimization number of the rule.</param>
/// <param name="Name">What the rule does.</param>
/// <param name="Function">The function it applied in, or the global removed by a module sweep.</param>
/// <param name="Position">
/// The statement it applied to, as the path of 1-based statement positions from the body of the
/// function inwards - <c>3.1</c> is the first statement in a block of the third statement. The
/// prototype IR carries no source lines, so this is the position the IR has. Module sweeps use
/// <c>module</c> for functions and <c>module global</c> for globals.
/// </param>
public sealed record RuleApplication(string Id, string Name, string Function, string Position) {

  /// <summary>The application as <c>--explain-opt</c> prints it.</summary>
  public override string ToString() => $"{this.Id} {this.Name}: '{this.Function}' statement {this.Position}";

}

/// <summary>What the optimizer made of a module.</summary>
/// <param name="Module">The optimized module.</param>
/// <param name="Applications">Every rule application, in the order they happened.</param>
public sealed record OptimizationResult(IrModule Module, IReadOnlyList<RuleApplication> Applications) {

  /// <summary>Explanations of applications and refusals, each once, as <c>--explain-opt</c> prints them.</summary>
  public IReadOnlyList<string> Notes { get; init; } = [];

  /// <summary>What a pass says that is no rewrite, such as the class of a function of a scope, as <c>--explain-opt</c> prints it.</summary>
  public IReadOnlyList<string> Information { get; init; } = [];

  /// <summary>The structured remarks (#1998): every application with its proof and every refusal with its reason code, each once, in the order they happened.</summary>
  public IReadOnlyList<RewriteRemark> Remarks { get; init; } = [];

  /// <summary>Where a stage ended before its fixed point (#157), in the order it happened.</summary>
  public IReadOnlyList<OptimizationStop> Stops { get; init; } = [];

  /// <summary>With <see cref="OptimizerOptions.ValidateRewrites"/>: the verdict on every changed region, in the order the changes happened (#2240).</summary>
  public IReadOnlyList<RewriteValidation> Validations { get; init; } = [];

}

/// <summary>
/// The pass pipeline between the frontend and the backend: the rules of a table, in table order, run
/// over every function until a pass changes nothing or the pass limit is reached. In one pass every
/// statement and every expression is offered to the rules once: a block's statements first, from the
/// first on, then - inside each statement - every expression before its operands, so that the
/// largest idiom is taken whole. What a rule replaced is looked at again only in the next pass.
/// </summary>
public static class Optimizer {

  /// <summary>
  /// Raised when the check of a rule fails with an exception: the rule is refused with <see cref="RefusalReason.Error"/>
  /// and the pipeline goes on, but the failure is an internal error that a host reports and a test run must not see.
  /// </summary>
  public static event Action<IrRule, RefusedRemark>? RuleFailed;

  /// <summary>Optimizes a module.</summary>
  /// <param name="module">The module, as the frontend made it.</param>
  /// <param name="options">What runs.</param>
  /// <returns>The module and the rule applications.</returns>
  /// <exception cref="InvalidOperationException">With <see cref="OptimizerOptions.Verify"/>: a rule left the module ill-typed.</exception>
  public static OptimizationResult Run(IrModule module, OptimizerOptions options) {
    var applications = new List<RuleApplication>();
    var notes = new HashSet<string>(StringComparer.Ordinal);
    var remarks = new Remarks();
    var validations = new List<RewriteValidation>();
    if (options.Level == OptimizationLevel.None)
      return new(module, applications);

    var rules = options.Rules.Rules.Where(rule => !options.Disabled.Contains(rule.Id)).ToList();
    var functions = module.Functions.ToList();
    var stops = new List<OptimizationStop>();
    // The budget of a function is checked before each pass over it; the pass that crosses it completes,
    // so that the function is what a whole pass left.
    var budgets = functions.Select(options.Budget.For).ToArray();
    var spent = new long[functions.Count];
    var exhausted = new bool[functions.Count];
    var changed = false;
    for (var pass = 0; pass < options.PassLimit; ++pass) {
      var before = applications.Count;
      // The rules do not look into the body of a block value, nor know what it writes (#1994): a function
      // that holds one stays as it is until legalization takes its block values out.
      for (var index = 0; index < functions.Count; ++index) {
        if (exhausted[index] || IrBlockValues.Holds(functions[index]))
          continue;

        if (spent[index] > budgets[index]) {
          stops.Add(OptimizationStop.Budget(OptimizationStop.RulesStage, functions[index].Name));
          exhausted[index] = true;
          continue;
        }

        var run = new Pass(module with { Functions = functions }, index, rules, options, applications, notes, remarks, validations);
        functions[index] = run.Run();
        spent[index] += run.Units;
      }

      changed = applications.Count > before;
      if (!changed)
        break;
    }

    if (changed)
      stops.Add(OptimizationStop.Cap(OptimizationStop.RulesStage, options.PassLimit));

    return new(module with { Functions = functions }, applications) { Notes = [.. notes], Remarks = remarks.All, Stops = stops, Validations = validations };
  }

  /// <summary>The remarks of a run: every application as it happened, and each refusal once, in order.</summary>
  private sealed class Remarks {

    private readonly HashSet<RewriteRemark> _seen = [];
    private readonly List<RewriteRemark> _all = [];

    public IReadOnlyList<RewriteRemark> All => this._all;

    public void Add(RewriteRemark remark) {
      if (remark is AppliedRemark || this._seen.Add(remark))
        this._all.Add(remark);
    }

  }

  /// <summary>One pass over one function, on a mirror of its tree that can be changed in place and read back at any time.</summary>
  private sealed class Pass(IrModule module, int index, IReadOnlyList<IrRule> rules, OptimizerOptions options, List<RuleApplication> applications, HashSet<string> notes, Remarks remarks, List<RewriteValidation> validations) {

    private readonly IrFunction _function = module.Functions[index];
    private readonly RuleContext _context = new(module.Functions[index], options.Target) {
      Prover = options.Prover, Contract = options.Contract, Note = note => notes.Add(note), Remark = remarks.Add,
      Facts = options.Facts.GetValueOrDefault(module.Functions[index].Name) ?? [], Authorised = options.Authorised
    };
    private Node _root = null!;

    /// <summary>The work units of the pass: one for every statement and every expression offered to the rules.</summary>
    public long Units { get; private set; }

    public IrFunction Run() {
      this._root = Node.Of(this._function.Body, null);
      this.Visit(this._root);
      return this.Current();
    }

    private IrFunction Current() => this._function with { Body = (IrBlock)this._root.Freeze() };

    private void Visit(Node node) {
      if (node.Value is IrBlock)
        this.Statements(node);
      else if (node.Value is IrExpr && this.Expression(node))
        return;

      var block = 0;
      for (var position = 0; position < node.Children.Count; ++position) {
        var child = node.Children[position];
        var nested = node.Value is IrBlock && IrStatements.Blocks((IrStmt)child.Value).Count > 0;
        if (nested)
          this._context.Enter(new RuleFrame(node.Children.Select(statement => (IrStmt)statement.Freeze()).ToList(), position));
        else if (node.Value is IrStmt and not IrBlock && child.Value is IrBlock && node.Parent?.Value is IrBlock)
          // The blocks of a statement are its parts that are blocks, in the order of IrStatements.Blocks.
          this._context.Descend(block++);

        this.Visit(child);
        if (nested)
          this._context.Leave();
      }
    }

    private void Statements(Node block) {
      for (var position = 0; position < block.Children.Count;) {
        ++this.Units;
        var statements = block.Children.Select(statement => (IrStmt)statement.Freeze()).ToList();
        StatementRewrite? rewrite = null;
        var at = block.Children[position];
        var rule = rules.FirstOrDefault(candidate => {
          this._context.BeginAttempt(() => this.Position(at), candidate.Id);
          return this.Checked(candidate, () => candidate.TryApply(statements, position, this._context, out rewrite))
            && !this._context.Lacks(candidate.Id, statements.Skip(position).Take(rewrite!.Count).SelectMany(IrStatements.AllExpressions), rewrite.Statements.SelectMany(IrStatements.AllExpressions));
        });
        if (rule is null || rewrite is null) {
          ++position;
          continue;
        }

        var where = this.Position(block.Children[position]);
        var previous = this.Before();
        block.Children.RemoveRange(position, rewrite.Count);
        block.Children.InsertRange(position, rewrite.Statements.Select(statement => Node.Of(statement, block)));
        block.Invalidate();
        this.Applied(rule, where, previous);
        position += rewrite.Statements.Count;
      }
    }

    /// <summary>Offers an expression to the rules before its operands; the first rule that applies replaces it.</summary>
    private bool Expression(Node node) {
      ++this.Units;
      var expression = (IrExpr)node.Freeze();
      IrExpr? replacement = null;
      // A rule that would put back what is there - its own result, met again - does not apply.
      var rule = rules.FirstOrDefault(candidate => {
        this._context.BeginAttempt(() => this.Position(node), candidate.Id);
        return this.Checked(candidate, () => candidate.TryApply(expression, this._context, out replacement)) && !IrShape.Same(replacement!, expression)
          && !this._context.Lacks(candidate.Id, [expression], [replacement!]);
      });
      if (rule is null || replacement is null)
        return false;

      if (replacement.Type != expression.Type)
        throw new PassVerificationException(rule.Id, this._function.Name, [$"an expression of the type {expression.Type} replaced by one of the type {replacement.Type}"]);

      var previous = this.Before();
      node.Replace(replacement);
      this.Applied(rule, this.Position(node), previous);
      return true;
    }

    /// <summary>
    /// Runs the check of a rule. An exception out of it - other than a prover's stop - is an internal error of
    /// the rule: the rule is refused with <see cref="RefusalReason.Error"/>, <see cref="RuleFailed"/> is raised
    /// and the pipeline goes on.
    /// </summary>
    private bool Checked(IrRule rule, Func<bool> check) {
      try {
        return check();
      } catch (Exception exception) when (exception is not RecognitionStopException) {
        var detail = $"{exception.GetType().FullName}: {exception.Message}";
        this._context.Refuse(rule.Id, RefusalReason.Error, detail);
        RuleFailed?.Invoke(rule, new(rule.Id, this._context.Site, RefusalReason.Error, detail));
        return false;
      }
    }

    /// <summary>The function as it is before a rule changes it, when the rewrites are validated; otherwise nothing is built.</summary>
    private IrFunction? Before() => options.ValidateRewrites is null ? null : this.Current();

    private void Applied(IrRule rule, string position, IrFunction? previous) {
      applications.Add(new(rule.Id, rule.Name, this._function.Name, position));
      var (proof, detail) = this._context.ReportApplication();
      remarks.Add(new AppliedRemark(rule.Id, new(this._function.Name, position), proof, detail));
      if (options.ValidateRewrites is { } validator && previous is not null)
        validations.AddRange(validator.Validate(rule.Id, previous, this.Current(), options.Facts.ContainsKey(this._function.Name)));
      if (!options.Verify)
        return;

      var functions = module.Functions.ToList();
      functions[index] = this.Current();
      // Only the function the rule changed is checked again: the others are as the verifier last accepted them.
      var problems = IrVerifier.Verify(module with { Functions = functions }, new HashSet<string>(StringComparer.Ordinal) { this._function.Name });
      if (problems.Count > 0)
        throw new PassVerificationException(rule.Id, this._function.Name, [.. problems.Select(problem => problem.Message)]);
    }

    /// <summary>The path of the statement a node belongs to, 1-based from the body inwards.</summary>
    private string Position(Node node) {
      var path = new List<int>();
      for (var current = node; current.Parent is { } parent; current = parent)
        if (parent.Value is IrBlock && current.Value is IrStmt)
          path.Add(parent.Children.IndexOf(current) + 1);

      path.Reverse();
      return string.Join('.', path);
    }

  }

  /// <summary>A node of the tree that can be changed: its children, and the IR it stands for, built again only after a change below it.</summary>
  private sealed class Node {

    private object? _frozen;

    private Node(object value, Node? parent) {
      this.Value = value;
      this.Parent = parent;
      this._frozen = value;
      this.Children = [.. Parts(value).Select(child => new Node(child, this))];
    }

    public object Value { get; private set; }

    public Node? Parent { get; }

    public List<Node> Children { get; private set; }

    public static Node Of(object value, Node? parent) => new(value, parent);

    /// <summary>The node replaced by an expression of the same type.</summary>
    public void Replace(IrExpr expression) {
      this.Value = expression;
      this.Children = [.. Parts(expression).Select(child => new Node(child, this))];
      this._frozen = expression;
      this.Parent?.Invalidate();
    }

    /// <summary>Marks the node and every node above it as changed.</summary>
    public void Invalidate() {
      for (var node = this; node is not null && node._frozen is not null; node = node.Parent)
        node._frozen = null;
    }

    /// <summary>The IR the node stands for now.</summary>
    public object Freeze() => this._frozen ??= Rebuild(this.Value, [.. this.Children.Select(child => child.Freeze())]);

    private static IReadOnlyList<object> Parts(object value) => value switch {
      IrExpr expression => IrShape.Operands(expression),
      IrBlock block => block.Statements,
      IrIf conditional => [conditional.Condition, conditional.Then, .. conditional.Else is null ? Array.Empty<object>() : [conditional.Else]],
      IrWhile loop => [loop.Condition, loop.Body],
      IrDoWhile loop => [loop.Body, loop.Condition],
      IrFor loop => [loop.Condition, loop.Body, loop.Step],
      IrSwitch choice => [choice.Value, .. choice.Sections.Select(section => section.Body)],
      IrTry attempt => [attempt.Body, .. attempt.Catches.SelectMany(clause => clause.Filter is null ? (object[])[clause.Body] : [clause.Filter, clause.Body]),
        .. attempt.Finally is null ? Array.Empty<object>() : [attempt.Finally]],
      IrUsing scope => [scope.Initializer, scope.Body],
      IrForEachCollection loop => [loop.Collection, loop.Body],
      IrForEachSequence loop => [loop.Sequence, loop.Body],
      IrStmt statement => IrStatements.Expressions(statement),
      _ => []
    };

    private static object Rebuild(object value, IReadOnlyList<object> parts) => value switch {
      IrExpr expression => IrShape.With(expression, [.. parts.Cast<IrExpr>()]),
      IrBlock => new IrBlock([.. parts.Cast<IrStmt>()]),
      IrDeclare declare => declare with { Initializer = parts.Count > 0 ? (IrExpr)parts[0] : null },
      IrAssign assign => assign with { Value = (IrExpr)parts[0] },
      IrGlobalAssign assign => assign with { Value = (IrExpr)parts[0] },
      IrStore => new IrStore((IrExpr)parts[0], (IrExpr)parts[1], (IrExpr)parts[2]),
      IrFieldStore store => store with { Target = (IrExpr)parts[0], Value = (IrExpr)parts[1] },
      IrExprStmt => new IrExprStmt((IrExpr)parts[0]),
      IrWriteLine write => write with { Value = (IrExpr)parts[0] },
      IrIf => new IrIf((IrExpr)parts[0], (IrBlock)parts[1], parts.Count > 2 ? (IrBlock)parts[2] : null),
      IrWhile => new IrWhile((IrExpr)parts[0], (IrBlock)parts[1]),
      IrDoWhile => new IrDoWhile((IrBlock)parts[0], (IrExpr)parts[1]),
      IrFor loop => new IrFor((IrExpr)parts[0], (IrBlock)parts[1], (IrBlock)parts[2]) { PerIteration = loop.PerIteration },
      IrSwitch choice => new IrSwitch((IrExpr)parts[0], [.. choice.Sections.Select((section, position) => section with { Body = (IrBlock)parts[position + 1] })]),
      IrReturn returned => returned with { Value = parts.Count > 0 ? (IrExpr)parts[0] : null },
      IrThrow => new IrThrow((IrExpr)parts[0]),
      IrTry attempt => RebuildTry(attempt, parts),
      IrUsing scope => scope with { Initializer = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrForEachCollection loop => loop with { Collection = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrForEachSequence loop => loop with { Sequence = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrYield => new IrYield((IrExpr)parts[0]),
      IrYieldFrom => new IrYieldFrom((IrExpr)parts[0]),
      IrRefStore store => store with { Value = (IrExpr)parts[0] },
      _ => value
    };

    /// <summary>A try from its parts in the order <see cref="Parts"/> gives them: the body, each clause's filter and body, the finally block.</summary>
    private static IrTry RebuildTry(IrTry attempt, IReadOnlyList<object> parts) {
      var position = 1;
      var catches = new List<IrCatch>();
      foreach (var clause in attempt.Catches) {
        var filter = clause.Filter is null ? null : (IrExpr)parts[position++];
        catches.Add(clause with { Filter = filter, Body = (IrBlock)parts[position++] });
      }

      return new IrTry((IrBlock)parts[0], catches, attempt.Finally is null ? null : (IrBlock)parts[position]);
    }

  }

}
