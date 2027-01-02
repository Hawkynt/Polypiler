using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Which array parameters every caller takes back into the variable it passes, <c>x = f(.., x)</c>, so that the vector is
/// moved in and out (#3165). A move parts the variable from whatever else holds its array, which .NET and JavaScript share,
/// so the variable has to be the only holder: nothing but null, a new array and such calls is given to it, and neither the
/// caller nor the function gives its array to another variable, a field, a collection or a closure.
/// </summary>
internal static class MovedArrays {

  /// <summary>Whether every call of a function gives its result back to the variable it passes at a position, the only holder of its array.</summary>
  /// <param name="function">The function.</param>
  /// <param name="index">The position of the array parameter.</param>
  /// <param name="functions">The functions of the module, by name.</param>
  public static bool GivenBack(IrFunction function, int index, IReadOnlyDictionary<string, IrFunction> functions) {
    var parameter = function.Parameters[index];
    if (parameter.IsReference || ArrayOwnership.Statements(function.Body).Any(statement => statement is IrAssign assign && assign.Local == parameter)
        || !Keeps(function.Body, Holders(function.Body, parameter), true, functions, []))
      return false;

    var called = false;
    foreach (var caller in functions.Values) {
      if (IrTree.Nodes(caller.Body).Any(node => node is IrFunctionRef reference && reference.Function == function.Name))
        return false;

      var calls = IrTree.Nodes(caller.Body).OfType<IrCall>().Count(call => call.Function == function.Name);
      if (calls == 0)
        continue;

      var given = ArrayOwnership.Statements(caller.Body).OfType<IrAssign>().Where(assign => assign.Value is IrCall call && call.Function == function.Name).ToList();
      if (given.Count != calls || !given.All(assign => IsSoleHolder(caller, assign, index, functions)))
        return false;

      called = true;
    }

    return called;
  }

  /// <summary>Whether the variable a call is given back to is the one it passes, and the only holder of its array wherever the caller runs.</summary>
  private static bool IsSoleHolder(IrFunction caller, IrAssign given, int index, IReadOnlyDictionary<string, IrFunction> functions) {
    var local = given.Local;
    var call = (IrCall)given.Value;
    if (index >= call.Arguments.Count || call.Arguments[index] is not IrLocalRef { Local: var passed } || passed != local || caller.Parameters.Contains(local)
        || call.Arguments.Where((_, position) => position != index).Any(other => Names(other, local)))
      return false;

    var statements = ArrayOwnership.Statements(caller.Body).ToList();
    // An exception of the function leaves the variable without its array, which a handler, or what follows it, would still read.
    if (statements.OfType<IrTry>().Any(attempt => Within(attempt).Contains(given, ReferenceEqualityComparer.Instance)
        && !Within(attempt).Any(statement => statement is IrDeclare declare && declare.Local == local)))
      return false;

    return statements.All(statement => statement switch {
      IrDeclare { Initializer: { } value } declare when declare.Local == local => IsNew(value),
      IrAssign assign when assign.Local == local => IsNew(assign.Value) || assign.Value is IrCall other && other.Function == call.Function,
      _ => true
    }) && Keeps(caller.Body, [local], true, functions, [(call.Function, index)]);
  }

  private static List<IrStmt> Within(IrStmt statement) => [.. IrTree.Blocks(statement).SelectMany(ArrayOwnership.Statements)];

  /// <summary>Whether a value is an array nothing else holds yet, or none.</summary>
  private static bool IsNew(IrExpr value) => value switch {
    IrNull or IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListCopyToArray } => true,
    IrConditional choice => IsNew(choice.WhenTrue) && IsNew(choice.WhenFalse),
    _ => false
  };

  private static bool Names(IrExpr expression, IrLocal local) => IrTree.Nodes(expression).Any(node => node is IrLocalRef reference && reference.Local == local);

  /// <summary>The parameter, and the variables of the function given its array.</summary>
  private static HashSet<IrLocal> Holders(IrBlock body, IrLocal parameter) {
    var holders = new HashSet<IrLocal> { parameter };
    bool Gives(IrExpr value) => value switch {
      IrLocalRef reference => holders.Contains(reference.Local),
      IrConditional choice => Gives(choice.WhenTrue) || Gives(choice.WhenFalse),
      _ => false
    };
    for (var grown = true; grown;) {
      grown = false;
      foreach (var statement in ArrayOwnership.Statements(body))
        grown |= statement switch {
          IrDeclare { Initializer: { } value } declare => Gives(value) && holders.Add(declare.Local),
          IrAssign assign => Gives(assign.Value) && holders.Add(assign.Local),
          _ => false
        };
    }

    return holders;
  }

  /// <summary>
  /// Whether a body gives the array its holders hold to nothing but them: it reads, writes and measures the elements, tests the
  /// array for null, returns it where <paramref name="returned"/>, and hands it to functions that do no more, or at a position of <paramref name="seen"/>.
  /// </summary>
  private static bool Keeps(IrBlock body, HashSet<IrLocal> holders, bool returned, IReadOnlyDictionary<string, IrFunction> functions, HashSet<(string Function, int Index)> seen) {
    bool Lends(string name, int index) {
      if (!functions.TryGetValue(name, out var target) || index >= target.Parameters.Count)
        return false;
      return !seen.Add((name, index)) || Keeps(target.Body, [target.Parameters[index]], false, functions, seen);
    }

    // held: whether the array itself may stand here.
    bool Free(IrExpr expression, bool held) => expression switch {
      IrLocalRef reference => held || !holders.Contains(reference.Local),
      IrArrayLoad load => Free(load.Array, true) && Free(load.Index, false),
      IrArrayLength length => Free(length.Array, true),
      IrIsNull test => Free(test.Value, true),
      IrReferenceEquals { Left: IrNull } equality => Free(equality.Right, true),
      IrReferenceEquals { Right: IrNull } equality => Free(equality.Left, true),
      IrConditional choice => Free(choice.Condition, false) && Free(choice.WhenTrue, held) && Free(choice.WhenFalse, held),
      IrCall call => call.Arguments.Select((argument, index) => argument is IrLocalRef reference && holders.Contains(reference.Local) ? Lends(call.Function, index) : Free(argument, false)).All(free => free),
      IrLambda or IrBlockValue => !holders.Any(holder => Names(expression, holder)),
      _ => IrTree.Operands(expression).All(operand => Free(operand, false))
    };

    return ArrayOwnership.Statements(body).All(statement => statement switch {
      IrDeclare { Initializer: { } value } declare => Free(value, holders.Contains(declare.Local)),
      IrAssign assign => Free(assign.Value, holders.Contains(assign.Local)),
      IrReturn { Value: { } value } => Free(value, returned),
      IrStore store => Free(store.Array, true) && Free(store.Index, false) && Free(store.Value, false),
      _ => IrTree.Expressions(statement).All(expression => Free(expression, false))
    });
  }

}
