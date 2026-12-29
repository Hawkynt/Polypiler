using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A call of a function that gives back the collection it is given on every path, made for its change alone,
/// <c>reverse(tail);</c> - the library's <c>Array.prototype.reverse</c> is one (#2625, compression/ans.js): the variable
/// is given the result, <c>tail = reverse(tail);</c>. The result is the collection itself, so the variable holds what
/// it held, and the Rust function, which takes such a collection by value and hands it back, moves it in and out where
/// the variable is read again after the call. Only of a variable of the function given to a function of the module that
/// is no member and no function value, whose every return gives that one parameter back and which never assigns it.
/// </summary>
internal static class GivenBackCalls {

  /// <summary>The module with the calls made for the change of the collection they give back assigned to its variable.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).ToHashSet(StringComparer.Ordinal);
    var values = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function).ToHashSet(StringComparer.Ordinal);
    var given = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => !members.Contains(function.Name) && !values.Contains(function.Name))) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      var returns = statements.OfType<IrReturn>().ToList();
      var index = function.Parameters.ToList().FindIndex(parameter => parameter.Type.IsCollection
        && returns.Count > 0 && returns.All(returned => returned.Value is IrLocalRef { Local: var back } && ReferenceEquals(back, parameter))
        && !statements.Any(statement => statement is IrAssign { Local: var assigned } && ReferenceEquals(assigned, parameter)));
      if (index >= 0)
        given[function.Name] = index;
    }

    if (given.Count == 0)
      return module;

    var functions = module.Functions.Select(function => function with { Body = Block(function.Body, function, given) }).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First.Body, pair.Second.Body)) ? module : module with { Functions = functions };
  }

  private static IrBlock Block(IrBlock block, IrFunction function, IReadOnlyDictionary<string, int> given) {
    var statements = block.Statements.Select(statement => {
      if (statement is IrExprStmt { Expression: IrCall call } && given.TryGetValue(call.Function, out var index) && index < call.Arguments.Count
          && call.Arguments[index] is IrLocalRef { Local: var local } && !function.Parameters.Contains(local) && local.Type == call.Type)
        return new IrAssign(local, call);

      var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
      return blocks.Count == 0 ? statement
        : statement is IrBlock inner ? Block(inner, function, given)
        : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => Block(inner, function, given))]);
    }).ToList();

    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

}
