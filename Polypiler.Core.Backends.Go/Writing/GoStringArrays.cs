using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// New arrays of strings (#3123). No string of the IR is none, so it makes no array of them without its
/// elements: a frontend calls a function that fills a list with empty strings and copies it. A <c>string</c>
/// of Go is empty until it is given another value, so <c>make</c> gives what the function gives.
/// </summary>
internal static class GoStringArrays {

  /// <summary>
  /// The module with every call of such a function as an <see cref="IrNewArray"/> of strings, which holds empty
  /// ones for the writer and which no verified module has, and without the function where nothing else names it.
  /// </summary>
  /// <param name="module">The module, verified.</param>
  /// <returns>The module to write.</returns>
  public static IrModule Restore(IrModule module) {
    var makers = module.Functions.Select(function => (function.Name, Count: CountOf(function))).Where(maker => maker.Count is not null).ToDictionary(maker => maker.Name, maker => maker.Count!.Value);
    if (makers.Count == 0)
      return module;

    IrExpr Expression(IrExpr expression) => expression switch {
      IrCall { Arguments: [var length] } call when makers.TryGetValue(call.Function, out var count) && (count < 0 || length is IrConst)
        => new IrNewArray(call.Type, count < 0 ? Length(Expression(length)) : new IrConst(IrType.I32, count)) { Origins = call.Origins },
      IrLambda lambda => lambda with { Body = Block(lambda.Body) },
      IrBlockValue block => new IrBlockValue(Block(block.Body), Expression(block.Value)) { Origins = block.Origins },
      _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(Expression)]),
      _ => expression
    };
    IrStmt Statement(IrStmt statement) => statement is IrBlock block
      ? Block(block)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(Block)]);
    IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(Statement)] };

    static IEnumerable<string> Called(IEnumerable<IrExpr> nodes) => nodes.OfType<IrCall>().Select(call => call.Function);
    static IEnumerable<string> Named(IEnumerable<IrExpr> nodes) => nodes.OfType<IrFunctionRef>().Select(reference => reference.Function);
    // The reads of a global name it as itself, so its first value stays as it is, and a function it calls as well.
    var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
    var functions = module.Functions.Select(function => Called(IrTree.Nodes(function.Body)).Any(makers.ContainsKey) ? function with { Body = Block(function.Body) } : function).ToList();
    var kept = Called(initial).Concat(Named(initial)).Concat(functions.SelectMany(function => IrTree.Nodes(function.Body) is var nodes ? Named(nodes).Concat(Called(nodes)) : [])).ToHashSet();
    return module with { Functions = [.. functions.Where(function => !makers.ContainsKey(function.Name) || function.IsPublic || kept.Contains(function.Name))] };
  }

  /// <summary>
  /// How many empty strings a function gives and does nothing else: -1 for as many as its parameter says, a
  /// number where every call gives one and the optimizer has unrolled the loop, <see langword="null"/> for any other function.
  /// </summary>
  private static int? CountOf(IrFunction function) {
    if (function.Parameters is not [{ Type: var given } count] || given != IrType.I32
      || function.Body.Statements is not [IrDeclare { Local: var list, Initializer: IrCollection { Op: IrCollectionOp.ListNew } }, .., IrReturn { Value: IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [IrLocalRef { Local: var copied }] } }]
      || copied != list)
      return null;

    bool Adds(IrStmt statement) => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef { Local: var filled }, IrStrConst { Value: "" }] } } && filled == list;
    var filling = function.Body.Statements.Skip(1).SkipLast(1).ToList();
    if (filling is [IrDeclare { Local: var at, Initializer: IrConst { Value: 0 } }, IrWhile { Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var counted }, Right: IrLocalRef { Local: var bound } }, Body.Statements: [var add, IrAssign { Local: var stepped } step] }]
      && step.Value is IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var before }, Right: IrConst { Value: 1 } }
      && counted == at && stepped == at && before == at && bound == count && Adds(add))
      return -1;

    return filling.All(Adds) ? filling.Count : null;
  }

  /// <summary>A length as the function takes it: one below zero gives an array without elements, where <c>make</c> panics.</summary>
  private static IrExpr Length(IrExpr length) => IsNeverNegative(length) ? length : new IrIntrinsic(IrIntrinsicOp.Max, length.Type, [length, new IrConst(length.Type, 0)]);

  private static bool IsNeverNegative(IrExpr length) => length switch {
    IrConst { Value: >= 0 } or IrArrayLength => true,
    IrConvert { Contract: IrConversion.Trap, Operand.Type: { IsInteger: true, IsSigned: false } } => true,
    IrConvert { Contract: IrConversion.Trap, Operand: IrConvert inner } => IsNeverNegative(inner),
    _ => false
  };

}
