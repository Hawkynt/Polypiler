using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Finds the modules that tell an <c>ArgumentOutOfRangeException</c> from the exceptions around it (#3086). The JDK has no class
/// for it: its lists throw an <c>IndexOutOfBoundsException</c>, everything else an <c>IllegalArgumentException</c>. Without a
/// handler or a type test nobody in the module sees the difference, and the classes of the JDK stay.
/// </summary>
internal static class JvmExceptionSelection {

  /// <summary>Whether the answer of a handler, a type test or a cast of the module depends on the class of an index outside a list.</summary>
  /// <param name="module">The module.</param>
  /// <returns><see langword="true"/> where one names the class, its base or that of an index outside an array.</returns>
  public static bool SelectsArgumentOutOfRange(IrModule module)
    => module.Functions.SelectMany(function => JvmLinkedTables.Statements(function.Body)).SelectMany(Selected)
      .Any(type => type == IrExceptionClass.ArgumentOutOfRangeException || type == IrExceptionClass.ArgumentException || type == IrExceptionClass.IndexOutOfRangeException);

  private static IEnumerable<IrClassType?> Selected(IrStmt statement) {
    var tested = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Select(node => node switch {
      IrTypeTest test => test.Target.ClassType,
      IrCast cast => cast.Type.ClassType,
      IrAsCast cast => cast.Type.ClassType,
      _ => null
    });
    return statement is IrTry attempt ? tested.Concat(attempt.Catches.Select(clause => clause.Class)) : tested;
  }

}
