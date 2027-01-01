using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The kinds of values the dynamic type holds in a module (#4378): those it makes, those it reads and those it compares
/// a tag with. A caller can pass no other, and the module would not know one from the next.
/// </summary>
internal sealed class CppVariants {

  private readonly HashSet<IrLocal> _tags;

  /// <summary>Finds the kinds of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppVariants(IrModule module) {
    var bodies = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body)).ToList();
    var statements = bodies.SelectMany(IrBodies.Statements).ToList();
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body))
      .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).ToList();
    this._tags = [
      .. statements.Select(statement => statement switch {
        IrDeclare { Initializer: IrVariantTagOf } declare => declare.Local,
        IrAssign { Value: IrVariantTagOf } assign => assign.Local,
        _ => null
      }).OfType<IrLocal>()
    ];
    var made = nodes.OfType<IrVariantOf>().ToList();
    this.Kinds = [
      .. made.Select(value => value.Tag)
        .Concat(nodes.OfType<IrVariantValue>().Select(value => value.Tag))
        .Concat(nodes.OfType<IrBinary>().Select(this.Compared).OfType<IrVariantTag>())
        .Concat([IrVariantTag.Empty, IrVariantTag.Null]).Distinct().Order()
    ];
    this.LosesFunctions = made.Any(value => value is { Tag: IrVariantTag.Function, Value: not IrLambda });
  }

  /// <summary>The kinds, by their number; <see cref="IrVariantTag.Empty"/>, the value of a new variable, is the first one.</summary>
  public IReadOnlyList<IrVariantTag> Kinds { get; }

  /// <summary>Whether a function that has a name is made a variant: made one twice, it is no longer known as one function.</summary>
  public bool LosesFunctions { get; }

  /// <summary>The kind a comparison asks a value for, or <see langword="null"/>.</summary>
  /// <param name="comparison">The comparison.</param>
  public IrVariantTag? Compared(IrBinary comparison)
    => comparison is { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Right: IrConst { Value: var number } } && this.IsTag(comparison.Left)
      && IrVariants.Tags.Contains((IrVariantTag)number) ? (IrVariantTag)number : null;

  private bool IsTag(IrExpr value) => value is IrVariantTagOf || value is IrLocalRef { Local: var local } && this._tags.Contains(local);

}
