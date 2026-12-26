using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>The parts of the places a parameter passed by reference names (#3518, ADR 0013).</summary>
internal static class CppReferences {

  /// <summary>What binding a reference evaluates: the array and the index, or the object; nothing for a variable, a global or a reference passed on.</summary>
  /// <param name="place">The place.</param>
  public static IReadOnlyList<IrExpr> Parts(IrExpr place) => place switch {
    IrLocalRef or IrGlobalRef or IrRefLoad => [],
    IrFieldLoad { Target.Type.IsObject: false } load => Parts(load.Target),
    _ => IrTree.Operands(place)
  };

  /// <summary>The array or the object whose storage a place is in, which has to live as long as the reference; <see langword="null"/> for a variable, a global or a reference passed on.</summary>
  /// <param name="place">The place.</param>
  public static IrExpr? Holder(IrExpr place) => Parts(place) is [var holder, ..] ? holder : null;

  /// <summary>A place whose parts are other expressions.</summary>
  /// <param name="place">The place.</param>
  /// <param name="parts">As many expressions as <see cref="Parts"/> gives.</param>
  public static IrExpr With(IrExpr place, IReadOnlyList<IrExpr> parts) => place switch {
    IrFieldLoad { Target.Type.IsObject: false } load => load with { Target = With(load.Target, parts) },
    _ => parts.Count == 0 ? place : IrTree.With(place, parts)
  };

  /// <summary>The variables of its own function an expression passes by reference itself, its operands aside.</summary>
  /// <param name="node">The expression.</param>
  public static IEnumerable<IrLocal> PassedBy(IrExpr node) => node is not IrCall call ? [] : call.Arguments.OfType<IrRef>()
    .Select(reference => IrReferences.Root(reference.Place)).OfType<IrLocal>().Where(local => !local.IsReference);

  /// <summary>The references the statements of a block read or write, with repetitions.</summary>
  /// <param name="block">The block.</param>
  public static IEnumerable<IrLocal> Used(IrBlock block) => IrTree.Nodes(block).OfType<IrRefLoad>().Select(load => load.Reference)
    .Concat(CppInPlace.Statements(block).OfType<IrRefStore>().Select(store => store.Reference));

}
