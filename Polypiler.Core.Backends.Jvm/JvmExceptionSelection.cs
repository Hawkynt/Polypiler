using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Finds the exception classes a module tells apart where the JDK does not (#3086, #3094): it has one class for several of the
/// IR, or throws another one. Without a handler or a type test nobody in the module sees the difference, and the classes of the
/// JDK stay.
/// </summary>
internal static class JvmExceptionSelection {

  /// <summary>Every class a handler, a type test or a cast of the module names.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The classes, those of the library and of the module.</returns>
  public static IReadOnlySet<IrClassType> Named(IrModule module)
    => module.Functions.SelectMany(function => JvmLinkedTables.Statements(function.Body)).SelectMany(Selected).OfType<IrClassType>().ToHashSet();

  /// <summary>
  /// The JDK class a class of the module's own extends, for each library class that needs one: the answer of a handler, a type
  /// test or a cast depends on it.
  /// </summary>
  /// <param name="named">The classes the module names.</param>
  /// <returns>The base by the library class; empty where the classes of the JDK do.</returns>
  public static IReadOnlyDictionary<IrClassType, string> OwnClasses(IReadOnlySet<IrClassType> named) {
    var own = new Dictionary<IrClassType, string>();
    // The lists of the JDK throw an IndexOutOfBoundsException, everything else an IllegalArgumentException.
    if (named.Contains(IrExceptionClass.ArgumentOutOfRangeException) || named.Contains(IrExceptionClass.ArgumentException) || named.Contains(IrExceptionClass.IndexOutOfRangeException))
      own[IrExceptionClass.ArgumentOutOfRangeException] = JvmTypeMapper.ExceptionInternalName(IrExceptionClass.ArgumentException);

    foreach (var arithmetic in new[] { IrExceptionClass.DivideByZeroException, IrExceptionClass.OverflowException })
      if (named.Contains(arithmetic))
        own[arithmetic] = JvmTypeMapper.ExceptionInternalName(IrExceptionClass.ArithmeticException);

    // A NumberFormatException is an IllegalArgumentException.
    if (named.Contains(IrExceptionClass.ArgumentException))
      own[IrExceptionClass.FormatException] = JvmTypeMapper.RuntimeExceptionClass;

    // Else it is the RuntimeException every other one extends.
    if (named.Contains(IrExceptionClass.AssertionException))
      own[IrExceptionClass.AssertionException] = JvmTypeMapper.RuntimeExceptionClass;

    return own;
  }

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
