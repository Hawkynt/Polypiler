using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The arguments of a call that read an element of an array the call may write, evaluated into a variable before the
/// statement: <c>addTo(x, i, x[j])</c> (block/threefish.js) or <c>this.cut(this.value(this.deck[n]))</c>
/// (classical/solitaire.js). Rust keeps the borrow of a cell an argument reads until the end of the statement, which
/// the call writing the cell would find held. Only where the argument is a scalar and every argument before it is pure
/// or evaluated before the statement as well, so that the order of evaluation stays the one the source has.
/// </summary>
internal static class ArgumentReads {

  /// <summary>The module with the arguments of its calls that read what the call may write evaluated first.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var byName = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var functions = module.Functions.Select(function => Hoisted(function, byName)).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Hoisted(IrFunction function, Dictionary<string, IrFunction> byName) {
    var added = new List<IrLocal>();
    var taken = function.Locals.Concat(function.Parameters).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    IrLocal Fresh(IrType type) {
      for (var index = 1; ; ++index) {
        var name = "argument" + index.ToString(CultureInfo.InvariantCulture);
        if (taken.Add(name)) {
          var fresh = new IrLocal(name, type);
          added.Add(fresh);
          return fresh;
        }
      }
    }

    IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var original in block.Statements) {
        var statement = Nested(original);
        var (call, rest) = statement switch {
          IrDeclare { Local: var local, Initializer: IrCall found } => (found, (Func<IrCall, IrStmt>)(value => new IrDeclare(local, value))),
          IrAssign { Local: var local, Value: IrCall found } => (found, value => new IrAssign(local, value)),
          IrExprStmt { Expression: IrCall found } => (found, value => new IrExprStmt(value)),
          _ => ((IrCall?)null, null!)
        };
        if (call is null || !byName.TryGetValue(call.Function, out var callee) || Last(call, callee, byName) is not { } last) {
          statements.Add(statement);
          continue;
        }

        var arguments = call.Arguments.ToList();
        for (var index = 0; index <= last; ++index) {
          if (IrPurity.IsPure(arguments[index]) && !Reads(call, callee, arguments[index], byName))
            continue;

          var value = Fresh(arguments[index].Type);
          statements.Add(new IrDeclare(value, arguments[index]));
          arguments[index] = new IrLocalRef(value);
        }

        statements.Add(rest(call with { Arguments = arguments }));
      }

      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    IrStmt Nested(IrStmt statement) {
      if (statement is IrBlock inner)
        return Block(inner);

      var blocks = IrTree.Blocks(statement);
      var rebuilt = blocks.Select(Block).ToList();
      return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
    }

    var body = Block(function.Body);
    return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. added] };
  }

  /// <summary>
  /// The last argument to evaluate before the statement: the last that reads an element of an array the call may write;
  /// <see langword="null"/> where none does, or where one of those to evaluate first is no scalar.
  /// </summary>
  private static int? Last(IrCall call, IrFunction callee, Dictionary<string, IrFunction> byName) {
    var last = -1;
    for (var index = 0; index < call.Arguments.Count; ++index)
      if (Reads(call, callee, call.Arguments[index], byName))
        last = index;

    if (last < 0)
      return null;

    for (var index = 0; index <= last; ++index)
      if (call.Arguments[index] is var argument && (!IrPurity.IsPure(argument) || Reads(call, callee, argument, byName)) && !Scalar(argument.Type))
        return null;

    return last;
  }

  private static bool Scalar(IrType type) => type.IsNumeric || type == IrType.Bool;

  /// <summary>Whether an argument reads an element of an array the call may write: a field the callee may reach, or a variable the call is given whole as well.</summary>
  private static bool Reads(IrCall call, IrFunction callee, IrExpr argument, Dictionary<string, IrFunction> byName)
    => IrTree.Nodes(argument).Any(node => Element(node) switch {
      IrFieldLoad { Target: IrLocalRef, Field: var field } => AliasSpecialization.Touches(callee, field, byName, []),
      IrLocalRef { Local: var local } => call.Arguments.Any(other => other is IrLocalRef whole && whole.Local == local),
      _ => false
    });

  /// <summary>The array or list an element read reads from; <see langword="null"/> for any other node.</summary>
  private static IrExpr? Element(IrExpr node) => node switch {
    IrArrayLoad load => load.Array,
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, ..] } => list,
    _ => null
  };

}
