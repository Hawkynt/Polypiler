using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Analysis.Loops;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// O0648, a new list made with the capacity a counted loop fills (#4648). The list, the loop and the number of
/// its appends are those of <see cref="ListReserves"/>, which the C++ backend asks for its <c>reserve</c> too; here
/// the capacity is an operand of <see cref="IrCollectionOp.ListNew"/>, for a target whose lists take one and that
/// says so (<see cref="Recognize.RuleTarget.ListCapacities"/>).
/// <para>
/// A capacity is never below zero and never overflows. A number the program is only given is asked for as a whole
/// where the loop can do nothing but append that often; where a pass may throw, it is at most
/// <see cref="MaximumFromOutside"/>, so that a wrong length in a file reserves no gigabytes. The number has to be
/// known where the list is made, and nothing with an effect moves.
/// </para>
/// </summary>
public sealed class ReserveKnownSize : IIrPass {

  /// <summary>The most passes of a loop a capacity is asked for that nothing of that length stands for.</summary>
  public const int MaximumFromOutside = ListReserves.Most;

  /// <summary>The most elements of a pass; more would ask for much where the first pass may throw.</summary>
  public const int MaximumAppends = 256;

  /// <summary>The elements a list has room for after its first append, for which a capacity saves nothing.</summary>
  public const int FirstCapacity = 4;

  /// <inheritdoc/>
  public string Id => "O0648";

  /// <inheritdoc/>
  public string Name => "reserve known size";

  /// <inheritdoc/>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
    ArgumentNullException.ThrowIfNull(applied);
    return this.Run(module, scope, remark => {
      if (remark is AppliedRemark)
        applied(remark.Site.Function, remark.Site.Position);
    });
  }

  /// <summary>Runs the pass once and reports every new list a counted loop appends to: its capacity, or the first check that refused it.</summary>
  /// <param name="module">The module.</param>
  /// <param name="scope">Whether the pass looks at a function.</param>
  /// <param name="remark">Receives the remarks.</param>
  /// <returns>The module, the same object when nothing changed.</returns>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<RewriteRemark> remark) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(scope);
    ArgumentNullException.ThrowIfNull(remark);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var rewritten = scope(function) ? new Rewriter(this.Id, function, remark).Run() : function;
      changed |= !ReferenceEquals(rewritten, function);
      return rewritten;
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  private sealed class Rewriter(string id, IrFunction function, Action<RewriteRemark> remark) {

    /// <summary>The variables a lambda captures: what else is done with one is not seen here.</summary>
    private readonly HashSet<IrLocal> _captured = [.. IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures)];

    /// <summary>The capacity of each declaration of a list that gets one.</summary>
    private readonly Dictionary<IrDeclare, IrExpr> _capacities = new(ReferenceEqualityComparer.Instance);

    private readonly List<int> _position = [];

    public IrFunction Run() {
      this.Look(function.Body, []);
      return this._capacities.Count == 0 ? function : function with { Body = this.Made(function.Body) };
    }

    /// <summary>Looks at the loops of a block; what stands in front of a block of its own stands in front of its statements.</summary>
    private void Look(IrBlock block, IReadOnlyList<IrStmt> outside) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        this._position.Add(index + 1);
        var statement = block.Statements[index];
        if (statement is IrDeclare { Local: var counter, Initializer: { } first } && block.Statements.ElementAtOrDefault(index + 1) is { } next && LoopCounters.LoopOf(next, counter) is { } loop)
          foreach (var growth in ListReserves.Of([.. outside, .. block.Statements.Take(index)], counter, first, loop))
            this.Decide(growth, [.. outside, .. block.Statements.Take(index)]);

        // An alternative (ADR 0400) keeps both its parts, whose choice legalization makes.
        if (statement is IrBlock own)
          this.Look(own, [.. outside, .. block.Statements.Take(index)]);
        else if (statement is not IrAlternativeStmt)
          foreach (var nested in IrTree.Blocks(statement))
            this.Look(nested, []);

        this._position.RemoveAt(this._position.Count - 1);
      }
    }

    private void Decide(ListGrowth growth, IReadOnlyList<IrStmt> before) {
      var site = new RemarkSite(function.Name, string.Join('.', this._position));
      var at = ListReserves.Declaration(growth.List, before);
      var made = (IrDeclare)before[at];
      var (reason, detail) = (RefusalReason.Shape, growth.Reason);
      if (growth.Reserve is { } reserve) {
        IReadOnlyList<IrStmt> between = [.. before.Skip(at + 1)];
        if (made.Initializer is not IrCollection { Arguments: [] })
          return;

        if (this._captured.Contains(growth.List))
          detail = "a lambda holds the list";
        else if (reserve.Appends > MaximumAppends)
          (reason, detail) = (RefusalReason.Profitability, $"{reserve.Appends} elements in every pass; at most {MaximumAppends} are asked for in front of the loop");
        else if (!this.IsKnownAt(reserve.End, between))
          detail = "the number of elements is not known where the list is made";
        else if (Capacity(reserve) is not { } capacity)
          (reason, detail) = (RefusalReason.Profitability, $"at most {FirstCapacity} elements, for which a list has room after its first");
        else {
          this._capacities[made] = capacity;
          remark(new AppliedRemark(id, site, null, $"'{growth.List.Name}' is made with room for {Text(capacity)} elements"));
          return;
        }
      }

      remark(new RefusedRemark(id, site, reason, $"'{growth.List.Name}': {detail}"));
    }

    /// <summary>
    /// Whether a number in front of the loop is the same, and there as surely, where the list is made: its variables are
    /// declared before and not written since. What may throw or reads memory passes only declarations of pure values,
    /// behind which the condition of the loop computes it anyway.
    /// </summary>
    private bool IsKnownAt(IrExpr end, IReadOnlyList<IrStmt> between) {
      var named = IrTree.Nodes(end).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
      if (between.Any(statement => statement is IrDeclare { Local: var declared } && named.Contains(declared) || named.Any(local => LoopCounters.Writes(statement, local))))
        return false;

      return IrTree.Nodes(end).All(this.IsSettled)
        || between.All(statement => statement is IrDeclare { Initializer: var value } && (value is null or IrCollection { Op: IrCollectionOp.ListNew, Arguments: [] } || IrPurity.IsPure(value)));
    }

    /// <summary>Whether a part of a number can neither throw nor be changed by anything but an assignment.</summary>
    private bool IsSettled(IrExpr part) => part switch {
      IrConst or IrConstRef or IrConvert or IrIntrinsic { Op: IrIntrinsicOp.Max or IrIntrinsicOp.Min } => true,
      IrLocalRef reference => !this._captured.Contains(reference.Local),
      _ => false
    };

    /// <summary>The number of elements as an <c>i32</c> that cannot overflow, or <see langword="null"/> for so few that a capacity saves nothing.</summary>
    private static IrExpr? Capacity(ListReserve reserve) {
      var (end, step, appends) = (reserve.End, reserve.Step, reserve.Appends);
      if (end is IrConst { Value: var last }) {
        var count = (last + step - 1) / step * appends;
        return count > FirstCapacity ? Number(count) : null;
      }

      // The product, and a number an i32 does not hold, are what may overflow.
      if (reserve.IsFromOutside || appends > 1 || IrOperators.Maximum(end.Type) > int.MaxValue)
        end = new IrIntrinsic(IrIntrinsicOp.Min, end.Type, [end, new IrConst(end.Type, MaximumFromOutside)]);
      if (end.Type != IrType.I32)
        end = new IrConvert(IrType.I32, end);
      if (step > 1)
        end = new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Divide, end, Number(step)), Number(1));
      return appends > 1 ? new IrBinary(IrBinaryOp.Multiply, end, Number(appends)) : end;
    }

    /// <summary>A capacity as the report names it.</summary>
    private static string Text(IrExpr value) => value switch {
      IrConst constant => constant.Value.ToString(CultureInfo.InvariantCulture),
      IrLocalRef reference => reference.Local.Name,
      IrConvert convert => $"({convert.Type}){Text(convert.Operand)}",
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var left, var right] } nearer => $"{(nearer.Op == IrIntrinsicOp.Min ? "min" : "max")}({Text(left)}, {Text(right)})",
      IrBinary { Op: IrBinaryOp.Multiply, Left: IrBinary left } product => $"({Text(left)}) * {Text(product.Right)}",
      IrBinary binary => $"{Text(binary.Left)} {(binary.Op == IrBinaryOp.Multiply ? "*" : binary.Op == IrBinaryOp.Divide ? "/" : "+")} {Text(binary.Right)}",
      IrFieldLoad load => $"{Text(load.Target)}.{load.Field.Name}",
      _ when ListReserves.Measured(value) is { } sequence => $"{Text(sequence)}.length",
      IrConstRef known => known.Constant.Name,
      IrGlobalRef global => global.Global.Name,
      _ => value.Type.ToString()
    };

    private static IrConst Number(long value) => new(IrType.I32, value);

    private IrBlock Made(IrBlock block) => new([.. block.Statements.Select(this.Made)]);

    private IrStmt Made(IrStmt statement) => statement switch {
      IrDeclare { Initializer: IrCollection list } declare when this._capacities.TryGetValue(declare, out var capacity) => declare with { Initializer = list with { Arguments = [capacity] } },
      IrBlock block => this.Made(block),
      IrAlternativeStmt => statement,
      _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(this.Made)]),
      _ => statement
    };

  }

}
