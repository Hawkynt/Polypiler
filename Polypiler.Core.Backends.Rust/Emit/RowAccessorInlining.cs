using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The calls of a function that only picks a row of a list a field of its object holds, inlined where a variable is
/// declared with them (#2563): <c>const probs = this._subCoder(position, prevByte);</c> of
/// <c>_subCoder(p, b) { const index = …; return this.coders[index]; }</c> becomes
/// <c>const index1 = …; const probs = this.coders[index1];</c>. The variable then names the row where the list holds
/// it, which writes through it reach, as they do in .NET; a call would hand back a copy. Only a function whose
/// statements are declarations of numbers made of its parameters, constants and fields that hold numbers, followed by
/// the return of the row - functions of numbers only, such as OpCodes.Shl32, called on the way -, and only a call whose arguments are variables, constants or numbers computed of them, which nothing changes in between.
/// </summary>
internal static class RowAccessorInlining {

  /// <summary>The module with the calls of its row accessors inlined where variables are declared with them.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var numeric = module.Functions.Where(function => function.ReturnType.IsNumeric && function.Parameters.All(parameter => parameter.Type.IsNumeric || parameter.Type == IrType.Bool))
      .Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var accessors = module.Functions.Where(function => IsAccessor(function, numeric)).ToDictionary(function => function.Name, StringComparer.Ordinal);
    if (accessors.Count == 0)
      return module;

    return module with { Functions = [.. module.Functions.Select(function => Inlined(function, accessors))] };
  }

  /// <summary>Whether a function only picks a row of a list a field of its first parameter holds.</summary>
  private static bool IsAccessor(IrFunction function, HashSet<string> numeric) {
    if (function.IsAsync || function.Parameters.Count == 0 || !function.Parameters[0].Type.IsObject || !function.ReturnType.IsArray
        || function.Body.Statements.Count == 0
        || function.Body.Statements[^1] is not IrReturn { Value: IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrFieldLoad { Target: IrLocalRef { Local: var owner } }, var index] } }
        || owner.Name != function.Parameters[0].Name)
      return false;

    var declarations = function.Body.Statements.Take(function.Body.Statements.Count - 1);

    // A reference may hold another instance of the variable it names, which its name tells: a function's names are its own.
    var known = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var statement in declarations) {
      if (statement is not IrDeclare { Local: var local, Initializer: { } value } || !local.Type.IsNumeric || !Pure(value, known, numeric))
        return false;

      known.Add(local.Name);
    }

    return Pure(index, known, numeric);
  }

  /// <summary>Whether an expression only reads the variables given, constants and the number fields of an object, and computes with them, also through functions of numbers.</summary>
  private static bool Pure(IrExpr expression, HashSet<string> known, HashSet<string> numeric) => IrTree.Nodes(expression).All(node => node switch {
    IrCall call => numeric.Contains(call.Function),
    IrLocalRef { Local: var local } => known.Contains(local.Name),
    IrFieldLoad { Target: IrLocalRef, Type.IsNumeric: true } => true,
    IrConst or IrBinary or IrUnary or IrConvert => true,
    IrIntrinsic intrinsic => !intrinsic.Type.IsArray && !intrinsic.Type.IsCollection && !intrinsic.Type.IsString,
    _ => false
  });

  private static IrFunction Inlined(IrFunction function, Dictionary<string, IrFunction> accessors) {
    var added = new List<IrLocal>();
    var taken = function.Locals.Concat(function.Parameters).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    IrLocal Fresh(IrLocal local) {
      for (var index = 1; ; ++index) {
        var name = local.Name + index.ToString(CultureInfo.InvariantCulture);
        if (taken.Add(name)) {
          var fresh = new IrLocal(name, local.Type);
          added.Add(fresh);
          return fresh;
        }
      }
    }

    IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (statement is IrDeclare { Local: var target, Initializer: { } value } && Called(value) is var (name, arguments) && accessors.TryGetValue(name, out var accessor)
            && !ReferenceEquals(accessor, function) && arguments.All(argument => argument is IrLocalRef or IrConst || IrTree.Nodes(argument).All(node => node is IrLocalRef { Type.IsNumeric: true } or IrConst or IrConvert or IrBinary or IrUnary or IrIntrinsic { Type.IsNumeric: true }))) {
          statements.AddRange(Expanded(target, arguments, accessor, Fresh));
          continue;
        }

        var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        statements.Add(blocks.Count == 0 ? statement
          : statement is IrBlock inner ? Block(inner)
          : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]));
      }

      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    var body = Block(function.Body);
    return added.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals, .. added] };
  }

  /// <summary>The function a call runs and what it is given, the object first; <see langword="null"/> for anything but a call that names what it runs.</summary>
  private static (string Function, IReadOnlyList<IrExpr> Arguments)? Called(IrExpr value) => value switch {
    IrCall call => (call.Function, call.Arguments),
    IrMethodCall { Kind: IrMethodCallKind.Direct, Target: { } target } call => (call.Method.Function, [target, .. call.Arguments]),
    _ => null
  };

  /// <summary>The statements of an accessor's body with its parameters the call's arguments and its variables new ones, the row given the declared variable.</summary>
  private static IEnumerable<IrStmt> Expanded(IrLocal target, IReadOnlyList<IrExpr> arguments, IrFunction accessor, Func<IrLocal, IrLocal> fresh) {
    var map = new Dictionary<string, IrExpr>(StringComparer.Ordinal);
    for (var index = 0; index < accessor.Parameters.Count; ++index)
      map[accessor.Parameters[index].Name] = arguments[index];
    IrExpr Substituted(IrExpr expression) => AliasSpecialization.Rewrite(new IrBlock([new IrExprStmt(expression)]),
      node => node is IrLocalRef { Local: var local } && map.TryGetValue(local.Name, out var value) ? value : node).Statements[0] is IrExprStmt { Expression: var rewritten } ? rewritten : expression;

    foreach (var statement in accessor.Body.Statements) {
      switch (statement) {
        case IrDeclare { Local: var local, Initializer: { } value }:
          var made = fresh(local);
          yield return new IrDeclare(made, Substituted(value));
          map[local.Name] = new IrLocalRef(made);
          break;
        case IrReturn { Value: { } row }:
          yield return new IrDeclare(target, Substituted(row));
          break;
      }
    }
  }

}
