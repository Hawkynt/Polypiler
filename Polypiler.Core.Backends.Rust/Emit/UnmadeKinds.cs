using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Interprocedural;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The branches of a module for kinds of the dynamic type no value of it can have (#4757): the helpers of JavaScript's
/// <c>===</c> and <c>+</c> ask each value whether it is an array, a map, an object or a function, also in a module that
/// makes none. A kind nothing makes is no variant of the crate's enum, so a caller cannot pass one either; a kind the
/// backend writes stays where a caller may give a value of the type, whose variants it then has. The comparison of a tag
/// with such a kind is a constant, what hangs on it goes, and so does a function only that called.
/// </summary>
internal static class UnmadeKinds {

  /// <summary>The module without the branches for kinds nothing makes.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module, itself where every kind it asks for may be there.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    // A branch that goes may have made the last value of another kind.
    while (Pruned(module) is var pruned && !ReferenceEquals(pruned, module))
      module = pruned;
    return module;
  }

  private static IrModule Pruned(IrModule module) {
    var made = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrVariantOf>().Select(node => node.Tag).Append(IrVariantTag.Empty).ToHashSet();
    var given = IsGiven(module);
    bool MayBe(long number) => (IrVariantTag)number is var tag && (made.Contains(tag) || given && VariantKinds.IsWritten(tag) && IrVariants.Tags.Contains(tag));

    var changed = new HashSet<string>(StringComparer.Ordinal);
    var functions = module.Functions.Select(function => {
      var tags = Tags(function);
      var body = new Rewriter(tags, MayBe).Block(function.Body);
      if (ReferenceEquals(body, function.Body))
        return function;

      changed.Add(function.Name);
      return function with { Body = body };
    }).ToList();
    if (changed.Count == 0)
      return module;

    var before = ModuleReachability.Compute(module).LiveFunctions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var shorter = new O0005DeadCode().Run(module with { Functions = functions }, function => changed.Contains(function.Name), (_, _) => { });
    var after = ModuleReachability.Compute(shorter).LiveFunctions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    bool Stays(string name) => after.Contains(name) || !before.Contains(name);
    return shorter with {
      Functions = [.. shorter.Functions.Where(function => Stays(function.Name))],
      Implementations = [.. shorter.Implementations.Where(pair => Stays(pair.Function))]
    };
  }

  /// <summary>Whether code outside the module may give it a value of the dynamic type: in a parameter of an export, or in a field of one of its types.</summary>
  private static bool IsGiven(IrModule module)
    => module.Functions.Where(function => function.IsPublic).SelectMany(function => function.Parameters).Any(parameter => Carries(parameter.Type))
      || module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Concat(module.Types.OfType<IrStructType>().SelectMany(type => type.Fields)).Any(field => Carries(field.Type));

  private static bool Carries(IrType type)
    => type.IsVariant || type.Element is { } element && Carries(element) || type.Key is { } key && Carries(key)
      || type.Signature is { } signature && signature.Parameters.Append(signature.Result).Any(Carries);

  /// <summary>The variables of a function that only ever hold the tag of a value.</summary>
  private static HashSet<IrLocal> Tags(IrFunction function) {
    var given = IrClosures.Within(function.Body).Select(statement => statement switch {
      IrDeclare { Initializer: { } value } declare => (declare.Local, Value: value),
      IrAssign assign => (assign.Local, assign.Value),
      _ => default
    }).Concat(IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => (bind.Local, bind.Value))).Where(pair => pair.Local is not null).ToList();
    return [.. given.GroupBy(pair => pair.Local).Where(group => group.All(pair => pair.Value is IrVariantTagOf) && !function.Parameters.Contains(group.Key)).Select(group => group.Key)];
  }

  private sealed class Rewriter(HashSet<IrLocal> tags, Func<long, bool> mayBe) {

    public IrBlock Block(IrBlock block) {
      var statements = block.Statements.Select(this.Statement).ToList();
      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    private IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock nested)
        return this.Block(nested);

      if (statement is IrSwitch choice && this.IsTag(choice.Value) && choice.Sections.Any(section => section.Labels.Any(label => !mayBe(label))))
        statement = choice = choice with { Sections = [.. choice.Sections.Select(section => section with { Labels = [.. section.Labels.Where(mayBe)] }).Where(section => section.IsDefault || section.Labels.Count > 0)] };

      var (expressions, blocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
      var (values, bodies) = (expressions.Select(this.Expression).ToList(), blocks.Select(this.Block).ToList());
      return values.SequenceEqual(expressions, ReferenceEqualityComparer.Instance) && bodies.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, values, bodies);
    }

    private IrExpr Expression(IrExpr expression) {
      if (expression is IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Right: IrConst { Value: var number } } test && this.IsTag(test.Left) && !mayBe(number))
        return new IrConst(IrType.Bool, test.Op == IrBinaryOp.NotEqual ? 1 : 0);

      var operands = IrTree.Operands(expression);
      var values = operands.Select(this.Expression).ToList();
      if (values.SequenceEqual(operands, ReferenceEqualityComparer.Instance))
        return expression;

      var rebuilt = IrTree.With(expression, values);
      return O0001ConstantFolding.Fold(rebuilt) ?? rebuilt;
    }

    private bool IsTag(IrExpr value) => value is IrVariantTagOf { Value: var asked } && IrPurity.IsPure(asked) || value is IrLocalRef { Local: var local } && tags.Contains(local);

  }

}
