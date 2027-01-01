using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// Lists that only get longer, and those a function makes as long as it is told (#4432).
public sealed partial class GoKnownLengths {

  /// <summary>The lists of a function that something makes longer and nothing shorter, by its name.</summary>
  private readonly Dictionary<string, HashSet<IrLocal>> _growing = new(StringComparer.Ordinal);

  /// <summary>How long what a function returns is, by its name; <see langword="null"/> where its parameters do not say.</summary>
  private readonly Dictionary<string, Size?> _sizes = new(StringComparer.Ordinal);

  /// <summary>The length of an array or a list.</summary>
  /// <param name="Length">An integer, made of the parameters of a function or of what a call passes for them.</param>
  /// <param name="IsExact">Whether it is that long; otherwise it is at least that long.</param>
  /// <param name="IsCount">Whether a loop runs that often to make it: never for a number below 0, and otherwise the length is exact.</param>
  private sealed record Size(IrExpr Length, bool IsExact, bool IsCount = false);

  /// <summary>
  /// The lists only a function itself can name that something makes longer and nothing shorter, but for those made empty:
  /// such a list never has fewer elements than at its start.
  /// </summary>
  private HashSet<IrLocal> GrowingOf(IrFunction function) {
    if (this._growing.TryGetValue(function.Name, out var known))
      return known;

    var statements = Blocks(function.Body).SelectMany(block => block.Statements).Where(statement => statement is not IrBlock).ToList();
    var growing = this._owned.Of(function).Where(list => statements.Any(statement => Given(statement, list) is not (null or IrCollection { Op: IrCollectionOp.ListNew }))).ToHashSet();
    var changed = new HashSet<IrLocal>();
    if (growing.Count > 0)
      foreach (var statement in statements) {
        var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
        foreach (var node in nodes)
          if (this.Resized(node) is IrLocalRef { Local: var list }) {
            changed.Add(list);
            if (!IsGrowth(node))
              growing.Remove(list);
          }

        var named = nodes.OfType<IrLocalRef>().Select(read => read.Local).Where(growing.Contains).ToHashSet();
        if (named.Count == 0)
          continue;

        var changes = this.ChangesOf(function, nodes);
        changed.UnionWith(named.Where(list => changes.Reach(null, list.Type)));
        growing.ExceptWith(named.Where(list => changes.Shorten(list.Type)));
      }

    growing.IntersectWith(changed);
    return this._growing[function.Name] = growing;
  }

  /// <summary>Whether an operation that changes the length of a list makes it longer.</summary>
  private static bool IsGrowth(IrExpr node) => node is IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListInsert };

  /// <summary>What a statement gives a variable; <see langword="null"/> where it gives it nothing.</summary>
  private static IrExpr? Given(IrStmt statement, IrLocal local) => statement switch {
    IrDeclare declaration when declaration.Local == local => declaration.Initializer,
    IrAssign assignment when assignment.Local == local => assignment.Value,
    _ => null
  };

  /// <summary>How long what a call returns is, made of what it passes; <see langword="null"/> where nothing is known.</summary>
  private Size? SizeOf(IrExpr expression) {
    var (name, arguments) = expression switch {
      IrCall call => (call.Function, call.Arguments),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => (call.Method.Function, call.Target is { } target ? [target, .. call.Arguments] : call.Arguments),
      _ => (null, (IReadOnlyList<IrExpr>)[])
    };
    if (name is null || !this._functions.TryGetValue(name, out var function) || function.Parameters.Count != arguments.Count || this.SizeOf(function) is not { } size)
      return null;

    var passed = function.Parameters.Zip(arguments).ToDictionary(pair => pair.First, pair => pair.Second);
    var length = Passed(size.Length);
    return size with { Length = length, IsExact = size.IsExact || (size.IsCount && (length is IrConst { Value: >= 0 } || Measured(length) is not null)) };

    IrExpr Passed(IrExpr node) {
      if (node is IrLocalRef read)
        return passed[read.Local];

      var operands = IrTree.Operands(node);
      return operands.Count == 0 ? this.Integer(node) : IrTree.With(node, [.. operands.Select(Passed)]);
    }
  }

  private Size? SizeOf(IrFunction function) {
    if (!this._sizes.TryGetValue(function.Name, out var known))
      this._sizes[function.Name] = known = this.Made(function);

    return known;
  }

  /// <summary>How long the one array or list is that a function makes and returns, made of its parameters.</summary>
  private Size? Made(IrFunction function) {
    if (!(function.ReturnType.IsList || function.ReturnType.IsArray) || IrTree.Nodes(function.Body).Any(node => node is IrBlockValue))
      return null;

    var statements = Blocks(function.Body).SelectMany(block => block.Statements).ToList();
    if (statements.OfType<IrReturn>().Select(result => (result.Value as IrLocalRef)?.Local).Distinct().ToList() is not [{ } made])
      return null;

    var given = OtherwiseGiven(function);
    given.UnionWith(IrReferences.Bound(function));
    var assigned = TreeDataflow<ValueRange>.Assigned(function.Body).CountBy(local => local).ToDictionary();
    if (function.Parameters.Contains(made) || given.Contains(made) || assigned.GetValueOrDefault(made) != 1 || statements.Select(statement => Given(statement, made)).OfType<IrExpr>().FirstOrDefault() is not { } first
      || (made.Type.IsList && !this._owned.Of(function).Contains(made)))
      return null;

    var size = first switch {
      IrNewArray array => new(array.Length, true),
      IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrNewArray array] } => this.IsChanged(function, made) ? this.GrowingOf(function).Contains(made) ? new(array.Length, false) : null : new(array.Length, true),
      IrCollection { Op: IrCollectionOp.ListNew } => Repeated(function, made) is { } times ? new Size(times, false, true) : null,
      _ => null
    };
    return size is not null && IrTree.Nodes(size.Length).All(IsKept) ? size : null;

    // What is made of the parameters alone is the same for the caller.
    bool IsKept(IrExpr node) => node switch {
      IrLocalRef { Local: var local } => function.Parameters.Contains(local) && !local.IsReference && !given.Contains(local) && !assigned.ContainsKey(local),
      IrConst or IrBinary or IrUnary or IrConvert or IrArrayLength => true,
      _ => this.Integer(node) is IrConst
    };
  }

  /// <summary>Whether anything in a function changes the length of a list of its own.</summary>
  private bool IsChanged(IrFunction function, IrLocal list)
    => Blocks(function.Body).SelectMany(block => block.Statements).Where(statement => statement is not IrBlock).Select(statement => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList())
      .Any(nodes => nodes.Any(node => this.Resized(node) is IrLocalRef read && read.Local == list) || (nodes.Any(node => node is IrLocalRef read && read.Local == list) && this.ChangesOf(function, nodes).Reach(null, list.Type)));

  /// <summary>How often the one loop of a function appends to a new list, <c>for (i = 0; i &lt; n; ++i) list.add(x)</c>; <see langword="null"/> for any other function.</summary>
  private static IrExpr? Repeated(IrFunction function, IrLocal list)
    => Flat(function.Body).ToList() is [
      IrDeclare { Local: var made },
      IrDeclare { Local: var counter, Initializer: IrConst { Value: 0 } },
      IrWhile {
        Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested }, Right: var times },
        Body.Statements: [
          IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef { Local: var grown }, IrNull or IrConst] } },
          IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var before }, Right: IrConst { Value: 1 } } } step
        ]
      },
      IrReturn
    ] && made == list && grown == list && tested == counter && step.Local == counter && before == counter ? times : null;

  /// <summary>The statements of a block, with those of the blocks that only group some of them.</summary>
  private static IEnumerable<IrStmt> Flat(IrBlock block) => block.Statements.SelectMany(statement => statement is IrBlock inner ? Flat(inner) : [statement]);

}
