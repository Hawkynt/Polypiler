using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // What the body of a checked loop may change (#4439): .NET's loop traps at the step behind a change, by a count
  // a slice does not have. Where no step comes behind one, Go's loop is the same.
  private sealed partial class Writer {

    /// <summary>
    /// What the function values of a number of parameters run, <see langword="null"/> where one may come from outside
    /// the module. The number stands for the type: a conversion between two delegate types keeps it.
    /// </summary>
    private readonly Dictionary<int, IReadOnlyList<IrBlock>?> _run = [];

    /// <summary>What a call of a function value may run, or <see langword="null"/> where that is not known.</summary>
    private IReadOnlyList<IrBlock>? RunBy(IrInvoke invoke) {
      var count = invoke.Arguments.Count;
      if (!this._run.TryGetValue(count, out var bodies))
        this._run[count] = bodies = this.ComesFromOutside(count) ? null : this.BodiesOf(count);

      return bodies;
    }

    /// <summary>
    /// Whether a caller of the package can hand a function of a number of parameters in: to a public function, a
    /// method or a constructor, into a field or a global, or into a function such a one is given or gives.
    /// </summary>
    private bool ComesFromOutside(int count) {
      var methods = this._module.Types.SelectMany(type => type is IrClassType @class ? @class.Functions : type is IrInterfaceType contract ? contract.Functions : []).ToHashSet(StringComparer.Ordinal);
      return this._module.Functions.Where(function => function.IsPublic || methods.Contains(function.Name)).SelectMany(function => function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType))
        .Concat(this._module.Types.SelectMany(FieldsOf).Select(field => field.Type))
        .Concat(this._module.Globals.Select(global => global.Type))
        .Any(type => Names(type, count));
    }

    private static IEnumerable<IrField> FieldsOf(IrTypeDeclaration type) => type switch {
      IrClassType @class => @class.Fields,
      IrStructType structure => structure.Fields,
      _ => []
    };

    /// <summary>Whether a type holds a function of a number of parameters, or a value of any type; the fields of a class or a struct are asked by themselves.</summary>
    private static bool Names(IrType? type, int count) => type is not null
      && (type.IsVariant || (type.Signature is { } signature && (signature.Parameters.Count == count || signature.Parameters.Append(signature.Result).Any(part => Names(part, count))))
        || Names(type.Element, count) || Names(type.Key, count) || Names(type.Underlying, count) || (type.UnionType?.Members.Any(member => Names(member, count)) ?? false));

    /// <summary>The bodies of the lambdas, functions and methods of the module that are made a value of a number of parameters; <see langword="null"/> where one has no body here.</summary>
    private IReadOnlyList<IrBlock>? BodiesOf(int count) {
      var bodies = new List<IrBlock>();
      var values = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(this._module.Globals.Where(global => global.Initializer is not null).SelectMany(global => IrTree.Nodes(global.Initializer!)));
      foreach (var value in values.Where(value => value.Type.Signature?.Parameters.Count == count)) {
        switch (value) {
          case IrLambda lambda:
            bodies.Add(lambda.Body);
            break;
          case IrFunctionRef { Function: var name } when this._byName.TryGetValue(name, out var function):
            bodies.Add(function.Body);
            break;
          // Of a virtual method any override may be bound: nothing is known then.
          case IrBoundMethod { Method: { IsVirtual: false } method } when this._byName.TryGetValue(method.Function, out var function):
            bodies.Add(function.Body);
            break;
          case IrFunctionRef or IrBoundMethod:
            return null;
        }
      }

      return bodies;
    }

    /// <summary>
    /// Whether a step of a loop may come behind a change of a list or a map of a type in its body. A body that waits
    /// for its consumer is changed beside the loop as well, and no jump of its own leaves then. None does where only the function itself has the collection.
    /// </summary>
    private bool MayChangeBeforeAStep(IrForEachCollection loop, bool elements)
      => !this._apart.IsOutOfReach(loop) && this.Beside(loop, () => this.MayChange(loop.Body, loop.Collection.Type, elements, true) && (IrSequences.Suspends(loop.Body) || this.StepsBehindAChange(loop.Body.Statements, loop.Collection.Type, elements)));

    private bool StepsBehindAChange(IReadOnlyList<IrStmt> statements, IrType type, bool elements) {
      for (var index = 0; index < statements.Count; ++index) {
        var statement = statements[index];
        if (!this.MayChange(IrTree.Nodes(statement), type, elements, true))
          continue;

        if (Leaves([.. statements.Skip(index)]))
          return false;

        if (statement is not IrIf choice || this.MayChange(IrTree.Nodes(choice.Condition), type, elements, true)
          || this.StepsBehindAChange(choice.Then.Statements, type, elements) || (choice.Else is { } other && this.StepsBehindAChange(other.Statements, type, elements)))
          return true;
      }

      return false;
    }

    /// <summary>Whether statements end the loop they stand in: the last one jumps out of it, and none before it goes to the next step or catches a trap.</summary>
    private static bool Leaves(IReadOnlyList<IrStmt> statements)
      => statements[^1] is IrBreak or IrReturn or IrThrow && !statements.SelectMany(statement => IrTreeStatements(new IrBlock([statement]))).Any(statement => statement is IrContinue or IrTry);

  }

}
