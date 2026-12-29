using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppWordNumbers {

  /// <summary>
  /// The functions that copy an array or a list into a new array of another type of numbers (#4351): the ones a frontend writes for
  /// <c>[...bytes]</c>, found by their bodies, and those made here. The elements of the copy are numbers of their own: only their
  /// values are those of the source, so that one may hold integers where the other holds floats.
  /// </summary>
  /// <param name="module">The module.</param>
  private sealed class Copies(IrModule module) {

    /// <summary>The private functions of the module that copy integers into an array of floats, with the type of the integers.</summary>
    private readonly Dictionary<string, IrType> _widened = module.Functions.Where(function => !function.IsPublic && function.ReturnType == IrType.Array(IrType.F64)).Select(function => (function.Name, Type: Copied(function)))
      .Where(copy => copy.Type is { IsInteger: true }).ToDictionary(copy => copy.Name, copy => copy.Type!, StringComparer.Ordinal);

    private readonly HashSet<string> _names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>The functions made for the module.</summary>
    public List<IrFunction> Made { get; } = [];

    /// <summary>The type of the integers a function copies into an array of floats; <see langword="null"/> for any other function.</summary>
    /// <param name="function">The name.</param>
    public IrType? Widened(string function) => this._widened.GetValueOrDefault(function);

    /// <summary>A new array of the elements of another array or list, as numbers of another type.</summary>
    /// <param name="source">The array or the list.</param>
    /// <param name="element">The type of the numbers in the new one.</param>
    public IrExpr Of(IrExpr source, IrType element) {
      var made = this.Made.Find(function => function.Parameters[0].Type == source.Type && function.ReturnType.Element == element);
      if (made is null) {
        var number = 0;
        while (!this._names.Add($"$converted{number}"))
          ++number;
        this.Made.Add(made = Copy($"$converted{number}", source.Type, element));
      }

      return new IrCall(made.Name, made.ReturnType, [source]);
    }

    /// <summary>The functions without those that copy and that no call is left of.</summary>
    /// <param name="functions">The functions of the module as they are now.</param>
    public IReadOnlyList<IrFunction> Called(IReadOnlyList<IrFunction> functions) {
      var called = functions.Concat(this.Made).SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
        .Select(Calls.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
      return [.. functions.Where(function => !this._widened.ContainsKey(function.Name) || called.Contains(function.Name)), .. this.Made];
    }

    private static IrFunction Copy(string name, IrType from, IrType element) {
      var (source, copy, at) = (new IrLocal("a", from), new IrLocal("r", IrType.Array(element)), new IrLocal("i", IrType.I32));
      IrExpr Ref(IrLocal local) => new IrLocalRef(local);
      IrExpr length = from.IsList ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Ref(source)]) : new IrArrayLength(Ref(source));
      IrExpr read = from.IsList ? new IrCollection(IrCollectionOp.ListGet, from.Element!, [Ref(source), Ref(at)]) : new IrArrayLoad(Ref(source), Ref(at));
      IrExpr value = from.Element == IrType.F64 ? new IrIntrinsic(element.IsSigned ? IrIntrinsicOp.ToInt32 : IrIntrinsicOp.ToUint32, element, [read]) : new IrConvert(element, read);
      return new(name, false, copy.Type, [source], [copy, at], new IrBlock([
        new IrDeclare(copy, new IrNewArray(copy.Type, length)),
        new IrDeclare(at, new IrConst(IrType.I32, 0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Ref(at), length), new IrBlock([new IrStore(Ref(copy), Ref(at), value)]), new IrBlock([new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), new IrConst(IrType.I32, 1)))])),
        new IrReturn(Ref(copy))
      ]));
    }

    /// <summary>
    /// The type of the elements a function copies one by one: <c>r = new T[a.Length]; for (i = 0; i &lt; a.Length; ++i) r[i] = a[i]; return r</c>,
    /// each converted; <see langword="null"/> for a function that does anything else.
    /// </summary>
    private static IrType? Copied(IrFunction function) {
      if (function is not { IsAsync: false, Parameters: [{ IsReference: false } source], Body.Statements: [IrDeclare { Local: var copy, Initializer: IrNewArray { Length: var length } }, IrDeclare { Local: var at, Initializer: IrConst { Value: 0 } }, var loop, IrReturn { Value: IrLocalRef { Local: var given } }] } || given != copy || !IsLength(length))
        return null;

      var (condition, store, step) = loop switch {
        IrFor { Body.Statements: [IrStore only], Step.Statements: [var next] } counted => (counted.Condition, only, next),
        IrWhile { Body.Statements: [IrStore first, var last] } open => (open.Condition, first, last),
        _ => (null, null, null)
      };
      return condition is IrBinary { Op: IrBinaryOp.Less, Left: var tested, Right: var end } && Is(tested, at) && IsLength(end)
        && step is IrAssign { Local: var stepped, Value: IrBinary { Op: IrBinaryOp.Add, Left: var before, Right: IrConst { Value: 1 } } } && stepped == at && Is(before, at)
        && Is(store!.Array, copy) && Is(store.Index, at) && store.Value is IrConvert { Operand: { Type.IsInteger: true } integer } && Element(Body.Inner(integer)) is { } element
        ? element : null;

      static bool Is(IrExpr value, IrLocal local) => value is IrLocalRef { Local: var named } && named == local;
      bool IsLength(IrExpr value) => value switch {
        IrArrayLength { Array: var array } => Is(array, source),
        IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => Is(list, source),
        _ => false
      };
      IrType? Element(IrExpr value) => value switch {
        IrArrayLoad load when Is(load.Array, source) && Is(load.Index, at) => load.Type,
        IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } when Is(list, source) && Is(index, at) => value.Type,
        _ => null
      };
    }

  }

  /// <summary>The array or the list an expression makes a copy of all elements of; <see langword="null"/> for any other expression.</summary>
  /// <param name="copy">The expression.</param>
  private static IrExpr? Source(IrExpr copy) => copy switch {
    IrCollection { Op: IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray, Arguments: [var source] } => source,
    IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsMemory: false, Arguments: [var viewed] }] } when IsList(viewed.Type) => viewed,
    _ => null
  };

  /// <summary>Whether a view is made where it is used, of an array or a list of floats or of a part of one.</summary>
  /// <param name="view">The view.</param>
  private static bool IsOfList(IrExpr view) => view is IrIntrinsic { Type.IsMemory: false, Arguments: [var viewed, ..] } made
    && (made.Op == IrIntrinsicOp.ViewOf ? IsList(viewed.Type) : made.Op == IrIntrinsicOp.Slice && IsOfList(viewed));

  /// <summary>Whether an array or a list is made by its expression, so that nothing else holds it.</summary>
  /// <param name="source">The expression.</param>
  private static bool IsNew(IrExpr source) => source is IrNewArray or IrNull or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray }
    or IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray };

}
