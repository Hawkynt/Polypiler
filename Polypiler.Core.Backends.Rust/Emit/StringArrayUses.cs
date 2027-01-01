using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Whether the arrays of strings of a module can hold <c>Option</c> strings (#3317). The form is one of the type, so every
/// array of strings of the module has to be one the backend writes in it: a variable, parameter, field or result, read, written
/// and measured by its elements, copied out of a list, given by a call or a literal. One in a collection, an array, a view or a
/// function value, a global one, one of <c>split</c>, and one an operation takes as a whole - <c>join</c>, a list made of it -
/// keeps the strings of every array of the module as they are, whose null then traps where it is stored.
/// </summary>
internal static class StringArrayUses {

  private static bool IsStringArray(IrType type) => type is { IsArray: true, Element.IsString: true };

  /// <summary>Whether a type has an array of strings inside it.</summary>
  private static bool Nests(IrType? type) => type is not null
    && (Holds(type.Element) || Holds(type.Key) || Holds(type.Underlying)
      || type.Signature is { } signature && (Holds(signature.Result) || signature.Parameters.Any(Holds))
      || type.UnionType is { } union && union.Members.Any(Holds));

  private static bool Holds(IrType? type) => type is not null && (IsStringArray(type) || Nests(type));

  /// <summary>Whether every array of strings of a module stands where it can hold <c>Option</c> strings.</summary>
  /// <param name="module">The module, its objects lowered to calls.</param>
  public static bool AllowNull(IrModule module) {
    var functions = module.Functions.ToDictionary(function => function.Name, System.StringComparer.Ordinal);

    // whole: whether an array of strings may stand here as a whole.
    bool Free(IrExpr expression, bool whole) {
      if (Nests(expression.Type))
        return false;
      if (IsStringArray(expression.Type) && (!whole || expression is not (IrLocalRef or IrFieldLoad or IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }
          or IrCollection { Op: IrCollectionOp.ListCopyToArray } or IrCall or IrMethodCall or IrNull or IrConditional or IrBind)))
        return false;

      return expression switch {
        // The elements of a constant table are never null.
        IrArrayLoad { Array: IrConstRef } load => Free(load.Index, false),
        IrArrayLength { Array: IrConstRef } => true,
        IrArrayLoad load => Free(load.Array, true) && Free(load.Index, false),
        IrArrayLength length => Free(length.Array, true),
        IrIsNull test => Free(test.Value, true),
        IrReferenceEquals equality => Free(equality.Left, true) && Free(equality.Right, true),
        IrConditional choice => Free(choice.Condition, false) && Free(choice.WhenTrue, whole) && Free(choice.WhenFalse, whole),
        IrBind bind => Free(bind.Value, whole),
        // A generic function takes the elements as its own type.
        IrCall call => call.Arguments.Select((argument, index) => Free(argument, functions.TryGetValue(call.Function, out var target)
          && index < target.Parameters.Count && IsStringArray(target.Parameters[index].Type))).All(free => free),
        IrNew or IrMethodCall => IrTree.Operands(expression).All(operand => Free(operand, true)),
        IrLambda lambda => Body(lambda.Body),
        IrBlockValue value => Body(value.Body) && Free(value.Value, whole),
        _ => IrTree.Operands(expression).All(operand => Free(operand, false))
      };
    }

    bool Body(IrBlock body) => ArrayOwnership.Statements(body).All(statement => statement switch {
      IrDeclare or IrAssign or IrReturn or IrExprStmt => IrTree.Expressions(statement).All(value => Free(value, true)),
      IrStore store => Free(store.Array, true) && Free(store.Index, false) && Free(store.Value, false),
      IrFieldStore store => Free(store.Target, false) && Free(store.Value, true),
      _ => IrTree.Expressions(statement).All(value => Free(value, false))
    });

    return module.Functions.All(function => !Nests(function.ReturnType) && function.Parameters.Concat(function.Locals).All(local => !Nests(local.Type)) && Body(function.Body))
      && module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Concat(module.Types.OfType<IrStructType>().SelectMany(type => type.Fields)).All(field => !Nests(field.Type));
  }

}
