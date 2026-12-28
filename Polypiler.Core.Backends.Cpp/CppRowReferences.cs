using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The variables that only look into a row of an array of arrays (#4075): <c>t = r[1]; t[0] ^= k</c>. C++ makes one a
/// reference to the row, <c>auto&amp; t = r[1]</c>, which is no second name to count. The row has to stay where it is for as
/// long as the variable lives: nothing behind the declaration, and nothing called there, gives a place on the way to
/// the row another value, changes the length of a list on it or takes the row out for good (<see cref="CppTakenRows"/>).
/// </summary>
internal sealed class CppRowReferences {

  private readonly Dictionary<(string Function, IrLocal Local), IrExpr> _rows = [];
  private readonly Dictionary<string, List<(IrExpr Load, IrLocal Container)>> _taken = [];

  /// <summary>Finds the references of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppRowReferences(IrModule module) {
    var writes = new CppCalledWrites(module);
    foreach (var function in module.Functions) {
      var captured = CppInPlace.Captured(function.Body);
      var bodies = IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body).ToList();
      // What runs between two steps of an iterator or of an asynchronous function is not in its body.
      var found = function.IsAsync || IrSequences.IsIterator(function) ? [] : bodies.SelectMany(CppTakenRows.Blocks).SelectMany(block => Of(block, captured, writes)).ToList();
      var given = bodies.SelectMany(CppInPlace.Statements).Distinct(ReferenceEqualityComparer.Instance).OfType<IrDeclare>().ToLookup(declare => declare.Local);
      found.RemoveAll(row => given[row.Local].Count() != 1);

      this._taken[function.Name] = Settle(found, [.. CppTakenRows.Of(function.Body, captured)]);
      foreach (var (local, load, _) in found)
        this._rows[(function.Name, local)] = load;
    }
  }

  /// <summary>The row a variable is a reference to, or <see langword="null"/>.</summary>
  /// <param name="function">The function.</param>
  /// <param name="local">The variable.</param>
  public IrExpr? Of(string function, IrLocal local) => this._rows.GetValueOrDefault((function, local));

  /// <summary>The loads of a function that take a row out of its container for good, with the variable that holds the container.</summary>
  /// <param name="function">The function.</param>
  public IReadOnlyList<(IrExpr Load, IrLocal Container)> Taken(string function) => this._taken[function];

  /// <summary>
  /// Decides between the two: a row a variable only looks into is not taken, nor is one out of a container that is a row
  /// itself, which its own container still names; and a variable whose row is taken while it lives is no reference.
  /// </summary>
  /// <returns>The loads that take a row.</returns>
  private static List<(IrExpr Load, IrLocal Container)> Settle(List<(IrLocal Local, IrExpr Load, IrBlock Behind)> found, List<(IrExpr Load, IrLocal Container)> taken) {
    while (true) {
      var left = taken.Where(row => !found.Any(reference => ReferenceEquals(reference.Load, row.Load) || reference.Local == row.Container)).ToList();
      if (found.RemoveAll(reference => IrTree.Nodes(reference.Behind).Any(node => left.Any(row => ReferenceEquals(row.Load, node) && IsOnWay(reference.Load, row.Load)))) == 0)
        return left;
    }
  }

  /// <summary>Whether the way to a row may go through a row that is taken.</summary>
  private static bool IsOnWay(IrExpr place, IrExpr taken) => CppReferences.Holder(place) is { } holder
    && ((holder == CppReferences.Holder(taken) && !(IndexOf(place) is IrConst at && IndexOf(taken) is IrConst other && at.Value != other.Value)) || IsOnWay(holder, taken));

  private static IrExpr IndexOf(IrExpr row) => IrTree.Operands(row)[1];

  private static IEnumerable<(IrLocal Local, IrExpr Load, IrBlock Behind)> Of(IrBlock block, IReadOnlySet<IrLocal> captured, CppCalledWrites writes) {
    for (var index = 0; index < block.Statements.Count; ++index)
      if (block.Statements[index] is IrDeclare { Local: var local, Initializer: { } load } && CppForm.IsContainer(local.Type) && IsRow(load)) {
        var rest = new IrBlock([.. block.Statements.Skip(index + 1)]);
        var given = new HashSet<IrLocal>([.. Given(rest), .. captured]);
        if (!given.Contains(local) && OnlyLooks(rest, local) && Stays(load, given, writes.Of(rest.Statements)))
          yield return (local, load, rest);
      }
  }

  private static bool IsRow(IrExpr expression) => expression is IrArrayLoad { Array.Type.IsArray: true } or IrCollection { Op: IrCollectionOp.ListGet };

  /// <summary>The variables a block gives a value, by whatever does it.</summary>
  private static IEnumerable<IrLocal> Given(IrBlock block) => [
    .. CppInPlace.Statements(block).SelectMany(statement => statement switch {
      IrDeclare { Local: var local } => [local],
      IrAssign { Local: var local } => [local],
      IrUsing { Resource: var local } => [local],
      IrForEachSequence { Element: var local } => [local],
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      _ => Enumerable.Empty<IrLocal>()
    }),
    .. IrTree.Nodes(block).Select(node => node switch {
      IrBind { Local: var local } => local,
      IrRef { Place: IrLocalRef { Local: var local } } => local,
      _ => null
    }).OfType<IrLocal>()
  ];

  /// <summary>Whether the way to a row is one of rows, fields, globals and variables, none of which is given another value.</summary>
  /// <param name="place">The row, or what it is in.</param>
  /// <param name="given">The variables that are, or that a closure may give one.</param>
  /// <param name="written">Everything else that is.</param>
  private static bool Stays(IrExpr place, IReadOnlySet<IrLocal> given, CppWritten written) => place switch {
    IrLocalRef { Local: var local } => !given.Contains(local),
    IrGlobalRef { Global: var global } => !written.Globals.Contains(global),
    IrFieldLoad { Target.Type.IsObject: true } load => !written.Fields.Contains(load.Field) && Stays(load.Target, given, written),
    _ when CppForm.IsContainer(place.Type) && IsRow(place) && IrTree.Operands(place)[0] is var holder
      => !written.Elements.Contains(place.Type) && !written.Containers.Contains(holder.Type) && !written.Grown.Contains(holder.Type) && Stays(holder, given, written),
    _ => false
  };

  /// <summary>Whether everything that names a variable works with the elements of its container where they are.</summary>
  private static bool OnlyLooks(IrBlock rest, IrLocal local) {
    var nodes = IrTree.Nodes(rest).ToList();
    var looks = nodes.SelectMany(LookedInto).Concat(CppInPlace.Statements(rest).SelectMany(LookedInto));
    return nodes.Count(node => Names(node, local)) == looks.Count(node => Names(node, local));
  }

  private static bool Names(IrExpr node, IrLocal local) => node is IrLocalRef { Local: var named } && named == local;

  private static IEnumerable<IrExpr> LookedInto(IrStmt statement) => statement switch {
    IrStore store => [store.Array],
    IrForEachCollection loop => [loop.Collection],
    _ => []
  };

  private static IEnumerable<IrExpr> LookedInto(IrExpr node) => node switch {
    IrArrayLoad load => [load.Array],
    IrArrayLength length => [length.Array],
    IrIsNull test => [test.Value],
    IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [var collection, ..] } => [collection],
    IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => [copy.Arguments[0], copy.Arguments[2]],
    IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } work => [work.Arguments[0]],
    // A view that ends with the operation that reads it.
    IrIntrinsic operation => CppReadViews.Read(operation).Where(view => view.Op == IrIntrinsicOp.ViewOf).Select(view => view.Arguments[0]),
    _ => []
  };

}
