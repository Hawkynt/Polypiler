using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The arrays C++ keeps in the frame of their function (#4038): a variable that is given a new array, or a new list,
/// of a known number of numbers where it is declared, and whose every use works with the elements where they are; and
/// the memory of a <c>stackalloc</c> of a known length. It is a <c>std::array</c>, which asks for no memory and whose
/// length the compiler knows. The rules are those of O0340: nothing else holds the array, a function that may call
/// itself keeps it on the heap, and all arrays of a function fit into <see cref="MaxFrameBytes"/>.
/// </summary>
internal sealed class CppFrameArrays {

  /// <summary>The most bytes the arrays of one function take: one page, the step in which a stack grows.</summary>
  public const int MaxFrameBytes = 4096;

  /// <summary>The number of elements of each array, by the statement that declares it.</summary>
  private readonly Dictionary<IrDeclare, int> _declared = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<(string Function, IrLocal Local), int> _lengths = [];

  /// <summary>Finds the arrays of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="tables">Its constants, which take no part of a frame.</param>
  public CppFrameArrays(IrModule module, CppTables tables) {
    var calls = new CppCalledWrites(module);
    foreach (var function in module.Functions)
      this.Add(function, tables, calls);
  }

  /// <summary>The number of elements of the array a statement makes in the frame, or <see langword="null"/>.</summary>
  /// <param name="declare">The statement.</param>
  public int? LengthOf(IrDeclare declare) => this._declared.TryGetValue(declare, out var length) ? length : null;

  /// <summary>The number of elements of an array in the frame an expression names, or <see langword="null"/>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="expression">The expression.</param>
  public int? LengthOf(string function, IrExpr expression) => expression is IrLocalRef { Local: var local } && this._lengths.TryGetValue((function, local), out var length) ? length : null;

  /// <summary>The elements a new array or list is written with; none for one of zeros.</summary>
  /// <param name="value">The new array or list.</param>
  public static IReadOnlyList<IrExpr> Elements(IrExpr? value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements } => elements,
    IrCollection { Op: IrCollectionOp.ListOf, Arguments: var elements } => elements,
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements }] } => elements,
    _ => []
  };

  /// <summary>The number of elements of a new array or list, 0 where it is not known.</summary>
  private static long Count(IrExpr? value) => value switch {
    IrNewArray { Length: IrConst { Value: var length } } => length,
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Arguments: [IrConst { Value: var length }] } => length,
    _ => Elements(value).Count
  };

  private void Add(IrFunction function, CppTables tables, CppCalledWrites calls) {
    var statements = CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body))).ToList();
    var candidates = statements.OfType<IrDeclare>()
      .Where(declare => declare.Local.Type.Element is { } element && IsNumber(element) && Count(declare.Initializer) is > 0 and <= MaxFrameBytes && !tables.Holds(function.Name, declare.Local)).ToList();
    if (candidates.Count == 0 || calls.Reached(function.Body.Statements) is not { } reached || reached.Contains(function.Name))
      return;

    // Variables of one name and type in two blocks are equal: all of them are arrays of one length, or none is.
    var lengths = statements.OfType<IrDeclare>().ToLookup(declare => declare.Local, declare => Count(declare.Initializer));
    var isUsed = Uses(function, statements);
    var free = MaxFrameBytes;
    foreach (var declare in candidates) {
      var isStack = declare.Initializer is IrIntrinsic { Op: IrIntrinsicOp.StackAlloc };
      var length = (int)Count(declare.Initializer);
      var size = length * Math.Max(8, declare.Local.Type.Element!.Integral.Bits) / 8;
      if (size > free || !(isStack || (lengths[declare.Local].All(other => other == length) && isUsed(declare.Local))))
        continue;

      free -= size;
      this._declared[declare] = length;
      if (!isStack)
        this._lengths[(function.Name, declare.Local)] = length;
    }

    // One of them without a place is one of the others on the heap.
    foreach (var declare in candidates)
      if (!this._declared.ContainsKey(declare) && this._lengths.Remove((function.Name, declare.Local)))
        foreach (var other in candidates.Where(other => other.Local == declare.Local))
          this._declared.Remove(other);
  }

  private static bool IsNumber(IrType type) => type.IsEnum || type.IsNumeric || type.Representation == IrType.Bool;

  /// <summary>Whether a variable is given nothing after it is declared, and every place that names it works with its elements.</summary>
  private static Func<IrLocal, bool> Uses(IrFunction function, IReadOnlyList<IrStmt> statements) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    var named = Counted(nodes);
    var works = Counted(nodes.SelectMany(node => IrTree.Operands(node).Where((_, index) => IsWork(node, index)))
      .Concat(statements.Select(statement => statement switch {
        IrStore store => store.Array,
        IrForEachCollection each => each.Collection,
        _ => null
      }).OfType<IrExpr>()));
    // Whoever has the address of an element has the array.
    var kept = nodes.Select(node => node switch {
      IrBind bind => bind.Local,
      IrRef { Place: var place } => HolderOf(place),
      IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [var place] } => HolderOf(place),
      _ => null
    }).OfType<IrLocal>().Concat(statements.OfType<IrAssign>().Select(assign => assign.Local)).Concat(CppInPlace.Captured(function.Body)).ToHashSet();
    return local => !kept.Contains(local) && named.TryGetValue(local, out var count) && count == works.GetValueOrDefault(local);
  }

  /// <summary>The variable whose array an element is one of.</summary>
  private static IrLocal? HolderOf(IrExpr place) => IrTree.Operands(place) is [IrLocalRef { Local: var array }, ..] ? array : null;

  private static Dictionary<IrLocal, int> Counted(IEnumerable<IrExpr> expressions)
    => expressions.OfType<IrLocalRef>().GroupBy(reference => reference.Local).ToDictionary(reads => reads.Key, reads => reads.Count());

  /// <summary>Whether a node works with the elements of the array that is its operand.</summary>
  private static bool IsWork(IrExpr node, int operand) => operand == 0 && node switch {
    IrArrayLoad or IrArrayLength => true,
    IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet } => true,
    IrIntrinsic {
      Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear
    } => true,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsMemory: false } => true,
    _ => false
  };

}
