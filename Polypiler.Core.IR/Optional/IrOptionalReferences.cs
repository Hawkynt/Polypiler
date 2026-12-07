using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Optional references written as the references that may be <c>null</c> (#1756), for a backend whose
/// absent reference is the <c>null</c> it already writes: an optional of an array, a list, a string, an
/// object or a function value becomes the reference itself, none <see cref="IrNull"/>, some the
/// reference, <see cref="IrIsNone"/> an <see cref="IrIsNull"/>, the value of it the reference and
/// <c>x ?? f</c> a conditional on <see cref="IrIsNull"/> that evaluates <c>x</c> once, through a
/// temporary where it is no variable. A map has no <c>null</c>, so its optional stays.
/// </summary>
public static class IrOptionalReferences {

  /// <summary>The module with every optional of a reference the predicate names written as that reference.</summary>
  /// <param name="module">The module.</param>
  /// <param name="lowered">Which references, each <see cref="IrType.IsNullable"/>, the backend writes as themselves.</param>
  /// <returns>The module; the same one where no optional is lowered.</returns>
  public static IrModule ToNullable(IrModule module, Func<IrType, bool> lowered) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(lowered);
    bool Lowers(IrType type) => type.Underlying is { IsNullable: true } held && lowered(held);
    if (!module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
      .Concat(IrTree.Nodes(function.Body).Select(node => node.Type))).Concat(module.Globals.Select(global => global.Type)).Any(type => Mentions(type, Lowers)))
      return module;

    IrType Type(IrType type) => Lowers(type) ? Type(type.Underlying!)
      : type.Signature is { } signature ? IrType.Function(new IrFunctionType([.. signature.Parameters.Select(Type)], Type(signature.Result)))
      : type.Element is { } element && type.Kind is IrTypeKind.Array or IrTypeKind.List ? (type.IsList ? IrType.List(Type(element)) : IrType.Array(Type(element)))
      : type.Element is { } value && type.Kind == IrTypeKind.Map ? IrType.Map(Type(type.Key!), Type(value), type.Order)
      : type;

    var temporaries = new List<IrLocal>();
    IrExpr After(IrExpr expression) => expression switch {
      IrNone none when !none.Type.IsOptional => new IrNull(none.Type),
      IrSome some when Lowers(some.Type) => some.Value,
      IrIsNone test when !test.Value.Type.IsOptional => new IrIsNull(test.Value),
      IrUnwrap unwrap when !unwrap.Value.Type.IsOptional => unwrap.Value,
      IrCoalesce coalesce when !coalesce.Value.Type.IsOptional => Coalesced(coalesce, temporaries),
      IrLambda lambda => Claimed(lambda, temporaries),
      _ => expression
    };

    var rewriter = new IrGenerics.Rewriter(Type, name => name, _ => null) { After = After };
    // A global starts as none; an array or a string global needs the null that is its none written out.
    var globals = module.Globals.ToDictionary(global => global, global => {
      var type = Type(global.Type);
      return global with {
        Type = type,
        Initializer = global.Initializer is { } initializer ? rewriter.Expression(initializer) : type.IsArray || type.IsString ? new IrNull(type) : null
      };
    });
    rewriter.Globals = globals;
    var functions = new List<IrFunction>();
    foreach (var function in module.Functions) {
      temporaries.Clear();
      var written = rewriter.Function(function);
      functions.Add(temporaries.Count == 0 ? written : written with {
        Locals = [.. written.Locals, .. temporaries],
        Body = new IrBlock([.. temporaries.Select(local => (IrStmt)new IrDeclare(local, null)), .. written.Body.Statements])
      });
    }

    return module with { Functions = functions, Globals = [.. module.Globals.Select(global => globals[global])] };
  }

  /// <summary>Whether a type is, or holds, an optional the predicate lowers.</summary>
  private static bool Mentions(IrType type, Func<IrType, bool> lowers)
    => lowers(type) || type.Signature is { } signature && (signature.Parameters.Any(parameter => Mentions(parameter, lowers)) || Mentions(signature.Result, lowers))
      || type.Element is { } element && Mentions(element, lowers) || type.Key is { } key && Mentions(key, lowers);

  /// <summary><c>x ?? f</c> of a reference: <c>x == null ? f : x</c>, a variable read twice, any other value bound to a temporary first.</summary>
  private static IrExpr Coalesced(IrCoalesce coalesce, List<IrLocal> temporaries) {
    if (coalesce.Value is IrLocalRef or IrGlobalRef or IrNull)
      return new IrConditional(new IrIsNull(coalesce.Value), coalesce.Fallback, coalesce.Value);

    var temporary = new IrLocal($"$held{temporaries.Count}", coalesce.Value.Type);
    temporaries.Add(temporary);
    return new IrConditional(new IrIsNull(new IrBind(temporary, coalesce.Value)), coalesce.Fallback, new IrLocalRef(temporary));
  }

  /// <summary>A lambda with the temporaries its body binds declared as its own; the function keeps the rest.</summary>
  internal static IrLambda Claimed(IrLambda lambda, List<IrLocal> temporaries) {
    var bound = IrTree.Nodes(lambda.Body).OfType<IrBind>().Select(bind => bind.Local).ToHashSet(ReferenceEqualityComparer.Instance);
    var own = temporaries.Where(bound.Contains).ToList();
    if (own.Count == 0)
      return lambda;

    temporaries.RemoveAll(own.Contains);
    return lambda with {
      Locals = [.. lambda.Locals, .. own],
      Body = new IrBlock([.. own.Select(local => (IrStmt)new IrDeclare(local, null)), .. lambda.Body.Statements])
    };
  }

}
