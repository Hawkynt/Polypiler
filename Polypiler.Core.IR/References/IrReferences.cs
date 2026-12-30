using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>How a variable holds its value (ADR 0013).</summary>
public enum IrLocalMode {

  /// <summary>A value of its own: every parameter and local of the IR before references.</summary>
  Value,

  /// <summary>A reference to a place, read and written through it: a parameter passed by reference, or a reference local.</summary>
  Ref,

  /// <summary>A parameter passed by reference that the function writes before it reads it and before it returns.</summary>
  Out,

  /// <summary>A reference to a place that is only read: a parameter passed by read-only reference, or a read-only reference local.</summary>
  In

}

/// <summary>
/// A place turned into a reference (ADR 0013): the argument for a parameter passed by reference, or the
/// initializer of the declaration of a reference local. It is no value and stands nowhere else.
/// </summary>
/// <param name="Place">
/// The place: a variable that is no reference, a global, an element of an array or of a view that writes, a
/// field, an element of a list, or <see cref="IrRefLoad"/> of another reference, which passes that one on. Its
/// operands - the array and the index, the object - are evaluated once, when the reference is bound.
/// </param>
public sealed record IrRef(IrExpr Place) : IrExpr(Place.Type);

/// <summary>Reads the place a reference names.</summary>
/// <param name="Reference">A parameter passed by reference or a reference local.</param>
public sealed record IrRefLoad(IrLocal Reference) : IrExpr(Reference.Type);

/// <summary>Writes the place a reference names.</summary>
/// <param name="Reference">A parameter passed by <see cref="IrLocalMode.Ref"/> or <see cref="IrLocalMode.Out"/>, or a reference local that is not read-only.</param>
/// <param name="Value">The value written.</param>
public sealed record IrRefStore(IrLocal Reference, IrExpr Value) : IrStmt;

/// <summary>The references to storage of the IR (ADR 0013): which expressions are places, and which functions use references.</summary>
public static class IrReferences {

  /// <summary>Whether an expression names a place a reference can be bound to.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>
  /// <see langword="true"/> for a variable that is no reference, a global, an element of an array or of a view
  /// that writes (#3873), a field of an object or of a place, an element of a list and a read through a reference.
  /// </returns>
  public static bool IsPlace(IrExpr expression) => expression switch {
    IrLocalRef reference => !reference.Local.IsReference,
    IrGlobalRef => true,
    IrArrayLoad load => load.Array is not IrConstRef && (load.Array.Type.IsArray || load.Array.Type.Kind == IrTypeKind.Span),
    IrFieldLoad load => load.Target.Type.IsObject || IsPlace(load.Target),
    IrCollection { Op: IrCollectionOp.ListGet } => true,
    IrRefLoad => true,
    _ => false
  };

  /// <summary>The variable a place is part of: the variable itself, the struct variable a field of it is in, or the reference a place passes on.</summary>
  /// <param name="place">A place, <see cref="IsPlace"/>.</param>
  /// <returns>The variable, or <see langword="null"/> for a place in a global, an array, a view, an object or a list.</returns>
  public static IrLocal? Root(IrExpr place) => place switch {
    IrLocalRef reference => reference.Local,
    IrRefLoad reference => reference.Reference,
    IrFieldLoad { Target.Type.IsObject: false } load => Root(load.Target),
    _ => null
  };

  /// <summary>Whether a function uses references: a parameter or a local that is one, or a node that binds, reads or writes one.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when anything of the function is a reference.</returns>
  public static bool Uses(IrFunction function)
    => function.Parameters.Concat(function.Locals).Any(local => local.IsReference)
      || IrTree.Nodes(function.Body).Any(node => node is IrRef or IrRefLoad || node is IrLambda lambda && lambda.Parameters.Concat(lambda.Locals).Any(local => local.IsReference))
      || Statements(function.Body).Any(statement => statement is IrRefStore);

  /// <summary>The functions of a module that use references, for a backend that writes none and refuses them by name.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names of the functions, in the order of the module.</returns>
  public static IReadOnlyList<string> Of(IrModule module) => [.. module.Functions.Where(Uses).Select(function => function.Name)];

  /// <summary>The variables of the caller a call passes by reference: each is read and may be written by the call.</summary>
  /// <param name="expression">An expression.</param>
  /// <returns>The variables the references bound in the expression are part of, lambdas included.</returns>
  public static IEnumerable<IrLocal> Passed(IrExpr expression)
    => IrTree.Nodes(expression).OfType<IrRef>().Select(reference => Root(reference.Place)).OfType<IrLocal>();

  /// <summary>
  /// The variables of a function no pass may treat as a value of its own: the references - parameters and
  /// reference locals - and every variable whose reference the function passes or binds, which a call or a
  /// write through a reference may change where no assignment of it stands.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <returns>The variables, those of its lambdas included.</returns>
  public static HashSet<IrLocal> Bound(IrFunction function) {
    var bound = function.Parameters.Concat(function.Locals).Where(local => local.IsReference).ToHashSet();
    foreach (var lambda in IrTree.Nodes(function.Body).OfType<IrLambda>())
      bound.UnionWith(lambda.Locals.Where(local => local.IsReference));

    bound.UnionWith(function.Body.Statements.SelectMany(IrTree.Nodes).SelectMany(Passed));
    return bound;
  }

  /// <summary>Every statement of a block, nested ones included, in pre-order.</summary>
  internal static IEnumerable<IrStmt> Statements(IrBlock block) {
    foreach (var statement in block.Statements) {
      yield return statement;
      foreach (var inner in (statement is IrBlock nested ? [nested] : IrTree.Blocks(statement)).SelectMany(Statements))
        yield return inner;
    }
  }

}
