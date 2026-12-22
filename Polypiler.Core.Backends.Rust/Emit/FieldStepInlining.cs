using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The calls of a function that steps a field of the object it is given and yields the value, the form the JavaScript
/// frontend gives <c>this.buffer[this.position++]</c> (#1407), inlined where they are a statement of their own (#2563):
/// <c>const t = $step0(this);</c> becomes <c>const v1 = this.position; this.position = v1 + 1; const t = v1;</c>.
/// The step then touches the one field it steps, where the call took the object whole: a variable that names another
/// field's array, <c>this.buffer</c>, may live across it. Only a function of the stepper's form - the field read, the
/// value stepped by one and stored, and the old value or the new one returned - and only a call given a variable.
/// </summary>
internal static class FieldStepInlining {

  /// <summary>The module with the calls of its field steppers inlined where they are a statement of their own.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var steppers = module.Functions.Where(IsStepper).ToDictionary(function => function.Name, StringComparer.Ordinal);
    if (steppers.Count == 0)
      return module;

    return module with { Functions = [.. module.Functions.Select(function => Inlined(function, steppers))] };
  }

  /// <summary>Whether a function is <c>v = o.f; w = v ± 1; o.f = w; return v</c> or <c>return w</c>.</summary>
  private static bool IsStepper(IrFunction function)
    => function is { IsAsync: false, Parameters: [{ Type.IsObject: true } owner] }
      && function.Body.Statements is [
        IrDeclare { Local: var before, Initializer: IrFieldLoad { Target: IrLocalRef { Local: var read }, Field: var field } },
        IrDeclare { Local: var after, Initializer: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef { Local: var stepped }, Right: IrConst } },
        IrFieldStore { Target: IrLocalRef { Local: var written }, Field: var stored, Value: IrLocalRef { Local: var value } },
        IrReturn { Value: IrLocalRef { Local: var returned } }]
      && ReferenceEquals(read, owner) && ReferenceEquals(written, owner) && ReferenceEquals(stepped, before) && ReferenceEquals(value, after)
      && stored == field && (ReferenceEquals(returned, before) || ReferenceEquals(returned, after));

  private static IrFunction Inlined(IrFunction function, Dictionary<string, IrFunction> steppers) {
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
        var (call, rest) = statement switch {
          IrDeclare { Local: var local, Initializer: IrCall found } => (found, (Func<IrExpr, IrStmt>?)(value => new IrDeclare(local, value))),
          IrAssign { Local: var local, Value: IrCall found } => (found, value => new IrAssign(local, value)),
          IrExprStmt { Expression: IrCall found } => (found, null),
          _ => ((IrCall?)null, null)
        };
        if (call is { Arguments: [IrLocalRef target] } && steppers.TryGetValue(call.Function, out var stepper) && !ReferenceEquals(stepper, function)) {
          var body = stepper.Body.Statements;
          var load = (IrFieldLoad)((IrDeclare)body[0]).Initializer!;
          var step = (IrBinary)((IrDeclare)body[1]).Initializer!;
          var old = Fresh(((IrDeclare)body[0]).Local);
          var next = step with { Left = new IrLocalRef(old) };
          statements.Add(new IrDeclare(old, load with { Target = target }));
          statements.Add(new IrFieldStore(target, load.Field, next));
          if (rest is not null)
            statements.Add(rest(ReferenceEquals(((IrReturn)body[3]).Value is IrLocalRef { Local: var result } ? result : null, ((IrDeclare)body[0]).Local) ? new IrLocalRef(old) : next));
          continue;
        }

        var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        statements.Add(blocks.Count == 0 ? statement
          : statement is IrBlock inner ? Block(inner)
          : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]));
      }

      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    var rewritten = Block(function.Body);
    return added.Count == 0 ? function : function with { Body = rewritten, Locals = [.. function.Locals, .. added] };
  }

}
