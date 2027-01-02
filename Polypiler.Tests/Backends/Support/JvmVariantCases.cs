using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Values of the dynamic type on the JVM (#4881): the modules of <see cref="GoVariantCases"/>, called through the Java program of
/// <see cref="JvmNumberTextCases"/>.
/// </summary>
internal static class JvmVariantCases {

  /// <summary>The outcomes of the printed lines as the interpreter names them: the cast that is invalid is a <c>ClassCastException</c>, the read of no object a <c>NullPointerException</c>.</summary>
  /// <param name="output">What the program printed.</param>
  /// <param name="module">The module the calls are of.</param>
  /// <param name="calls">The calls.</param>
  /// <returns>An outcome for every call.</returns>
  public static IReadOnlyList<string> Outcomes(string output, IrModule module, IReadOnlyList<PrototypeCall> calls) {
    var functions = module.Functions.ToDictionary(function => function.Name);
    return [.. JvmNumberTextCases.Outcomes(output, calls, method => functions[method].ReturnType.Kind == IrTypeKind.I32 ? typeof(int) : typeof(string))
      .Select(outcome => outcome switch {
        "java.lang.ClassCastException" => PrototypeFixture.Trap(IrTrap.InvalidCast),
        "java.lang.NullPointerException" => PrototypeFixture.Trap(IrTrap.NullReference),
        _ => outcome
      })];
  }

}
