using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Places that are given their own value (#4870): O0001 makes <c>x = x</c> of <c>x = x &amp; 0xFFFFFFFF</c>, also where the mask
/// is a parameter every call gives the same value. It changes nothing, and clang++ warns of it for a variable and for a
/// field of <c>this</c> (-Wself-assign, -Wself-assign-field). An element and a field of another object stay: they may trap.
/// </summary>
internal sealed class CppIdleAssignments : CppMapper {

  /// <summary>The object the method is called on, which is always there.</summary>
  private readonly IrLocal? _receiver;

  private CppIdleAssignments(IrLocal? receiver) => this._receiver = receiver;

  /// <summary>The module without the assignments of a place to itself.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))).ToHashSet(StringComparer.Ordinal);
    var functions = module.Functions.Select(function => {
      var idle = new CppIdleAssignments(members.Contains(function.Name) ? function.Parameters[0] : null);
      return IrBodies.Statements(function.Body).Concat(IrTree.Nodes(function.Body).Select(BodyOf).OfType<IrBlock>().SelectMany(IrBodies.Statements)).Any(idle.IsIdle) ? function with { Body = idle.Block(function.Body) } : function;
    }).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrBlock? BodyOf(IrExpr node) => node switch {
    IrLambda lambda => lambda.Body,
    IrBlockValue value => value.Body,
    _ => null
  };

  private bool IsIdle(IrStmt statement) => statement switch {
    IrAssign { Local: var local, Value: IrLocalRef { Local: var read } } => read == local,
    IrRefStore { Reference: var reference, Value: IrRefLoad { Reference: var read } } => read == reference,
    // A volatile store releases.
    IrGlobalAssign { Global: { IsVolatile: false } global, Value: IrGlobalRef { Global: var read } } => read.Name == global.Name,
    IrFieldStore { Field: { IsVolatile: false } field, Target: IrLocalRef { Local: var holder }, Value: IrFieldLoad { Field: var read, Target: IrLocalRef { Local: var other } } } => read == field && other == holder && holder == this._receiver,
    _ => false
  };

  protected override IrBlock Block(IrBlock block) {
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements.Where(statement => !this.IsIdle(statement))) {
      var written = this.Statement(statement);
      // A choice that is empty now was one of such assignments; its condition stays where it does something.
      if (!(written is IrIf { Then.Statements: [], Else: null or { Statements: [] }, Condition: var condition } && IrTree.Blocks(statement).Any(branch => branch.Statements.Count > 0) && IrPurity.IsPure(condition)))
        statements.Add(written);
    }

    return new(statements) { Origins = block.Origins };
  }

  // What a closure takes with it is what it still names.
  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) is var written && written is IrLambda lambda
    ? lambda with { Captures = IrLambda.Of(lambda.Parameters, lambda.ReturnType, lambda.Locals, lambda.Body).Captures }
    : written;

}
