using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Arrays of numbers put together (#4334), the array side of O0451: a private function that makes an array as long as two others
/// and copies both into it, as the frontends write <c>[...a, ...b]</c>, found by its body. A tree of its calls is one call that
/// takes every part as a read-only view: the memory is asked for once, and each part is read where it is. The writer has
/// <c>ply_join</c> for it. The elements of a part are read behind the parts that follow it, so none of those may have an effect.
/// </summary>
internal sealed partial class CppJoins : CppMapper {

  /// <summary>The functions that join two arrays.</summary>
  private readonly HashSet<string> _pairs;

  private readonly IrEffectTable _effects;
  private readonly CppConfinedWrites _confined;
  private readonly HashSet<string> _names;

  /// <summary>The functions of the joins: one for each, as C++ writes none of them, so that each has a result of its own form.</summary>
  private readonly List<IrFunction> _joins = [];

  private bool _isChanged;

  private CppJoins(IrModule module, HashSet<string> pairs, HashSet<string> appends) {
    (this._pairs, this._appends, this._effects, this._confined) = (pairs, appends, IrEffectQuery.Of(module), new(module));
    this._names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
  }

  /// <summary>The module with its arrays joined at once.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module rebuilt, or itself where it joins none.</returns>
  public static IrModule Run(IrModule module) {
    HashSet<string> Named(Func<IrFunction, bool> isOne) => module.Functions.Where(isOne).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var (pairs, appends) = (Named(function => IsJoin(function, function.ReturnType)), Named(IsAppend));
    if (pairs.Count + appends.Count == 0)
      return module;

    var joins = new CppJoins(module, pairs, appends);
    var functions = module.Functions.Select(function => pairs.Contains(function.Name) || appends.Contains(function.Name) ? function : function with { Body = joins.Block(function.Body) }).ToList();
    return !joins._isChanged ? module : CppOperatorCalls.WithoutEmptied(module, module with { Functions = [.. functions, .. joins._joins] });
  }

  /// <summary>The functions that join views, which the writer has a helper for: nothing but a call names them.</summary>
  /// <param name="module">The module as it is written.</param>
  public static HashSet<string> Written(IrModule module)
    => OnlyCalled(module, function => function.ReturnType.IsArray && IsJoin(function, IrType.ReadOnlySpan(function.ReturnType.Element!)));

  /// <summary>The functions of a kind that belong to no class and that only calls name.</summary>
  /// <param name="module">The module.</param>
  /// <param name="isOne">Whether a function is of the kind.</param>
  public static HashSet<string> OnlyCalled(IrModule module, Func<IrFunction, bool> isOne) {
    var found = module.Functions.Where(isOne).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    found.ExceptWith(module.Types.OfType<IrClassType>().SelectMany(type => type.Functions));
    if (found.Count > 0)
      found.ExceptWith(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function));
    return found;
  }

  /// <summary>Whether a call of a join may read what its parts are copies of (#4365): no part behind the first has an effect.</summary>
  /// <param name="module">The module as it is written.</param>
  public static Func<IrCall, bool> ReadsOrigins(IrModule module) {
    var joins = new CppJoins(module, [], []);
    return call => call.Arguments.Skip(1).All(joins.IsQuiet);
  }

  /// <summary>Whether a function joins its parameters: <c>r = new T[a.Length + b.Length]</c>, a copy of each behind the one before, <c>return r</c>.</summary>
  /// <param name="function">The function.</param>
  /// <param name="part">The type every parameter has.</param>
  public static bool IsJoin(IrFunction function, IrType part) {
    var (parts, count, statements) = (function.Parameters, function.Parameters.Count, function.Body.Statements);
    return !function.IsPublic && !function.IsAsync && count >= 2 && function.ReturnType is { IsArray: true, Element.IsNumeric: true } && parts.All(parameter => parameter.Type == part && !parameter.IsReference)
      && statements.Count == count + 2 && statements[0] is IrDeclare { Local: var joined, Initializer: IrNewArray { Length: var length } } && IsSum(length, parts, count)
      && statements[^1] is IrReturn { Value: IrLocalRef { Local: var given } } && given == joined
      && Enumerable.Range(0, count).All(index => IsCopy(statements[index + 1], joined, parts, index));
  }

  private static bool IsCopy(IrStmt statement, IrLocal joined, IReadOnlyList<IrLocal> parts, int index)
    => statement is IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewCopy, Arguments: [var source, var target] } } && IsWhole(source, parts[index])
      && (index == 0 ? IsWhole(target, joined) : target is IrIntrinsic { Op: IrIntrinsicOp.Slice, Arguments: [var whole, var start] } && IsWhole(whole, joined) && IsSum(start, parts, index));

  /// <summary>Whether an expression is a variable or the view of all of its elements.</summary>
  private static bool IsWhole(IrExpr view, IrLocal local) => (view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed] } ? viewed : view) is IrLocalRef { Local: var named } && named == local;

  /// <summary>Whether an expression is the number of elements the first parts have together.</summary>
  private static bool IsSum(IrExpr expression, IReadOnlyList<IrLocal> parts, int count)
    => count == 1 ? IsLength(expression, parts[0]) : expression is IrBinary { Op: IrBinaryOp.Add, Left: var left, Right: var right } && IsSum(left, parts, count - 1) && IsLength(right, parts[count - 1]);

  private static bool IsLength(IrExpr expression, IrLocal part) => expression switch {
    IrArrayLength { Array: IrLocalRef { Local: var measured } } => measured == part,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [IrLocalRef { Local: var measured }] } => measured == part,
    _ => false
  };

  // ---- the calls ----

  protected override IrExpr Value(IrExpr expression) {
    if (!this.IsPair(expression))
      return this.Listed(expression) ?? this.Inside(expression);

    var parts = this.Parts(expression).ToList();
    return parts.Count > 0 && parts.Skip(1).All(this.IsQuiet) ? this.Joined(parts, expression.Type) with { Origins = expression.Origins } : this.Inside(expression);
  }

  private bool IsPair(IrExpr expression) => expression is IrCall { Function: var name } && this._pairs.Contains(name);

  /// <summary>The arrays and the lists a tree of joins puts together, in their order.</summary>
  private IEnumerable<IrExpr> Parts(IrExpr joined) => this.IsPair(joined) ? ((IrCall)joined).Arguments.SelectMany(this.Parts)
    : this.Appended(joined is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : joined) is { } appended ? appended.SelectMany(part => part.Type.Element == joined.Type.Element ? this.Parts(part) : [part])
    : [joined];

  /// <summary>Whether an expression changes nothing the parts in front of it are read from.</summary>
  private bool IsQuiet(IrExpr part) => IrTree.Nodes(part).All(node => node is not (IrBind or IrStep or IrInvoke or IrLambda or IrBlockValue)
    && (this.IsPair(node) || (this.IsAppend(node) && this.Appended(node) is not null) || this._confined.Holds(node) || CppConfinedWrites.IsRead(node) || !this._effects.Node(node).WritesAnything));

  /// <summary>The view of a part: one that is a new copy of a view is read as that view.</summary>
  private static IrExpr Whole(IrExpr part, IrType view) => part is IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [{ Type: { IsView: true, IsVolatile: false } } copied] }
    ? copied.Type == view ? copied : new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [copied])
    : new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [part]);

  /// <summary>A new function that joins a number of views.</summary>
  private string Join(IrType type, IrType view, int count) {
    var name = Enumerable.Range(this._joins.Count, int.MaxValue - this._joins.Count).Select(number => $"$join{number}").First(this._names.Add);
    var parts = Enumerable.Range(0, count).Select(index => new IrLocal($"p{index}", view)).ToList();
    var joined = new IrLocal("r", type);
    var whole = new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(type.Element!), [new IrLocalRef(joined)]);
    IrExpr Sum(int first) => parts.Take(first).Select(part => (IrExpr)new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(part)])).Aggregate((sum, length) => new IrBinary(IrBinaryOp.Add, sum, length));
    this._joins.Add(new(name, false, type, parts, [joined], new([
      new IrDeclare(joined, new IrNewArray(type, Sum(count))),
      .. parts.Select((part, index) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [new IrLocalRef(part), index == 0 ? whole : new IrIntrinsic(IrIntrinsicOp.Slice, whole.Type, [whole, Sum(index)])]))),
      new IrReturn(new IrLocalRef(joined))
    ])));
    return name;
  }

}
