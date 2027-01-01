using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// O0630, a switch that only chooses constants as a table of them (#4609). Every section gives a constant
/// to the same variables, or returns one; the key less the smallest label, taken as unsigned, is the
/// index, one comparison tells whether it is in the table, and a table holds the constants of each
/// variable, the default where no section has the label.
/// <para>
/// It runs after the rules and before legalization, where a table is one a source could have declared, for
/// a target that says a table is cheaper (<see cref="Recognize.RuleTarget.ValueTables"/>). The
/// constants of numbers are stored in the narrowest type that holds them all. A key whose values all have
/// a label - by its type, or as <c>x &amp; m</c> or an unsigned <c>x % n</c> - needs no comparison.
/// </para>
/// <para>
/// The rewrite keeps every result by its form: the key is computed once, where the switch computed it, and
/// nothing else of the switch has an effect or can trap.
/// </para>
/// </summary>
public sealed class SwitchToValueTable : IIrPass {

  /// <summary>The fewest labels a table is made for; below, the comparisons cost no more than the table.</summary>
  public const int MinimumLabels = 4;

  /// <summary>The most elements of a table.</summary>
  public const int MaximumElements = 1024;

  /// <summary>The smallest part of the elements of a table, in percent, that labels give; the others are the default.</summary>
  public const int MinimumDensity = 40;

  /// <inheritdoc/>
  public string Id => "O0630";

  /// <inheritdoc/>
  public string Name => "switch to value table";

  /// <inheritdoc/>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
    ArgumentNullException.ThrowIfNull(applied);
    return this.Run(module, scope, remark => {
      if (remark is AppliedRemark)
        applied(remark.Site.Function, remark.Site.Position);
    });
  }

  /// <summary>Runs the pass once and reports every switch it looked at: the tables it made, or the first check that refused it.</summary>
  /// <param name="module">The module.</param>
  /// <param name="scope">Whether the pass looks at a function.</param>
  /// <param name="remark">Receives the remarks.</param>
  /// <returns>The module, the same object when nothing changed.</returns>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<RewriteRemark> remark) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(scope);
    ArgumentNullException.ThrowIfNull(remark);
    var tables = new Tables(module);
    var functions = module.Functions.Select(function => scope(function) ? new Rewriter(this.Id, function, tables, remark).Run() : function).ToList();
    return tables.Added.Count == 0 ? module : module with { Functions = functions, Constants = [.. module.Constants, .. tables.Added] };
  }

  /// <summary>The tables the pass adds to a module, equal ones once.</summary>
  private sealed class Tables {

    private readonly HashSet<string> _names;

    public Tables(IrModule module) {
      this.Module = module.Constants.Select(constant => constant.Name)
        .Concat(module.Functions.Select(function => function.Name))
        .Concat(module.Globals.Select(global => global.Name))
        .Concat(module.Types.Select(type => type.Name)).ToHashSet(StringComparer.Ordinal);
      // A local hides the table in a target that writes both as plain names, and any function may come to read a table.
      this._names = [.. this.Module, .. module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals)
        .Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals)))).Select(local => local.Name)];
    }

    /// <summary>The names of the module before the pass, which a local it adds must not hide.</summary>
    public HashSet<string> Module { get; }

    public List<IrModuleConst> Added { get; } = [];

    public IrModuleConst Of(string function, IReadOnlyList<IrExpr> elements) {
      var strings = elements.OfType<IrStrConst>().Select(text => text.Value).ToList();
      var values = elements.OfType<IrConst>().Select(constant => constant.Value).ToList();
      var type = IrType.Array(strings.Count > 0 ? IrType.String : Narrowest(elements[0].Type, values));
      if (this.Added.FirstOrDefault(table => table.Type == type && table.Values.SequenceEqual(values) && table.Strings.SequenceEqual(strings)) is { } known)
        return known;

      // The name of a method is its class and its own; a table is named after its own.
      var own = new string([.. function[(function.LastIndexOf('.') + 1)..].Where(char.IsAsciiLetterOrDigit)]);
      var made = IrPassSupport.Fresh(own.Length == 0 || char.IsAsciiDigit(own[0]) ? "Values" : own + "Values", this._names);
      var table = strings.Count > 0 ? IrModuleConst.OfStrings(made, type, strings) : new IrModuleConst(made, type, values);
      this.Added.Add(table);
      return table;
    }

    /// <summary>The narrowest type that holds the numbers: of two of one width the unsigned one, where none is negative; a float keeps its own.</summary>
    private static IrType Narrowest(IrType type, List<long> values) {
      if (type.IsFloat)
        return type;

      var (low, high) = (values.Min(), values.Max());
      var width = type.Representation == IrType.Bool ? 1 : type.Size;
      return new[] { IrType.U8, IrType.I8, IrType.U16, IrType.I16, IrType.I32 }.FirstOrDefault(candidate => candidate.Size <= width
        && IrOperators.Minimum(candidate) <= low && IrOperators.Maximum(candidate) >= high) ?? type;
    }

  }

  /// <summary>What a switch gives: the variables, or the result of the function, and the constants of each label and of the default.</summary>
  /// <param name="Targets">The variables; <see langword="null"/> where the sections return.</param>
  /// <param name="Values">The constants, in the order of the targets, by label.</param>
  /// <param name="Default">The constants where no label matches; <see langword="null"/> where nothing happens then.</param>
  /// <param name="Statements">How many statements of the block the switch takes: two where the return after it is its default.</param>
  private sealed record Choice(IReadOnlyList<IrLocal>? Targets, IReadOnlyDictionary<long, IReadOnlyList<IrExpr>> Values, IReadOnlyList<IrExpr>? Default, int Statements);

  private sealed class Rewriter(string id, IrFunction function, Tables tables, Action<RewriteRemark> remark) {

    private readonly HashSet<string> _names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name), .. tables.Module];
    private readonly List<IrLocal> _added = [];
    private readonly List<int> _position = [];

    public IrFunction Run() {
      var body = this.Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. this._added] };
    }

    private IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      var changed = false;
      for (var index = 0; index < block.Statements.Count; ++index) {
        this._position.Add(index + 1);
        var statement = block.Statements[index];
        if (statement is IrSwitch choice && this.Table(choice, block.Statements.ElementAtOrDefault(index + 1)) is { } table) {
          statements.AddRange(table.Statements);
          index += table.Count - 1;
          changed = true;
        } else {
          var rebuilt = this.Nested(statement);
          statements.Add(rebuilt);
          changed |= !ReferenceEquals(rebuilt, statement);
        }

        this._position.RemoveAt(this._position.Count - 1);
      }

      return changed ? new IrBlock(statements) : block;
    }

    /// <summary>A statement with the switches in its blocks looked at; an alternative (ADR 0400) keeps both its parts, whose choice legalization makes.</summary>
    private IrStmt Nested(IrStmt statement) {
      if (statement is IrAlternativeStmt)
        return statement;

      if (statement is IrBlock own)
        return this.Block(own);

      var blocks = IrTree.Blocks(statement);
      var rebuilt = blocks.Select(this.Block).ToList();
      return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
    }

    private (IReadOnlyList<IrStmt> Statements, int Count)? Table(IrSwitch selection, IrStmt? next) {
      var site = new RemarkSite(function.Name, string.Join('.', this._position));
      if (this.Read(selection, next, out var reason, out var detail) is not { } choice) {
        remark(new RefusedRemark(id, site, reason, detail));
        return null;
      }

      var (low, high) = (choice.Values.Keys.Min(), choice.Values.Keys.Max());
      var count = (int)(high - low + 1);
      var key = selection.Value;
      var whole = Covers(key, low, high);
      // The key as a 32-bit unsigned number, less the smallest label: every key below the label wraps to one past the table.
      IrExpr number = new IrConvert(IrType.U32, key);
      var index = new IrLocal(IrPassSupport.Fresh("index", this._names), IrType.U32);
      this._added.Add(index);
      var statements = new List<IrStmt> { new IrDeclare(index, low == 0 ? number : new IrBinary(IrBinaryOp.Subtract, number, new IrConst(IrType.U32, (uint)low))) };

      var arity = choice.Values.Values.First().Count;
      var loads = Enumerable.Range(0, arity).Select(position => {
        var elements = Enumerable.Range(0, count).Select(offset => (choice.Values.TryGetValue(low + offset, out var given) ? given : choice.Default!)[position]).ToList();
        return Load(tables.Of(function.Name, elements), index, elements[0].Type);
      }).ToList();
      var inside = new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrConst(IrType.U32, count));
      if (whole)
        statements.AddRange(Given(choice.Targets, loads));
      else if (choice.Default is null)
        statements.Add(new IrIf(inside, new IrBlock(Given(choice.Targets, loads)), null));
      else if (arity == 1)
        statements.AddRange(Given(choice.Targets, [new IrConditional(inside, loads[0], choice.Default[0])]));
      else
        statements.Add(new IrIf(inside, new IrBlock(Given(choice.Targets, loads)), new IrBlock(Given(choice.Targets, choice.Default))));

      remark(new AppliedRemark(id, site, null, $"{arity} {(arity == 1 ? "table" : "tables")} of {count} elements"));
      return (statements, choice.Statements);
    }

    private static IReadOnlyList<IrStmt> Given(IReadOnlyList<IrLocal>? targets, IReadOnlyList<IrExpr> values)
      => targets is null ? [new IrReturn(values[0])] : [.. targets.Select((target, position) => new IrAssign(target, values[position]))];

    /// <summary>An element of a table as a value of the type the switch gives.</summary>
    private static IrExpr Load(IrModuleConst table, IrLocal index, IrType type) {
      var load = new IrArrayLoad(new IrConstRef(table), new IrLocalRef(index));
      return load.Type == type ? load
        : type.Representation == IrType.Bool ? new IrBinary(IrBinaryOp.NotEqual, new IrConvert(IrType.I32, load), new IrConst(IrType.I32, 0))
        : new IrConvert(type, load);
    }

    /// <summary>The switch as what it gives, when a table can stand for it; otherwise the first check that refuses it.</summary>
    private Choice? Read(IrSwitch selection, IrStmt? next, out RefusalReason reason, out string detail) {
      (reason, detail) = (RefusalReason.Shape, "the key is no integer of up to 32 bits");
      var key = selection.Value.Type;
      if (!key.IsInteger || key.IsEnum || key.Size > 4)
        return null;

      List<IrLocal>? targets = null;
      var returns = false;
      var values = new Dictionary<long, IReadOnlyList<IrExpr>>();
      IReadOnlyList<IrExpr>? otherwise = null;
      foreach (var section in selection.Sections) {
        if (Constants(section.Body, out var assigned) is not { } given) {
          (reason, detail) = (RefusalReason.Effects, "a section does more than give constants");
          return null;
        }

        detail = "the sections do not all give a constant to the same variables";
        if (values.Count == 0 && otherwise is null)
          (targets, returns) = (assigned, assigned is null);
        else if (returns != assigned is null || !returns && !assigned!.ToHashSet().SetEquals(targets!))
          return null;

        // In the order of the first section.
        if (!returns)
          given = [.. targets!.Select(target => given[assigned!.IndexOf(target)])];
        foreach (var label in section.Labels)
          values[label] = given;
        if (section.IsDefault)
          otherwise = given;
      }

      var statements = 1;
      if (otherwise is null && returns && next is IrReturn { Value: { } after } && IsConstant(after) && values.Count > 0 && after.Type == values.Values.First()[0].Type)
        (otherwise, statements) = ([after], 2);

      reason = RefusalReason.Profitability;
      detail = $"{values.Count} labels; a table is made from {MinimumLabels} on";
      if (values.Count < MinimumLabels)
        return null;

      var size = (Int128)values.Keys.Max() - values.Keys.Min() + 1;
      detail = $"a table of {size} elements for {values.Count} labels; at least {MinimumDensity} % have to be labels, and at most {MaximumElements} elements";
      if (size > MaximumElements || (Int128)values.Count * 100 < size * MinimumDensity)
        return null;

      (reason, detail) = (RefusalReason.Shape, "a key between the labels has no value, as the switch has no default");
      return otherwise is null && size > values.Count ? null : new(targets, values, otherwise, statements);
    }

    /// <summary>The constants a section gives and the variables it gives them to, <see langword="null"/> where it returns one; no result for any other section.</summary>
    private static List<IrExpr>? Constants(IrBlock body, out List<IrLocal>? targets) {
      targets = null;
      var statements = body.Statements;
      if (statements is [IrReturn { Value: { } returned }])
        return IsConstant(returned) ? [returned] : null;

      if (statements is [.., IrBreak])
        statements = [.. statements.SkipLast(1)];
      if (statements.Count == 0 || statements.Any(statement => statement is not IrAssign { Value: var value } || !IsConstant(value)))
        return null;

      targets = [.. statements.Select(statement => ((IrAssign)statement).Local)];
      return targets.Distinct().Count() == targets.Count ? [.. statements.Select(statement => ((IrAssign)statement).Value)] : null;
    }

    /// <summary>A constant a table can hold: a number, a truth value or a text; a member of an enumeration keeps its name where the switch is.</summary>
    private static bool IsConstant(IrExpr expression) => expression is IrStrConst
      || expression is IrConst { Type: var type } && !type.IsEnum && (type.IsInteger || type.IsFloat || type.Representation == IrType.Bool);

    /// <summary>Whether every value the key can have lies within the labels.</summary>
    private static bool Covers(IrExpr key, long low, long high) {
      var (least, most) = key switch {
        IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } mask } => (0, mask.Value),
        IrBinary { Op: IrBinaryOp.And, Left: IrConst { Value: >= 0 } mask } => (0, mask.Value),
        IrBinary { Op: IrBinaryOp.Remainder, Type.IsSigned: false, Right: IrConst { Value: > 0 } divisor } => (0, divisor.Value - 1),
        _ => ((long)IrOperators.Minimum(key.Type), (long)IrOperators.Maximum(key.Type))
      };
      return low <= least && high >= most;
    }

  }

}
