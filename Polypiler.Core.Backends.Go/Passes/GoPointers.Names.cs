using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

internal sealed partial class GoPointers {

  /// <summary>
  /// Gives every declaration of a pointer, and of a variable whose address is taken, a name of its own in its function: two
  /// blocks may each declare a <c>p</c>, which are one variable of the IR by its name and its type, and point elsewhere.
  /// </summary>
  private sealed class Names {

    private readonly IrFunction _function;
    private readonly HashSet<string> _taken;
    private readonly HashSet<IrLocal> _declared = [];
    private readonly List<IrLocal> _added = [];

    private Names(IrFunction function) {
      this._function = function;
      this._taken = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The function with its declarations told apart; itself where they are.</summary>
    public static IrFunction Run(IrFunction function) {
      var names = new Names(function);
      var body = names.Block(function.Body, []);
      return names._added.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals, .. names._added] };
    }

    private static bool IsAddressed(IrBlock block, IrLocal local)
      => IrTree.Nodes(block).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef { Local: var owner }] } && owner == local);

    private IrBlock Block(IrBlock block, Dictionary<IrLocal, IrLocal> around) {
      var names = new Dictionary<IrLocal, IrLocal>(around);
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        var expressions = IrTree.Expressions(statement).Select(expression => this.Expression(expression, names)).ToList();
        if (statement is IrDeclare { Local: var local } declare) {
          names.Remove(local);
          if (!this._declared.Add(local) && (local.Type.IsPointer || IsAddressed(block, local)))
            names[local] = this.Fresh(local);

          statements.Add(declare with { Local = names.GetValueOrDefault(local, local), Initializer = expressions.FirstOrDefault() });
          continue;
        }

        var written = statement is IrBlock inner ? this.Block(inner, names) : IrTree.With(statement, expressions, [.. IrTree.Blocks(statement).Select(nested => this.Block(nested, names))]);
        statements.Add(written is IrAssign assign && names.TryGetValue(assign.Local, out var target) ? assign with { Local = target } : written);
      }

      return block with { Statements = statements };
    }

    private IrLocal Fresh(IrLocal local) {
      var number = 2;
      while (!this._taken.Add(local.Name + number))
        ++number;

      var fresh = local with { Name = local.Name + number };
      this._added.Add(fresh);
      return fresh;
    }

    private IrExpr Expression(IrExpr expression, Dictionary<IrLocal, IrLocal> names) => expression switch {
      _ when names.Count == 0 => expression,
      IrLocalRef { Local: var local } reference when names.TryGetValue(local, out var name) => reference with { Local = name, Type = name.Type },
      IrBlockValue value => value with { Body = this.Block(value.Body, names), Value = this.Expression(value.Value, names) },
      _ => IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => this.Expression(operand, names))])
    };

  }

}
