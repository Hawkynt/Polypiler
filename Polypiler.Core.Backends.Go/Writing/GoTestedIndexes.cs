using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The reads and writes of lists and arrays whose index a test in front of them keeps inside (#4456):
/// <c>if (i &lt; 0 || i &gt;= count(l)) throw …;</c>, as one condition or as two. Such an operation cannot panic, so
/// a clause for an index out of range need not ask of which class it would be. What a test said of variables holds
/// up to a write of one of them, and up to anything that may change the length of a list or runs other code.
/// </summary>
internal sealed class GoTestedIndexes {

  /// <summary>What is known of a variable: not negative, below the length of what <paramref name="Holder"/> holds, or that length itself.</summary>
  private sealed record Fact(Knowledge Known, IrLocal Local, IrLocal? Holder = null);

  private enum Knowledge { NotNegative, Below, Length }

  private readonly HashSet<IrExpr> _reads = new(ReferenceEqualityComparer.Instance);

  private readonly HashSet<IrStore> _stores = new(ReferenceEqualityComparer.Instance);

  /// <summary>Finds the operations of a function.</summary>
  /// <param name="body">The body of the function.</param>
  public GoTestedIndexes(IrBlock body) => this.Block(body, []);

  /// <summary>Whether the index of a read, or of an operation of a list, is inside.</summary>
  public bool IsInside(IrExpr operation) => this._reads.Contains(operation);

  /// <summary>Whether the index of a write of an array is inside.</summary>
  public bool IsInside(IrStore store) => this._stores.Contains(store);

  private void Block(IrBlock block, IReadOnlyList<Fact> known) {
    foreach (var statement in block.Statements) {
      if (statement is IrBlock inner)
        this.Block(inner, known);

      var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
      var disturbing = nodes.Where(Disturbs).ToList();
      var there = Without(known, Stepped(nodes));
      // What a loop asks it asks again behind its body. The one operation a statement is comes behind its operands.
      var isLoop = statement is not (IrBlock or IrIf) && IrTree.Blocks(statement).Any();
      if (!isLoop && (disturbing.Count == 0 || (disturbing.Count == 1 && statement is IrExprStmt { Expression: var only } && ReferenceEquals(only, disturbing[0]))))
        this.Operations(statement, nodes, there);

      if (statement is IrIf choice) {
        if (disturbing.Count > 0)
          there = [];
        this.Block(choice.Then, there);
        if (choice.Else is { } otherwise)
          this.Block(otherwise, there);
      } else if (isLoop) {
        foreach (var nested in IrTree.Blocks(statement))
          this.Block(nested, []);
      }

      known = Behind(statement, known);
    }
  }

  /// <summary>Takes down the operations of a statement whose index is inside.</summary>
  private void Operations(IrStmt statement, IEnumerable<IrExpr> nodes, IReadOnlyList<Fact> known) {
    bool Holds(IrExpr holder, IrExpr index) => holder is IrLocalRef { Local: var held } && Variable(index) is { } local
      && (IsUnsigned(local) || known.Contains(new(Knowledge.NotNegative, local))) && known.Contains(new(Knowledge.Below, local, held));

    foreach (var node in nodes)
      if (node is IrArrayLoad load ? Holds(load.Array, load.Index)
          : node is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet or IrCollectionOp.ListRemoveAt, Arguments: [var list, var index, ..] } && Holds(list, index))
        this._reads.Add(node);

    if (statement is IrStore store && Holds(store.Array, store.Index))
      this._stores.Add(store);
  }

  /// <summary>What is known behind a statement.</summary>
  private static IReadOnlyList<Fact> Behind(IrStmt statement, IReadOnlyList<Fact> known) {
    // Behind a branch that leaves only its condition has run.
    if (statement is IrIf { Else: null, Condition: var condition, Then.Statements: [.., IrThrow or IrReturn or IrBreak or IrContinue] }) {
      var asked = IrTree.Nodes(condition).ToList();
      return asked.Any(Disturbs) ? [] : Without([.. known, .. Denied(condition, known)], Stepped(asked));
    }

    var statements = WithNested(statement).ToList();
    var nodes = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).ToList();
    if (nodes.Any(Disturbs) || statements.Any(inner => inner is IrYield or IrYieldFrom or IrUsing or IrRefStore))
      return [];

    var (written, value) = statement switch {
      IrDeclare declaration => (declaration.Local, declaration.Initializer),
      IrAssign assignment => (assignment.Local, assignment.Value),
      _ => default
    };
    var kept = Without(known, [.. statements.Select(inner => inner is IrAssign assigned ? assigned.Local : inner is IrDeclare declared ? declared.Local : null).OfType<IrLocal>(), .. Stepped(nodes)]);
    return value is not null && Measured(value, kept) is { } holder && holder != written ? [.. kept, new(Knowledge.Length, written, holder)] : kept;
  }

  private static IReadOnlyList<Fact> Without(IReadOnlyList<Fact> known, IReadOnlyCollection<IrLocal> written)
    => written.Count == 0 ? known : [.. known.Where(fact => !written.Contains(fact.Local) && (fact.Holder is null || !written.Contains(fact.Holder)))];

  private static IReadOnlyCollection<IrLocal> Stepped(IEnumerable<IrExpr> nodes) => [.. nodes.Select(node => node is IrStep { Target: IrLocalRef stepped } ? stepped.Local : null).OfType<IrLocal>()];

  /// <summary>What holds where a condition does not.</summary>
  private static IEnumerable<Fact> Denied(IrExpr condition, IReadOnlyList<Fact> known) => condition switch {
    IrBinary { Op: IrBinaryOp.LogicalOr } either => Denied(either.Left, known).Concat(Denied(either.Right, known)),
    IrBinary { Op: IrBinaryOp.Less, Right: IrConst { Value: 0 } } below when below.Left.Type.IsSigned && Tested(below.Left) is { } local => [new(Knowledge.NotNegative, local)],
    IrBinary { Op: IrBinaryOp.GreaterOrEqual } above => Below(above, known),
    IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrBinary { Op: IrBinaryOp.Less } below } => Below(below, known),
    _ => []
  };

  private static IEnumerable<Fact> Below(IrBinary compared, IReadOnlyList<Fact> known)
    => Tested(compared.Left) is { } local && Measured(compared.Right, known) is { } holder ? [new(Knowledge.Below, local, holder)] : [];

  /// <summary>The variable whose list or array an expression is the length of.</summary>
  private static IrLocal? Measured(IrExpr length, IReadOnlyList<Fact> known) => length switch {
    IrConvert { Type: { IsInteger: true, Bits: >= 32 } } conversion => Measured(conversion.Operand, known),
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef list] } => list.Local,
    IrArrayLength { Array: IrLocalRef array } => array.Local,
    IrLocalRef { Local: var local } => known.FirstOrDefault(fact => fact.Known == Knowledge.Length && fact.Local == local)?.Holder,
    _ => null
  };

  /// <summary>The variable an index is: one inside a list or an array is the same in every type of 32 bits or more.</summary>
  private static IrLocal? Variable(IrExpr index) => index switch {
    IrLocalRef { Type.IsInteger: true } reference => reference.Local,
    IrConvert { Type: { IsInteger: true, Bits: >= 32 }, Operand: IrLocalRef { Type: { IsInteger: true, Bits: >= 32 } } reference } => reference.Local,
    _ => null
  };

  /// <summary>The variable a test compares: as it is, or in a type in which none of its values comes to lie below a length it is not below itself.</summary>
  private static IrLocal? Tested(IrExpr index) => index is IrConvert { Operand.Type: { IsInteger: true } from } conversion
    && (conversion.Type.Bits < from.Bits || (conversion.Type.Bits == from.Bits && conversion.Type.IsSigned && !from.IsSigned)) ? null : Variable(index);

  private static bool IsUnsigned(IrLocal local) => !local.Type.IsSigned;

  /// <summary>Whether evaluating a node may run code of its own, write a variable out of the walk's sight or change the length of a list.</summary>
  private static bool Disturbs(IrExpr node) => node switch {
    IrCollection operation => IrCollections.Invalidates(operation.Op) && operation.Op != IrCollectionOp.ListSet,
    IrCall or IrMethodCall or IrInvoke or IrForeignCall or IrHost or IrCursor or IrSequence or IrAwait or IrAsync or IrRef or IrBind or IrBlockValue or IrLambda or IrGenericEquals or IrGenericCompare => true,
    IrNew { Constructor.Function: var constructor } => IrExceptionClass.ConstructorOf(constructor) is null,
    _ => false
  };

  private static IEnumerable<IrStmt> WithNested(IrStmt statement)
    => (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(WithNested).Prepend(statement);

}
