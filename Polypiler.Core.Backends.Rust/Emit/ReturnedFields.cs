using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A method that gives back an array field of its object on every path, <c>r() { this.n++; return this.keep; }</c>, called directly
/// where the caller writes the result (#4119): the call runs as a statement of its own - a variant of the method that gives back
/// nothing, or no call at all of a getter that only gives the field back - then the field of the receiver is read where
/// the result was, so the write reaches the field JavaScript and .NET share with the caller. The emitter gives the field's array a
/// copy where a method returns it; read again as the field, the caller writes the field's own vector, or through a variable that
/// names it (#2549).
/// <list type="bullet">
/// <item><c>d.r()[i] = v</c> becomes <c>d.r(); d.keep[i] = v</c> where the position and the value call nothing and step nothing,
/// which could give the field another array between the call and the write;</item>
/// <item><c>d.r().fill(x)</c> likewise, of a fill and a clear, also of a view of the result, whose other operands call nothing;</item>
/// <item><c>const l = d.r()</c> becomes <c>d.r(); const l = d.keep</c> where the function writes <c>l</c> in place.</item>
/// </list>
/// The receiver is a variable, and the call's arguments neither bind nor step anything, so the receiver after the call is the one
/// the call ran on. Any other write of such a result stays refused (#4086).
/// </summary>
internal static class ReturnedFields {

  /// <summary>The module with such calls split from the writes of their results.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var returned = new Dictionary<string, IrField>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
      if (Returned(function) is { } field)
        returned[function.Name] = field;
    if (returned.Count == 0)
      return module;

    var calls = new Calls(returned, module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal));
    var changed = false;
    var functions = module.Functions.Select(function => {
      var written = WrittenLocals(function.Body);
      var body = Block(function.Body, calls, written);
      if (ReferenceEquals(body, function.Body))
        return function;

      changed = true;
      return function with { Body = body };
    }).ToList();
    return changed ? module with { Functions = [.. functions, .. calls.Variants.Values] } : module;
  }

  /// <summary>The methods that give back a field, the module's functions by name, and the variants of those called for their effects alone.</summary>
  private sealed class Calls(Dictionary<string, IrField> returned, Dictionary<string, IrFunction> functions) {

    /// <summary>The field each such method gives back.</summary>
    public Dictionary<string, IrField> Returned { get; } = returned;

    /// <summary>The variants made so far, by the name of the method they are made of.</summary>
    public Dictionary<string, IrFunction> Variants { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The call run for its effects alone, whose result nobody reads: none at all of a getter that only gives the field back,
    /// <c>r() { return this.keep; }</c>; otherwise a call of the method's variant that gives back nothing, so the field's array is
    /// not copied to be dropped.
    /// </summary>
    public IrStmt[] Effects(IrExpr call) {
      var (function, arguments) = call switch {
        IrMethodCall method => (method.Method.Function, (IReadOnlyList<IrExpr>)[method.Target!, .. method.Arguments]),
        IrCall direct => (direct.Function, direct.Arguments),
        _ => throw new ArgumentException("no call of a method that gives back a field", nameof(call))
      };
      var callee = functions[function];
      if (callee.Body.Statements is [IrReturn])
        return [];

      if (!this.Variants.TryGetValue(function, out var variant)) {
        variant = callee with { Name = function + "$effects", IsPublic = false, ReturnType = IrType.Void, Body = Returning(callee.Body) };
        this.Variants[function] = variant;
      }

      return [new IrExprStmt(new IrCall(variant.Name, IrType.Void, arguments))];
    }

    /// <summary>A block whose returns give back nothing, in it and in the blocks of its statements: the field each read is no effect.</summary>
    private static IrBlock Returning(IrBlock block) => block with {
      Statements = [.. block.Statements.Select(statement => statement switch {
        IrReturn => new IrReturn(null),
        IrBlock nested => Returning(nested),
        _ => IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Returning)]) : statement
      })]
    };
  }

  /// <summary>The array field a method gives back on every path, of its first parameter, which it never assigns; otherwise <see langword="null"/>.</summary>
  private static IrField? Returned(IrFunction function) {
    if (function.Parameters.Count == 0 || !function.Parameters[0].Type.IsObject || !function.ReturnType.IsArray)
      return null;

    var self = function.Parameters[0];
    var statements = Statements(function.Body).ToList();
    if (statements.Any(statement => statement is IrAssign { Local: var assigned } && ReferenceEquals(assigned, self)))
      return null;

    var results = statements.OfType<IrReturn>().ToList();
    if (results.Count == 0 || results.Any(result => result.Value is not IrFieldLoad { Target: IrLocalRef { Local: var target } } || !ReferenceEquals(((IrLocalRef)((IrFieldLoad)result.Value).Target).Local, self)))
      return null;

    var fields = results.Select(result => ((IrFieldLoad)result.Value!).Field).Distinct().ToList();
    return fields.Count == 1 && fields[0].Type.IsArray ? fields[0] : null;
  }

  /// <summary>Every statement of a block and of the blocks in it.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block) {
    foreach (var statement in block.Statements) {
      yield return statement;
      foreach (var inner in IrTree.Blocks(statement).SelectMany(Statements))
        yield return inner;
    }
  }

  /// <summary>The variables a function writes in place: an element stored, a fill or a clear.</summary>
  private static HashSet<IrLocal> WrittenLocals(IrBlock body) {
    var written = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
    foreach (var statement in Statements(body)) {
      if (statement is IrStore { Array: IrLocalRef { Local: var stored } })
        written.Add(stored);
      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
        if (node is IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.ViewFill, Arguments: [var target, ..] } && Viewed(target) is IrLocalRef { Local: var filled })
          written.Add(filled);
    }
    return written;
  }

  /// <summary>A block with such calls split, in it and in the blocks of its statements; the block itself where it has none.</summary>
  private static IrBlock Block(IrBlock block, Calls calls, HashSet<IrLocal> written) {
    var statements = new List<IrStmt>(block.Statements.Count);
    var changed = false;
    foreach (var statement in block.Statements) {
      if (Split(statement, calls, written) is { } split) {
        changed = true;
        statements.AddRange(split);
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      var inner = statement is IrBlock nested ? [Block(nested, calls, written)] : blocks.Select(each => Block(each, calls, written)).ToList();
      if (inner.Where((rewritten, index) => !ReferenceEquals(rewritten, blocks[index])).Any()) {
        changed = true;
        statements.Add(statement is IrBlock ? inner[0] : IrTree.With(statement, IrTree.Expressions(statement), inner));
      } else {
        statements.Add(statement);
      }
    }

    return changed ? block with { Statements = statements } : block;
  }

  /// <summary>The call as a statement, then the statement with the field read where its result was; <see langword="null"/> for any other statement.</summary>
  private static IrStmt[]? Split(IrStmt statement, Calls calls, HashSet<IrLocal> written) {
    switch (statement) {
      case IrStore { Array: var array, Index: var index, Value: var value } when Field(array, calls.Returned) is { } field && Quiet(index) && Quiet(value):
        return [.. calls.Effects(array), new IrStore(field, index, value)];
      case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.ViewFill, Arguments.Count: > 0 } fill }
        when Field(Viewed(fill.Arguments[0]), calls.Returned) is { } field && fill.Arguments.Skip(1).All(Quiet): {
        // The fill of a view of the result, d.r().fill(x) of JavaScript, fills the view of the field.
        var target = fill.Arguments[0] is IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view ? view with { Arguments = [field, .. view.Arguments.Skip(1)] } : (IrExpr)field;
        return [.. calls.Effects(Viewed(fill.Arguments[0])), new IrExprStmt(fill with { Arguments = [target, .. fill.Arguments.Skip(1)] })];
      }
      case IrDeclare { Local: var local, Initializer: { } initial } when written.Contains(local) && Field(initial, calls.Returned) is { } field:
        return [.. calls.Effects(initial), new IrDeclare(local, field)];
      default:
        return null;
    }
  }

  /// <summary>The field a direct call of such a method on a variable gives back, read from the variable; otherwise <see langword="null"/>.</summary>
  private static IrFieldLoad? Field(IrExpr value, Dictionary<string, IrField> returned) {
    string? function = null;
    IrLocalRef? receiver = null;
    IEnumerable<IrExpr> arguments = [];
    if (value is IrMethodCall { Kind: IrMethodCallKind.Direct, Target: IrLocalRef target } method)
      (function, receiver, arguments) = (method.Method.Function, target, method.Arguments);
    else if (value is IrCall { Arguments.Count: > 0 } call && call.Arguments[0] is IrLocalRef first)
      (function, receiver, arguments) = (call.Function, first, call.Arguments.Skip(1));
    return function is not null && receiver is not null && returned.TryGetValue(function, out var field) && arguments.SelectMany(IrTree.Nodes).All(node => node is not (IrBind or IrStep))
      ? new IrFieldLoad(receiver, field) : null;
  }

  /// <summary>The array a view is made of, <c>ViewOf(a)</c>; any other operand itself.</summary>
  private static IrExpr Viewed(IrExpr operand) => operand is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments.Count: > 0 } view ? view.Arguments[0] : operand;

  /// <summary>Whether an operand calls, makes, binds and steps nothing: it cannot give the field another array.</summary>
  private static bool Quiet(IrExpr operand) => IrTree.Nodes(operand).All(node => node is not (IrCall or IrMethodCall or IrInvoke or IrNew or IrBind or IrStep));

}
