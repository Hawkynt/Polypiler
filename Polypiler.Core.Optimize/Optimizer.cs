using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Saturation;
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

  /// <summary>The functions the DataFlow stage converted to DIR (#2212), in module order: those some enabled pass wanted.</summary>
  public IReadOnlyList<string> Converted { get; init; } = [];

}

/// <summary>
/// The pass pipeline between the frontend and the backend: the rules of a table, in table order, run
/// over every function until a pass changes nothing or the pass limit is reached. In one pass every
/// statement and every expression is offered to the rules once: a block's statements first, from the
/// first on, then - inside each statement - every expression before its operands, so that the
/// largest idiom is taken whole. What a rule replaced is looked at again only in the next pass.
/// <para>
/// Every application keeps what the rule replaced (ADR 0400): an expression becomes an
/// <see cref="IrAlternative"/> of the rule's result and the expression offered, statements an
/// <see cref="IrAlternativeStmt"/>. The rules see the code with every alternative replaced by its chosen
/// part, its statements spliced into the block, and are never offered an original part. Statements that
/// declare a local the code after them could read are spliced in without an alternative, as a block part
/// would end the local's scope.
/// </para>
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
      for (var index = 0; index < functions.Count; ++index) {
        if (exhausted[index])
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

    if (options.Costs is { } costs && !options.Disabled.Contains(O0602EqualitySaturation.Id))
      Saturate(module, functions, costs, rules, options, applications, notes, remarks, stops);

    module = TableValues(module, functions, options, applications, remarks);
    // One loop instead of a nest first: its list then has one number of elements, and its sums one loop to be reduced behind.
    if (options.Target.FlatLoopNests)
      RunOnce(LoopNests, LoopNests.Run, module, functions, options, applications, remarks);
    if (options.Target.ListCapacities)
      RunOnce(KnownSizes, KnownSizes.Run, module, functions, options, applications, remarks);
    if (options.Target.DelayedReductions)
      RunOnce(ModularSums, ModularSums.Run, module, functions, options, applications, remarks);
    if (!options.KeepAlternatives)
      functions = [.. functions.Select(IrAlternatives.Chosen)];

    var converted = new List<string>();
    DataFlow.DataFlowStage.Run(module, functions, options, applications, remarks.Add, stops, converted);
    return new(module with { Functions = functions }, applications) { Notes = [.. notes], Remarks = remarks.All, Stops = stops, Validations = validations, Converted = converted };
  }

  /// <summary>O0630, which runs once after the rules: a switch that only chooses constants as a table of them, which the module gets.</summary>
  internal static SwitchToValueTable ValueTables { get; } = new();

  private static IrModule TableValues(IrModule module, List<IrFunction> functions, OptimizerOptions options, List<RuleApplication> applications, Remarks remarks) {
    if (!options.Target.ValueTables || options.Disabled.Contains(ValueTables.Id))
      return module;

    var changed = new HashSet<string>(StringComparer.Ordinal);
    var result = ValueTables.Run(module with { Functions = [.. functions] }, function => !IrBlockValues.Holds(function), remark => {
      remarks.Add(remark);
      if (remark is not AppliedRemark)
        return;

      changed.Add(remark.Site.Function);
      applications.Add(new(ValueTables.Id, ValueTables.Name, remark.Site.Function, remark.Site.Position));
    });
    if (changed.Count == 0)
      return module;

    for (var index = 0; index < functions.Count; ++index)
      functions[index] = result.Functions[index];

    if (options.Verify && IrVerifier.Verify(result, changed) is { Count: > 0 } problems)
      throw new PassVerificationException(ValueTables.Id, changed.First(), [.. problems.Select(problem => problem.Message)]);

    return result;
  }

  /// <summary>O0648, which runs once after the rules: a new list a counted loop fills is made with the room it needs.</summary>
  internal static ReserveKnownSize KnownSizes { get; } = new();

  /// <summary>O0623, which runs once after the rules: a nest over consecutive elements is one loop.</summary>
  internal static LoopNestFlattening LoopNests { get; } = new();

  /// <summary>O0624, which runs once after the rules: sums modulo a constant are reduced once in many passes of a loop.</summary>
  internal static DelayedModularReduction ModularSums { get; } = new();

  /// <summary>Runs a pass that looks at every function once, in place of the functions it changed.</summary>
  /// <param name="pass">The pass, for its number and its name.</param>
  /// <param name="run">Its run with remarks.</param>
  private static void RunOnce(IIrPass pass, Func<IrModule, Func<IrFunction, bool>, Action<RewriteRemark>, IrModule> run, IrModule module, List<IrFunction> functions, OptimizerOptions options, List<RuleApplication> applications, Remarks remarks) {
    if (options.Disabled.Contains(pass.Id))
      return;

    var changed = new HashSet<string>(StringComparer.Ordinal);
    var result = run(module with { Functions = [.. functions] }, function => !IrBlockValues.Holds(function), remark => {
      remarks.Add(remark);
      if (remark is not AppliedRemark)
        return;

      changed.Add(remark.Site.Function);
      applications.Add(new(pass.Id, pass.Name, remark.Site.Function, remark.Site.Position));
    });
    if (changed.Count == 0)
      return;

    for (var index = 0; index < functions.Count; ++index)
      functions[index] = result.Functions[index];

    if (options.Verify && IrVerifier.Verify(result, changed) is { Count: > 0 } problems)
      throw new PassVerificationException(pass.Id, changed.First(), [.. problems.Select(problem => problem.Message)]);
  }

  /// <summary>
  /// The saturation stage (O0602, ADR 0304): after the rule fixpoint, every function a stage may change
  /// has its pure expression regions saturated and extracted under the cost model, the rules of the
  /// table offered as recognizers, within the function's budget.
  /// </summary>
  private static void Saturate(IrModule module, List<IrFunction> functions, ICostModel costs, IReadOnlyList<IrRule> rules, OptimizerOptions options,
    List<RuleApplication> applications, HashSet<string> notes, Remarks remarks, List<OptimizationStop> stops) {
    for (var index = 0; index < functions.Count; ++index) {
      var function = functions[index];
      if (IrBlockValues.Holds(function))
        continue;

      var result = O0602EqualitySaturation.Run(function, costs, options.Objective, options.Budget.For(function), rules, () => new RuleContext(IrAlternatives.Chosen(function), options.Target) {
        Prover = options.Prover, Contract = options.Contract, Note = note => notes.Add(note),
        Facts = options.Facts.GetValueOrDefault(function.Name) ?? [], Authorised = options.Authorised
      });
      if (result.Stopped > 0)
        stops.Add(OptimizationStop.Budget(OptimizationStop.SaturationStage, function.Name));
      if (result.Regions.Count == 0)
        continue;

      foreach (var region in result.Regions) {
        applications.Add(new(O0602EqualitySaturation.Id, O0602EqualitySaturation.Name, function.Name, region.Position));
        remarks.Add(new AppliedRemark(O0602EqualitySaturation.Id, new(function.Name, region.Position), region.Proof, region.Detail));
      }

      functions[index] = result.Function;
      if (options.Verify && IrVerifier.Verify(module with { Functions = functions }, new HashSet<string>(StringComparer.Ordinal) { function.Name }) is { Count: > 0 } problems)
        throw new PassVerificationException(O0602EqualitySaturation.Id, function.Name, [.. problems.Select(problem => problem.Message)]);
    }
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
    private readonly RuleContext _context = new(IrAlternatives.Chosen(module.Functions[index]), options.Target) {
      Prover = options.Prover, Contract = options.Contract, Note = note => notes.Add(note), Remark = remarks.Add,
      Facts = options.Facts.GetValueOrDefault(module.Functions[index].Name) ?? [], Authorised = options.Authorised
    };
    private Node _root = null!;
    private FlowFacts? _flow;

    /// <summary>The work units of the pass: one for every statement and every expression offered to the rules.</summary>
    public long Units { get; private set; }

    public IrFunction Run() {
      this._root = Node.Of(this._function.Body, null);
      this.Visit(this._root);
      return this.Current();
    }

    private IrFunction Current() => this._function with { Body = (IrBlock)this._root.Freeze() };

    private void Visit(Node node) {
      switch (node.Value) {
        case IrAlternative:
          // The original part is not offered again: only the chosen part is recognized further.
          this.Visit(node.Children[0]);
          return;
        case IrBlock:
          this.Statements(node);
          var statements = Flat(node);
          for (var position = 0; position < statements.Count; ++position) {
            var child = statements[position];
            var nested = IrStatements.Blocks((IrStmt)child.Value).Count > 0;
            if (nested)
              this._context.Enter(new RuleFrame(Chosen(statements), position));

            this.Visit(child);
            if (nested)
              this._context.Leave();
          }

          return;
        case IrExpr when this.Expression(node):
          return;
      }

      var block = 0;
      foreach (var child in node.Children) {
        if (node.Value is IrStmt and not IrBlock && child.Value is IrBlock && node.Parent?.Value is IrBlock)
          // The blocks of a statement are its parts that are blocks, in the order of IrStatements.Blocks.
          this._context.Descend(block++);

        this.Visit(child);
      }
    }

    /// <summary>The statements of a block as the rules see them: those of the chosen part of an alternative in its place.</summary>
    private static List<Node> Flat(Node block)
      => [.. block.Children.SelectMany(child => child.Value is IrAlternativeStmt ? child.Children[0].Children : [child])];

    private static List<IrStmt> Chosen(IEnumerable<Node> statements) => [.. statements.Select(statement => IrAlternatives.Chosen((IrStmt)statement.Freeze()))];

    private void Statements(Node block) {
      for (var position = 0; position < Flat(block).Count;) {
        ++this.Units;
        var flat = Flat(block);
        var statements = Chosen(flat);
        StatementRewrite? rewrite = null;
        var at = flat[position];
        var rule = rules.FirstOrDefault(candidate => {
          this._context.BeginAttempt(() => this.Position(at), candidate.Id, () => this.FlowAt(at));
          return this.Checked(candidate, () => candidate.TryApply(statements, position, this._context, out rewrite))
            && !this._context.Lacks(candidate.Id, statements.Skip(position).Take(rewrite!.Count).SelectMany(IrStatements.AllExpressions), rewrite.Statements.SelectMany(IrStatements.AllExpressions))
            && !HoldsBlockValue(statements.Skip(position).Take(rewrite.Count));
        });
        if (rule is null || rewrite is null) {
          ++position;
          continue;
        }

        var where = this.Position(at);
        var previous = this.Before();
        Splice(block, position, rewrite);
        block.Invalidate();
        this.Applied(rule, where, previous);
        position += rewrite.Statements.Count;
      }
    }

    /// <summary>
    /// Puts the statements of a rewrite in place of those it replaced, from a position of the block as
    /// <see cref="Flat"/> lists it, and keeps what they replaced: within the chosen part of an alternative
    /// the rewrite takes the place of chosen statements and the original stays; elsewhere the statements
    /// replaced become the original part of a new alternative, an alternative covered whole by its original
    /// part. An alternative the rewrite covers only in part is replaced by its chosen part first; so is
    /// every one it touches when the statements declare a local.
    /// </summary>
    private static void Splice(Node block, int position, StatementRewrite rewrite) {
      if (rewrite.Count < 1)
        throw new InvalidOperationException("A statement rewrite replaces at least one statement.");

      var window = Flat(block).GetRange(position, rewrite.Count);
      var declares = rewrite.Statements.Any(statement => statement is IrDeclare) || window.Any(statement => statement.Value is IrDeclare);
      var owners = window.Select(statement => Owner(block, statement)).Distinct().ToList();
      if (!declares && owners is [{ Value: IrAlternativeStmt } only]) {
        var chosen = only.Children[0];
        var first = chosen.Children.IndexOf(window[0]);
        chosen.Children.RemoveRange(first, window.Count);
        chosen.Children.InsertRange(first, rewrite.Statements.Select(statement => Node.Of(statement, chosen)));
        chosen.Invalidate();
        return;
      }

      foreach (var owner in owners.Where(owner => owner.Value is IrAlternativeStmt && (declares || !owner.Children[0].Children.All(window.Contains)))) {
        var at = block.Children.IndexOf(owner);
        block.Children.RemoveAt(at);
        block.Children.InsertRange(at, owner.Children[0].Children.Select(statement => Node.Of(statement.Freeze(), block)));
      }

      window = Flat(block).GetRange(position, rewrite.Count);
      owners = [.. window.Select(statement => Owner(block, statement)).Distinct()];
      var start = block.Children.IndexOf(owners[0]);
      block.Children.RemoveRange(start, owners.Count);
      if (declares) {
        block.Children.InsertRange(start, rewrite.Statements.Select(statement => Node.Of(statement, block)));
        return;
      }

      var original = owners.SelectMany(owner => owner.Value is IrAlternativeStmt alternative ? alternative.Original.Statements : [IrAlternatives.Original((IrStmt)owner.Freeze())]);
      block.Children.Insert(start, Node.Of(new IrAlternativeStmt(new IrBlock(rewrite.Statements), new IrBlock([.. original])), block));
    }

    /// <summary>The statement of a block a statement of <see cref="Flat"/> stands in: itself, or the alternative whose chosen part holds it.</summary>
    private static Node Owner(Node block, Node statement) => statement.Parent == block ? statement : statement.Parent!.Parent!;

    /// <summary>Offers an expression to the rules before its operands; the first rule that applies replaces it.</summary>
    private bool Expression(Node node) {
      ++this.Units;
      var expression = IrAlternatives.Chosen((IrExpr)node.Freeze());
      IrExpr? replacement = null;
      // A rule that would put back what is there - its own result, met again - does not apply.
      var rule = rules.FirstOrDefault(candidate => {
        this._context.BeginAttempt(() => this.Position(node), candidate.Id, () => this.FlowAt(node));
        return this.Checked(candidate, () => candidate.TryApply(expression, this._context, out replacement)) && !IrShape.Same(replacement!, expression)
          && !this._context.Lacks(candidate.Id, [expression], [replacement!]) && !HoldsBlockValue(expression);
      });
      if (rule is null || replacement is null)
        return false;

      if (replacement.Type != expression.Type)
        throw new PassVerificationException(rule.Id, this._function.Name, [$"an expression of the type {expression.Type} replaced by one of the type {replacement.Type}"]);

      var previous = this.Before();
      // Within the chosen part of an alternative the original stays; anywhere else the expression offered becomes one.
      node.Replace(node.Parent is { Value: IrAlternative } parent && parent.Children[0] == node
        ? replacement : new IrAlternative(replacement, IrAlternatives.Original((IrExpr)node.Freeze())));
      this.Applied(rule, this.Position(node), previous);
      return true;
    }

    /// <summary>
    /// Whether a rewrite would take a block value with what it replaces (#2019). A rule may move, merge or
    /// drop an expression only as its effects allow, and a block value runs statements: one stays where it
    /// is, evaluated once, in its order among its neighbours. The rules still apply beside it and inside its value.
    /// </summary>
    private static bool HoldsBlockValue(IrExpr expression) => IrShape.Nodes(expression).OfType<IrBlockValue>().Any();

    private static bool HoldsBlockValue(IEnumerable<IrStmt> statements)
      => statements.SelectMany(IrStatements.AllExpressions).Any(HoldsBlockValue);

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
    // The validator compares the code as the rules see it: every alternative as its chosen part.
    private IrFunction? Before() => options.ValidateRewrites is null ? null : IrAlternatives.Chosen(this.Current());

    private void Applied(IrRule rule, string position, IrFunction? previous) {
      this._flow = null;
      applications.Add(new(rule.Id, rule.Name, this._function.Name, position));
      var (proof, detail) = this._context.ReportApplication();
      remarks.Add(new AppliedRemark(rule.Id, new(this._function.Name, position), proof, detail));
      if (options.ValidateRewrites is { } validator && previous is not null)
        validations.AddRange(validator.Validate(rule.Id, previous, IrAlternatives.Chosen(this.Current()), options.Facts.ContainsKey(this._function.Name)));
      if (!options.Verify)
        return;

      var functions = module.Functions.ToList();
      functions[index] = this.Current();
      // Only the function the rule changed is checked again: the others are as the verifier last accepted them.
      var problems = IrVerifier.Verify(module with { Functions = functions }, new HashSet<string>(StringComparer.Ordinal) { this._function.Name });
      if (problems.Count > 0)
        throw new PassVerificationException(rule.Id, this._function.Name, [.. problems.Select(problem => problem.Message)]);
    }

    /// <summary>What the flow of the function as it is now says at the statement a node belongs to. No rule is offered the body of a lambda, which runs at another time.</summary>
    private IRuleFacts FlowAt(Node node) {
      var path = new List<FlowFacts.Step>();
      var block = -1;
      for (var current = node; current.Parent is { } parent; current = parent) {
        // The statements of the chosen part of an alternative stand in the block of the alternative.
        if (parent.Value is not IrBlock) {
          if (current.Value is IrBlock && parent.Value is IrStmt and not IrAlternativeStmt)
            block = parent.Children.Where(child => child.Value is IrBlock).ToList().IndexOf(current);

          continue;
        }

        if (current.Value is IrAlternativeStmt)
          continue;

        if (current.Value is IrBlock)
          block = 0;

        var home = parent.Parent is { Value: IrAlternativeStmt } alternative ? alternative.Parent! : parent;
        path.Add(new(Flat(home).IndexOf(current), block));
      }

      path.Reverse();
      this._flow ??= new FlowFacts(IrAlternatives.Chosen(this.Current()));
      return this._flow.At(path);
    }

    /// <summary>The path of the statement a node belongs to, 1-based from the body inwards.</summary>
    private string Position(Node node) {
      var path = new List<int>();
      // A statement of the chosen part of an alternative counts in the block of the alternative, as the rules see it.
      Node? inner = null;
      for (var current = node; current.Parent is { } parent; current = parent) {
        if (parent.Value is not IrBlock || current.Value is not IrStmt)
          continue;

        if (parent.Parent is { Value: IrAlternativeStmt }) {
          inner = current;
          continue;
        }

        path.Add(Flat(parent).IndexOf(current.Value is IrAlternativeStmt ? inner! : current) + 1);
        inner = null;
      }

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
      IrMonitor monitor => [monitor.Target, monitor.Body],
      IrForEachCollection loop => [loop.Collection, loop.Body],
      IrForEachSequence loop => [loop.Sequence, loop.Body],
      IrAlternativeStmt alternative => [alternative.Chosen, alternative.Original],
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
      IrMonitor monitor => monitor with { Target = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrForEachCollection loop => loop with { Collection = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrForEachSequence loop => loop with { Sequence = (IrExpr)parts[0], Body = (IrBlock)parts[1] },
      IrYield => new IrYield((IrExpr)parts[0]),
      IrYieldFrom => new IrYieldFrom((IrExpr)parts[0]),
      IrRefStore store => store with { Value = (IrExpr)parts[0] },
      IrAlternativeStmt alternative => alternative with { Chosen = (IrBlock)parts[0], Original = (IrBlock)parts[1] },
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
