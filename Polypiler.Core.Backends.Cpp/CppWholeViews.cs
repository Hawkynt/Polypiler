using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The views that are all of new memory (#5029): <c>Span&lt;uint&gt; state = stackalloc uint[16]</c>, or <c>new uint[16]</c>, is the array
/// <c>std::array&lt;std::uint32_t, 16&gt; state{}</c>, not a <c>std::span</c> beside an array without a name. Its elements, its
/// length and its parts are those of the array, and whoever asks for the view is given one of the whole array. What C++ knows of an
/// array then holds for it as well: its place in the frame (<see cref="CppFrameArrays"/>) and its length, here and
/// in the functions it is given to (<see cref="CppListStores"/>).
/// </summary>
internal sealed class CppWholeViews : CppMapper {

  /// <summary>The arrays, by the views they stand for.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _arrays;

  private CppWholeViews(IEnumerable<IrLocal> views) => this._arrays = views.ToDictionary(view => view, view => view with { Type = IrType.Array(view.Type.Element!) });

  /// <summary>The module with such views as arrays.</summary>
  /// <param name="module">The module, its references in place form.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(Rewritten).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Rewritten(IrFunction function) {
    var views = Views(function);
    if (views.Count == 0)
      return function;

    var mapper = new CppWholeViews(views);
    return function with { Locals = mapper.Declared(function.Locals), Body = mapper.Block(function.Body) };
  }

  /// <summary>The variables of a function that are given new memory where they are declared, and never anything else.</summary>
  private static HashSet<IrLocal> Views(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    var statements = nodes.OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body).SelectMany(IrBodies.Statements).ToList();
    var declared = statements.OfType<IrDeclare>().ToLookup(declare => IsWhole(declare), declare => declare.Local);
    var views = declared[true].ToHashSet();
    views.ExceptWith(declared[false]);
    views.ExceptWith(statements.OfType<IrAssign>().Select(assignment => assignment.Local));
    views.ExceptWith(nodes.OfType<IrBind>().Select(bind => bind.Local));
    // Whoever has a reference to an element of an array has the array, which then leaves the frame.
    views.ExceptWith(nodes.OfType<IrRef>().SelectMany(reference => IrTree.Nodes(reference.Place)).OfType<IrLocalRef>().Select(mention => mention.Local));
    return views;
  }

  /// <summary>Whether a variable is a writable view of a known number of new numbers a frame has room for. A read-only one of what is written down is a table (<see cref="CppTables"/>).</summary>
  private static bool IsWhole(IrDeclare declare) => declare is { Local.Type: { Kind: IrTypeKind.Span, IsVolatile: false }, Initializer: { } value } && MadeOf(value) is { } made
    && CppFrameArrays.IsArray(made.Type) && (made is IrNewArray zeros ? CppFrameArrays.IsSmall(zeros) : CppFrameArrays.Count(made) > 0);

  /// <summary>The new array a view is all of, that of a <c>stackalloc</c> among them; <see langword="null"/> for any other view.</summary>
  private static IrExpr? MadeOf(IrExpr view) => view switch {
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Type: { IsView: true } type, Arguments: [var length] } => new IrNewArray(IrType.Array(type.Element!), length) { Origins = view.Origins },
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true } array] } when CppFrameArrays.Count(array) > 0 => array,
    _ => null
  };

  private IReadOnlyList<IrLocal> Declared(IReadOnlyList<IrLocal> locals) => [.. locals.Select(local => this._arrays.GetValueOrDefault(local, local))];

  /// <summary>The array a mention of a view stands for, or <see langword="null"/>.</summary>
  private IrLocalRef? ArrayOf(IrExpr mention)
    => mention is IrLocalRef { Local: var local } && this._arrays.TryGetValue(local, out var array) ? new(array) { Origins = mention.Origins } : null;

  protected override IrStmt Statement(IrStmt statement) => statement switch {
    IrDeclare { Initializer: { } view } declare when this._arrays.TryGetValue(declare.Local, out var array) => declare with { Local = array, Initializer = this.Value(MadeOf(view)!) },
    IrStore store when this.ArrayOf(store.Array) is { } array => store with { Array = array, Index = this.Value(store.Index), Value = this.Value(store.Value) },
    _ => base.Statement(statement)
  };

  protected override IrExpr Value(IrExpr expression) {
    if (this.ArrayOf(expression) is { } whole)
      return new IrIntrinsic(IrIntrinsicOp.ViewOf, expression.Type, [whole]) { Origins = expression.Origins };
    if (expression is IrLambda lambda)
      return lambda with { Locals = this.Declared(lambda.Locals), Body = this.Block(lambda.Body) };
    var given = IrTree.Operands(expression);
    if (given.Count == 0 || this.ArrayOf(given[0]) is not { } array)
      return this.Inside(expression);

    IReadOnlyList<IrExpr> operands = [array, .. given.Skip(1).Select(this.Value)];
    return expression switch {
      IrArrayLoad => IrTree.With(expression, operands),
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength } => new IrArrayLength(array) { Origins = expression.Origins },
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view => view with { Arguments = operands },
      IrIntrinsic { Op: IrIntrinsicOp.Slice } part => part with { Op = IrIntrinsicOp.ViewOf, Arguments = operands },
      _ => this.Inside(expression)
    };
  }

}
