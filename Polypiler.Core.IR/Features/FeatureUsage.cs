using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.Types.Features;

namespace Polypiler.Core.IR.Features;

/// <summary>
/// The object-model features a module uses (#150), computed from its IR and never declared: a feature
/// is reported only when a node of its kind, or a shape attribute that means it, is in the module.
/// The IR is the tree IR of ADR 0009, which has no opcode table, so the node kinds and attributes are
/// mapped here, each to a constant of <see cref="FeatureNames"/>:
/// <list type="bullet">
/// <item><c>class</c>: an object created (<see cref="IrNew"/>).</item>
/// <item><c>inheritance</c>, <c>abstract-class</c>: a class of the module with a base class, an abstract class.</item>
/// <item><c>virtual-dispatch</c>, <c>interface-dispatch</c>: a virtual call, a call of an interface method.</item>
/// <item><c>generic-type</c>: a function that is an instantiation of a generic definition.</item>
/// <item><c>closure</c>: a lambda.</item>
/// <item><c>pattern-matching</c>: a type test.</item>
/// <item><c>tagged-union</c>: a value of a closed tagged union made, tested or read.</item>
/// <item><c>dynamic-type</c>: a value of the dynamic type made, tested or read.</item>
/// <item><c>static-storage</c>: a global of the module.</item>
/// <item><c>exception-hierarchy</c>, <c>exception-filter</c>, <c>finally</c>: a catch clause, one with a filter, a finally block.</item>
/// <item><c>resource-scope</c>: a using scope.</item>
/// <item><c>generator</c>: a yield of an iterator function.</item>
/// <item><c>async-await</c>: an async function, an await or an async value the IR makes.</item>
/// </list>
/// </summary>
public static class FeatureUsage {

  /// <summary>The features a module uses, in ordinal order.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names; empty for a module that uses none.</returns>
  public static ImmutableSortedSet<string> Collect(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var used = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
    if (module.Globals.Count > 0)
      used.Add(FeatureNames.StaticStorage);
    foreach (var type in module.Types.OfType<IrClassType>()) {
      if (type.Base is not null)
        used.Add(FeatureNames.Inheritance);
      if (type.IsAbstract)
        used.Add(FeatureNames.AbstractClass);
    }

    foreach (var function in module.Functions) {
      if (function.IsAsync)
        used.Add(FeatureNames.AsyncAwait);
      if (function.Origin is not null)
        used.Add(FeatureNames.GenericType);
      Statements(function.Body, used);
    }

    return used.ToImmutable();
  }

  private static void Statements(IrStmt statement, ISet<string> used) {
    switch (statement) {
      case IrYield or IrYieldFrom or IrYieldBreak:
        used.Add(FeatureNames.Generator);
        break;
      case IrTry attempt:
        if (attempt.Finally is not null)
          used.Add(FeatureNames.Finally);
        if (attempt.Catches.Count > 0)
          used.Add(FeatureNames.ExceptionHierarchy);
        if (attempt.Catches.Any(clause => clause.Filter is not null))
          used.Add(FeatureNames.ExceptionFilter);
        break;
      case IrUsing:
        used.Add(FeatureNames.ResourceScope);
        break;
    }

    // Operands rather than IrTree.Nodes, which also yields the nodes of a lambda's body: that body is
    // walked as statements, once, where the lambda is met.
    var pending = new Stack<IrExpr>(IrTree.Expressions(statement));
    while (pending.Count > 0) {
      var node = pending.Pop();
      Expression(node, used);
      foreach (var operand in IrTree.Operands(node))
        pending.Push(operand);
    }

    var inner = statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements);
    foreach (var nested in inner)
      Statements(nested, used);
  }

  private static void Expression(IrExpr expression, ISet<string> used) {
    switch (expression) {
      case IrNew:
        used.Add(FeatureNames.Class);
        break;
      case IrMethodCall { Kind: IrMethodCallKind.Virtual }:
        used.Add(FeatureNames.VirtualDispatch);
        break;
      case IrMethodCall { Kind: IrMethodCallKind.Interface }:
        used.Add(FeatureNames.InterfaceDispatch);
        break;
      case IrLambda lambda:
        used.Add(FeatureNames.Closure);
        Statements(lambda.Body, used);
        break;
      case IrTypeTest:
        used.Add(FeatureNames.PatternMatching);
        break;
      case IrUnionOf or IrUnionTagOf or IrUnionValue:
        used.Add(FeatureNames.TaggedUnion);
        break;
      case IrVariantOf or IrVariantTagOf or IrVariantValue:
        used.Add(FeatureNames.DynamicType);
        break;
      case IrAwait or IrAsync:
        used.Add(FeatureNames.AsyncAwait);
        break;
    }
  }

}
