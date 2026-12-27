using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The resource scopes of a module (<see cref="IrUsing"/>, #3653) as the declaration and the <c>try</c> they mean
/// (<see cref="IrUsing.Lowered"/>), in front of everything else the backend does, and what of a <c>finally</c> block
/// Go's <c>defer</c> says as one call.
/// </summary>
internal static class GoResourceScopes {

  /// <summary>The module without resource scopes in the bodies of its functions and of the closures in them.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Lower(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return module.Functions.Any(function => Has(function.Body))
      ? module with { Functions = [.. module.Functions.Select(function => Has(function.Body) ? function with { Body = Block(function.Body) } : function)] }
      : module;
  }

  private static bool Has(IrStmt statement) => statement switch {
    IrUsing => true,
    IrBlock block => block.Statements.Any(Has),
    _ => IrTree.Blocks(statement).Any(Has) || IrTree.Expressions(statement).Any(Has)
  };

  private static bool Has(IrExpr expression) => expression switch {
    IrLambda lambda => Has(lambda.Body),
    IrBlockValue block => Has(block.Body) || Has(block.Value),
    _ => IrTree.Operands(expression).Any(Has)
  };

  private static IrBlock Block(IrBlock block) => new([.. block.Statements.Select(Statement)]);

  private static IrStmt Statement(IrStmt statement) => statement switch {
    IrUsing scope => Block(scope.Lowered()),
    IrBlock block => Block(block),
    _ when Has(statement) => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(Block)]),
    _ => statement
  };

  private static IrExpr Expression(IrExpr expression) => expression switch {
    IrLambda lambda => lambda with { Body = Block(lambda.Body) },
    IrBlockValue block => new IrBlockValue(Block(block.Body), Expression(block.Value)),
    _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(Expression)]),
    _ => expression
  };

  /// <summary>The call a <c>finally</c> block consists of.</summary>
  /// <param name="Call">The call of a method without parameters of an object.</param>
  /// <param name="Resource">The local that holds the object.</param>
  /// <param name="Held">The test that the local holds one, or <see langword="null"/> where the block makes none.</param>
  public sealed record Cleanup(IrMethodCall Call, IrLocal Resource, IrExpr? Held);

  /// <summary>The call a block consists of, <c>r.Close();</c> or <c>if (r != null) r.Close();</c>; <see langword="null"/> for any other block.</summary>
  /// <param name="final">The block, that of a <c>finally</c>.</param>
  /// <returns>The call.</returns>
  public static Cleanup? CleanupOf(IrBlock final) => final.Statements switch {
    [IrIf { Condition: IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrReferenceEquals { Left: IrLocalRef tested, Right: IrNull } } held, Then: var then, Else: null }]
      when CleanupOf(then) is { Held: null } call && call.Resource == tested.Local => call with { Held = held },
    [IrExprStmt { Expression: IrMethodCall { Target: IrLocalRef { Local: { Type.IsObject: true } resource }, Arguments.Count: 0 } call }] => new Cleanup(call, resource, null),
    _ => null
  };

  /// <summary>The <c>try</c> of a block that acquires a resource, holds it for that <c>try</c> and is nothing else; <see langword="null"/> for any other block.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The <c>try</c>.</returns>
  public static IrTry? ScopeOf(IrBlock block)
    => block.Statements is [IrDeclare { Local: var resource }, IrTry { Finally: { } final } attempt] && CleanupOf(final)?.Resource == resource ? attempt : null;

}
