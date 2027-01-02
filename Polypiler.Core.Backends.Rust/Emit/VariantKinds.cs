using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The kinds of values the dynamic type holds in a module (#4757): those it makes, those it reads and those it compares a
/// tag with, and which parameters of the type only read their value. A caller can pass no other kind, and the module would
/// not know one from the next.
/// </summary>
internal sealed class VariantKinds {

  private readonly Dictionary<string, HashSet<int>> _borrowed = new(System.StringComparer.Ordinal);

  /// <summary>Finds the kinds of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public VariantKinds(IrModule module) {
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    var statements = module.Functions.SelectMany(function => IrClosures.Within(function.Body)).ToList();
    var tags = statements.Select(statement => statement switch {
      IrDeclare { Initializer: IrVariantTagOf } declare => declare.Local,
      IrAssign { Value: IrVariantTagOf } assign => assign.Local,
      _ => null
    }).OfType<IrLocal>().ToHashSet();
    bool IsTag(IrExpr value) => value is IrVariantTagOf || value is IrLocalRef { Local: var local } && tags.Contains(local);

    var compared = nodes.OfType<IrBinary>().Where(comparison => IsTag(comparison.Left)).Select(comparison => comparison.Right).OfType<IrConst>().Select(constant => constant.Value)
      .Concat(statements.OfType<IrSwitch>().Where(choice => IsTag(choice.Value)).SelectMany(choice => choice.Sections).SelectMany(section => section.Labels));
    this.Kinds = [
      .. nodes.OfType<IrVariantOf>().Select(made => made.Tag)
        .Concat(nodes.OfType<IrVariantValue>().Select(read => read.Tag))
        .Concat(compared.Select(number => (IrVariantTag)number).Where(tag => IrVariants.Tags.Contains(tag)))
        .Concat([IrVariantTag.Empty, IrVariantTag.Null]).Where(IsWritten).Distinct().Order()
    ];

    // A function called through a value or an object takes what its type says, one that is an iterator or async outlives its call.
    var indirect = nodes.OfType<IrFunctionRef>().Select(reference => reference.Function)
      .Concat(nodes.OfType<IrBoundMethod>().Select(bound => bound.Method.Function))
      .Concat(module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => !method.IsStatic).Select(method => method.Function))
      .ToHashSet(System.StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => !indirect.Contains(function.Name) && !function.IsAsync && !IrSequences.IsIterator(function))) {
      var assigned = IrClosures.Within(function.Body).OfType<IrAssign>().Select(assign => assign.Local)
        .Concat(IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => bind.Local)).ToHashSet();
      this._borrowed[function.Name] = [.. Enumerable.Range(0, function.Parameters.Count).Where(index => function.Parameters[index].Type.IsVariant && !assigned.Contains(function.Parameters[index]))];
    }
  }

  /// <summary>The kinds the backend has a form for, by their number; <see cref="IrVariantTag.Empty"/> and <see cref="IrVariantTag.Null"/> are always two of them.</summary>
  public IReadOnlyList<IrVariantTag> Kinds { get; }

  /// <summary>Whether the backend has a form for what a kind holds: not for a container, a function, an object or a decimal, which several variants may share.</summary>
  /// <param name="tag">The kind.</param>
  public static bool IsWritten(IrVariantTag tag)
    => tag is not (IrVariantTag.Object or IrVariantTag.Decimal or IrVariantTag.Sequence or IrVariantTag.Map or IrVariantTag.Function);

  /// <summary>Whether a function borrows the value of a parameter.</summary>
  /// <param name="function">The function.</param>
  /// <param name="index">The position of the parameter.</param>
  public bool IsBorrowed(string function, int index) => this._borrowed.TryGetValue(function, out var borrowed) && borrowed.Contains(index);

  /// <summary>
  /// Whether the statements after the declaration of a variable without a value give it one before any reads it, so that the
  /// declaration needs none.
  /// </summary>
  /// <param name="local">The variable.</param>
  /// <param name="statements">The statements after the declaration.</param>
  public static bool IsGivenBeforeRead(IrLocal local, IEnumerable<IrStmt> statements) => Given(local, statements) != Use.Read;

  private enum Use { None, Given, Read }

  private static Use Given(IrLocal local, IEnumerable<IrStmt> statements)
    => statements.Select(statement => Given(local, statement)).FirstOrDefault(use => use != Use.None);

  private static Use Given(IrLocal local, IrStmt statement) {
    bool Reads(IrExpr expression) => IrTree.Nodes(expression).Any(node => node is IrLocalRef reference && reference.Local == local || node is IrLambda lambda && lambda.Captures.Contains(local));
    switch (statement) {
      case IrBlock block:
        return Given(local, block.Statements);
      case IrAssign assign when assign.Local == local && !Reads(assign.Value):
        return Use.Given;
      case IrIf choice when !Reads(choice.Condition): {
        var (then, otherwise) = (Given(local, choice.Then), choice.Else is { } other ? Given(local, other) : Use.None);
        return then == otherwise ? then : Use.Read;
      }
      default:
        return IrClosures.Within(new IrBlock([statement])).Any(inner => inner is IrAssign assign && assign.Local == local || IrTree.Expressions(inner).Any(Reads)) ? Use.Read : Use.None;
    }
  }

}
