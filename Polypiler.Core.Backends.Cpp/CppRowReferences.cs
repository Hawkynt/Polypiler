using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The variables that only look into a row of an array of arrays (#4075): <c>t = r[1]; t[0] ^= k</c>. C++ makes one a
/// reference to the row, <c>auto&amp; t = r[1]</c>, which is no second name to count, also where it is passed to a function
/// that only looks into it (<see cref="CppLookingParameters"/>). The container of a field or a global has such names as
/// well (#4780), <c>const auto&amp; sizes = this-&gt;key_sizes</c>, so that the place alone owns it. The row has to stay where it is for as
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
    var looking = new CppLookingParameters(module, writes);
    foreach (var function in module.Functions) {
      var captured = CppInPlace.Captured(function.Body);
      var bodies = IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body).ToList();
      // What runs between two steps of an iterator or of an asynchronous function is not in its body.
      var found = function.IsAsync || IrSequences.IsIterator(function) ? [] : bodies.SelectMany(CppTakenRows.Blocks).SelectMany(block => Of(block, captured, writes, looking)).ToList();
      var given = bodies.SelectMany(CppInPlace.Statements).Distinct(ReferenceEqualityComparer.Instance).OfType<IrDeclare>().ToLookup(declare => declare.Local);
      found.RemoveAll(row => given[row.Local].Count() != 1);

      this._taken[function.Name] = Settle(found, [.. CppTakenRows.Of(function.Body, captured)]);
      foreach (var (local, load, _) in found)
        this._rows[(function.Name, local)] = load;
    }
  }

  /// <summary>The row, the field or the global a variable is a reference to, or <see langword="null"/>.</summary>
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

  private static IEnumerable<(IrLocal Local, IrExpr Load, IrBlock Behind)> Of(IrBlock block, IReadOnlySet<IrLocal> captured, CppCalledWrites writes, CppLookingParameters looking) {
    for (var index = 0; index < block.Statements.Count; ++index)
      if (block.Statements[index] is IrDeclare { Local: var local, Initializer: { } load } && CppForm.IsContainer(local.Type) && (IsRow(load) || load is IrFieldLoad or IrGlobalRef)) {
        var rest = new IrBlock([.. block.Statements.Skip(index + 1)]);
        var given = new HashSet<IrLocal>([.. CppLookingParameters.Given(rest), .. captured]);
        if (!given.Contains(local) && looking.OnlyLooks(rest, local) && Stays(load, given, writes.Of(rest.Statements)))
          yield return (local, load, rest);
      }
  }

  private static bool IsRow(IrExpr expression) => expression is IrArrayLoad { Array.Type.IsArray: true } or IrCollection { Op: IrCollectionOp.ListGet };

  /// <summary>
  /// Whether the way to a row is one of rows, fields, globals and variables, none of which is given another value. What is
  /// volatile may be given one by another thread, and is read where the source reads it.
  /// </summary>
  /// <param name="place">The row, the field or the global, or what it is in.</param>
  /// <param name="given">The variables that are, or that a closure may give one.</param>
  /// <param name="written">Everything else that is.</param>
  public static bool Stays(IrExpr place, IReadOnlySet<IrLocal> given, CppWritten written) => place switch {
    IrLocalRef { Local: var local } => !given.Contains(local),
    IrGlobalRef { Global: var global } => !global.IsVolatile && !written.Globals.Contains(global),
    IrFieldLoad { Target.Type.IsObject: true } load => !load.Field.IsVolatile && !written.Fields.Contains(load.Field) && Stays(load.Target, given, written),
    _ when CppForm.IsContainer(place.Type) && IsRow(place) && IrTree.Operands(place)[0] is var holder
      => !written.Elements.Contains(place.Type) && !written.Containers.Contains(holder.Type) && !written.Grown.Contains(holder.Type) && Stays(holder, given, written),
    _ => false
  };

}
