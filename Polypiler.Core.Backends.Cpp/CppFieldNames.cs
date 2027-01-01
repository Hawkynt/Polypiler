using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The fields a frontend reads once into a variable of its own, a part of O0010 (#4907): <c>x.name?.length</c> and
/// <c>!x.name</c> come as <c>($t = x.name) == null</c> with every other read of <c>$t</c> behind it in the same expression.
/// The variable is a copy of the text or of the shared pointer; where nothing between the two reads can write the field,
/// the field is read again instead and the variable goes.
/// </summary>
internal sealed class CppFieldNames : CppMapper {

  private readonly Dictionary<IrLocal, int> _reads;
  private readonly HashSet<IrLocal> _named;

  private CppFieldNames(Dictionary<IrLocal, int> reads, HashSet<IrLocal> named) => (this._reads, this._named) = (reads, named);

  /// <summary>The module with the field in the place of each such variable.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(Run).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Run(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    var bound = nodes.OfType<IrBind>().Where(IsNamed).Select(bind => bind.Local).ToHashSet();
    if (bound.Count == 0)
      return function;

    // The declaration and the one binding, and nothing else, give the variable a value; no closure shares it.
    var writes = IrBodies.Writes(function.Body);
    bound.IntersectWith(IrBodies.Statements(function.Body).OfType<IrDeclare>().GroupBy(declaration => declaration.Local)
      .Where(group => group.Count() == 1 && writes.GetValueOrDefault(group.Key) == 1 && group.All(declaration => declaration.Initializer is null or IrNull || IrPurity.IsPure(declaration.Initializer)))
      .Select(group => group.Key));
    bound.ExceptWith(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures));

    var names = new CppFieldNames(nodes.OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary(), bound);
    var gone = new HashSet<IrLocal>(bound);
    var body = names.Block(function.Body);
    gone.ExceptWith(names._named);
    return gone.Count == 0 ? function : function with { Locals = [.. function.Locals.Where(local => !gone.Contains(local))], Body = new Undeclared(gone).Of(body) };
  }

  /// <summary>Whether an assignment gives a variable of a frontend the value of a field of an object another variable holds.</summary>
  private static bool IsNamed(IrBind bind) => bind.Local.Name is ['$', 't', >= '0' and <= '9', ..] && HolderOf(bind) is { } holder && holder != bind.Local;

  /// <summary>The variable with the object whose field an assignment reads; <see langword="null"/> for any other value, a volatile field and the message of an exception, which is made when it is read.</summary>
  private static IrLocal? HolderOf(IrBind bind) => bind.Value is IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field: { IsVolatile: false } field } && field != IrExceptionClass.Message ? holder : null;

  protected override IrExpr Value(IrExpr expression) {
    expression = this.Inside(expression);
    while (First(expression).FirstOrDefault(bind => this.IsReplaced(bind, expression)) is { } found) {
      this._named.Remove(found.Local);
      // The object is read where the variable was.
      this._reads[HolderOf(found)!] += this._reads.GetValueOrDefault(found.Local);
      expression = new Field(found).Of(expression);
    }

    return expression;
  }

  /// <summary>The assignments an expression runs whatever its conditions say.</summary>
  private static IEnumerable<IrBind> First(IrExpr expression) => expression switch {
    IrBind bind => First(bind.Value).Prepend(bind),
    IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both => First(both.Left),
    IrConditional choice => First(choice.Condition),
    IrCoalesce coalesce => First(coalesce.Value),
    IrLambda or IrBlockValue => [],
    _ => IrTree.Operands(expression).SelectMany(First)
  };

  /// <summary>Whether every read of a variable stands behind its assignment in an expression that writes nothing the field is read through.</summary>
  private bool IsReplaced(IrBind bind, IrExpr expression) {
    if (!this._named.Contains(bind.Local) || HolderOf(bind) is not { } holder)
      return false;

    var nodes = IrTree.Nodes(expression).ToList();
    var behind = nodes.SkipWhile(node => !ReferenceEquals(node, bind)).Count(node => node is IrLocalRef read && read.Local == bind.Local);
    return behind == this._reads.GetValueOrDefault(bind.Local) && nodes.All(node => IsQuiet(node, holder));
  }

  /// <summary>Whether a node, its operands aside, writes neither a field nor the variable that holds the object.</summary>
  private static bool IsQuiet(IrExpr node, IrLocal holder) => node switch {
    IrBind bind => bind.Local != holder,
    IrFieldLoad or IrGlobalRef => true,
    IrCollection operation => operation.Op == IrCollectionOp.ListCount,
    _ => IrPurity.IsSideEffectFreeNode(node)
  };

  /// <summary>Puts the field in the place of an assignment and of every read of its variable.</summary>
  /// <param name="found">The assignment.</param>
  private sealed class Field(IrBind found) : CppMapper {

    public IrExpr Of(IrExpr expression) => this.Value(expression);

    /// <summary>The field, each time as a node of its own: whether the object is known to be there is a matter of the place.</summary>
    private static IrExpr Read(IrFieldLoad load) => load with { Target = (IrLocalRef)load.Target with { } };

    protected override IrExpr Value(IrExpr expression) => expression switch {
      IrBind bind when bind.Local == found.Local => Read((IrFieldLoad)found.Value),
      IrLocalRef read when read.Local == found.Local => Read((IrFieldLoad)found.Value),
      _ => this.Inside(expression)
    };

  }

  /// <summary>Takes out the declarations of variables nothing names any more.</summary>
  /// <param name="gone">The variables.</param>
  private sealed class Undeclared(HashSet<IrLocal> gone) : CppMapper {

    public IrBlock Of(IrBlock block) => this.Block(block);

    protected override IrBlock Block(IrBlock block)
      => base.Block(block with { Statements = [.. block.Statements.Where(statement => statement is not IrDeclare { Local: var local } || !gone.Contains(local))] });

    protected override IrExpr Value(IrExpr expression) => expression;

  }

}
