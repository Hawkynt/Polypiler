using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A function that only makes an exception of the library, <c>function unknownGroup(s) { return new Error('..' + s); }</c>,
/// thrown wherever it is called, <c>throw unknownGroup(selector)</c> (asymmetric/diffie-hellman.js, #3798): a crate has no exception
/// value to hand back, but it has the throw of a new one. Each throw takes the function's construction, its parameters standing for
/// the call's arguments, and the function goes - also one the module exports, as a function of a script is (FunctionCollector),
/// since no Rust signature gives an exception out; the crate's header names such an export as a caveat. Only where that changes nothing: every argument of every call gives its value and
/// does nothing else and cannot trap (a variable, a constant, their text, a concatenation of them), so reading it once, twice or
/// never is the same, and the function is called nowhere else and is no method, global initializer or value.
/// </summary>
internal static class ErrorMakers {

  /// <summary>The module with the throws of such functions' calls as throws of their constructions, and without the functions.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function)))
      .ToHashSet(StringComparer.Ordinal);
    var makers = module.Functions.Where(function => !function.IsAsync && !methods.Contains(function.Name) && Made(function) is not null)
      .ToDictionary(function => function.Name, StringComparer.Ordinal);
    if (makers.Count == 0)
      return module;

    // A maker named anywhere but as the whole exception of a throw, or with an argument that may do something, stays.
    foreach (var function in module.Functions) {
      var thrown = Throws(function.Body).Select(thrown => thrown.Exception).OfType<IrCall>().Where(call => makers.ContainsKey(call.Function)).ToHashSet(ReferenceEqualityComparer.Instance);
      foreach (var node in IrTree.Nodes(function.Body)) {
        var named = node switch {
          IrCall call when !thrown.Contains(call) || !call.Arguments.All(Plain) => call.Function,
          IrFunctionRef reference => reference.Function,
          _ => null
        };
        if (named is not null)
          makers.Remove(named);
      }
    }

    // A global made with one keeps it too.
    foreach (var call in module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).OfType<IrCall>())
      makers.Remove(call.Function);

    if (makers.Count == 0)
      return module;

    var functions = module.Functions.Where(function => !makers.ContainsKey(function.Name)).Select(function => {
      var body = Block(function.Body, makers);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    // An exported maker is not lost without a word: the crate's header names it (#3783 makes such notes PLY1108).
    var dropped = makers.Values.Where(maker => maker.IsPublic)
      .Select(maker => $"the exported function '{maker.Name}' is not written, as it only makes an exception and no Rust signature gives one out; each throw of its call throws that exception in place");
    return module with { Functions = functions, Caveats = [.. module.Caveats, .. dropped] };
  }

  /// <summary>The construction a function gives back as its only statement: a new exception of the library; <see langword="null"/> for any other body.</summary>
  private static IrNew? Made(IrFunction function)
    => function.Body.Statements is [IrReturn { Value: IrNew { Type.ClassType: { IsLibrary: true } type } made }] && IrExceptionClass.IsException(type) ? made : null;

  /// <summary>The throws of a block, those of its nested blocks included and those inside the bodies of lambdas left out.</summary>
  private static IEnumerable<IrThrow> Throws(IrBlock block) {
    foreach (var statement in block.Statements) {
      if (statement is IrThrow thrown)
        yield return thrown;
      foreach (var inner in (statement is IrBlock nested ? [nested] : IrTree.Blocks(statement)).SelectMany(Throws))
        yield return inner;
    }
  }

  /// <summary>Whether an argument gives its value and nothing else and cannot trap: variables, constants, their text and its concatenations.</summary>
  private static bool Plain(IrExpr argument) => IrTree.Nodes(argument).All(node => node is IrLocalRef or IrConst or IrStrConst or IrNull
    or IrIntrinsic { Op: IrIntrinsicOp.StrConcat or IrIntrinsicOp.FormatEcma or IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatBoolEcma or IrIntrinsicOp.FormatBoolDotNet });

  /// <summary>A block with each throw of a maker's call a throw of its construction, in it and in the blocks of its statements; the block itself where it has none.</summary>
  private static IrBlock Block(IrBlock block, Dictionary<string, IrFunction> makers) {
    var statements = new List<IrStmt>(block.Statements.Count);
    var changed = false;
    foreach (var statement in block.Statements) {
      if (statement is IrThrow { Exception: IrCall call } && makers.TryGetValue(call.Function, out var maker)) {
        var arguments = maker.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second);
        statements.Add(new IrThrow(Substitute(Made(maker)!, arguments)));
        changed = true;
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      var inner = statement is IrBlock nested ? [Block(nested, makers)] : blocks.Select(nested => Block(nested, makers)).ToList();
      if (inner.Where((rewritten, index) => !ReferenceEquals(rewritten, statement is IrBlock ? statement : blocks[index])).Any()) {
        changed = true;
        statements.Add(statement is IrBlock ? inner[0] : IrTree.With(statement, IrTree.Expressions(statement), inner));
      } else {
        statements.Add(statement);
      }
    }

    return changed ? block with { Statements = statements } : block;
  }

  /// <summary>An expression with each parameter it reads replaced by its argument.</summary>
  private static IrExpr Substitute(IrExpr expression, Dictionary<IrLocal, IrExpr> arguments)
    => expression is IrLocalRef reference && arguments.TryGetValue(reference.Local, out var argument) ? argument
      : IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => Substitute(operand, arguments))]);

}
