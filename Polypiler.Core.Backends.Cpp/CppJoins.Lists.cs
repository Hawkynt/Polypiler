using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

// Lists put together (#4385): the frontends write [...a, ...b] with a list among the parts as a new list that a private function
// appends each part to, and a copy of it where an array is needed. Such a chain is the join its parts would be as arrays.
internal sealed partial class CppJoins {

  /// <summary>The functions that append every element of their second parameter to the list that is their first one.</summary>
  private readonly HashSet<string> _appends;

  /// <summary>Whether a function appends an array or a list to a list and gives that back: a counter, a loop of <c>r.Add(p[i])</c>, <c>return r</c>.</summary>
  /// <param name="function">The function.</param>
  public static bool IsAppend(IrFunction function)
    => function is { IsPublic: false, IsAsync: false, Parameters: [{ IsReference: false } list, { IsReference: false } part] } && list.Type is { IsList: true, Element.IsNumeric: true } && function.ReturnType == list.Type && part.Type.Element is { IsNumeric: true }
      && function.Body.Statements is [IrDeclare { Local: var at, Initializer: { } first }, var loop, IrReturn { Value: IrLocalRef { Local: var given } }] && given == list
      && CppCounters.LoopOf(loop, at) is { } counted && CppAppends.Of(at, first, counted) is { From: null, List: IrLocalRef { Local: var grown }, Source: IrLocalRef { Local: var read } } && grown == list && read == part;

  private bool IsAppend(IrExpr expression) => expression is IrCall { Function: var name } && this._appends.Contains(name);

  /// <summary>What a chain of appends to a new list puts into it, in its order; <see langword="null"/> for any other value.</summary>
  private List<IrExpr>? Appended(IrExpr value) {
    if (value is IrCollection { Op: IrCollectionOp.ListNew, Arguments.Count: 0 })
      return [];
    if (!this.IsAppend(value) || value is not IrCall { Arguments: [var list, var part] } || this.Appended(list) is not { } before)
      return null;

    before.Add(part);
    return before;
  }

  /// <summary>A list that is put together as one made of the join, or its copy to an array as the join; <see langword="null"/> for anything else.</summary>
  private IrExpr? Listed(IrExpr expression) {
    var chain = expression is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : expression;
    if (!this.IsAppend(chain) || this.Appended(chain) is null || this.Parts(chain).ToList() is not { Count: > 0 } parts || !parts.Skip(1).All(this.IsQuiet))
      return null;

    var array = this.Joined(parts, IrType.Array(chain.Type.Element!));
    return (ReferenceEquals(chain, expression) ? new IrCollection(IrCollectionOp.ListFromArray, chain.Type, [array]) : array) with { Origins = expression.Origins };
  }

  /// <summary>The parts as one new array; a single one is copied.</summary>
  private IrExpr Joined(IReadOnlyList<IrExpr> parts, IrType type) {
    this._isChanged = true;
    var view = IrType.ReadOnlySpan(type.Element!);
    var views = parts.Select(part => this.Viewed(this.Value(part), view)).ToList();
    return views is [var only] ? new IrIntrinsic(IrIntrinsicOp.ViewToArray, type, [only]) : new IrCall(this.Join(type, view, views.Count), type, views);
  }

  /// <summary>The view of a part: of a list by its copy, which the writer does not write, and of narrower numbers by the copy that converts them (#4365).</summary>
  private IrExpr Viewed(IrExpr part, IrType view) {
    var element = part.Type.Element!;
    var array = part.Type.IsList ? new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(element), [part]) : part;
    if (element == view.Element)
      return Whole(array, view);

    var name = Enumerable.Range(0, int.MaxValue).Select(number => $"$copy{number}").First(this._names.Add);
    var (from, to) = (IrType.ReadOnlySpan(element), IrType.Array(view.Element!));
    this._joins.Add(CppElementCopies.Converting(name, from, to));
    return Whole(new IrCall(name, to, [Whole(array, from)]), view);
  }

}
