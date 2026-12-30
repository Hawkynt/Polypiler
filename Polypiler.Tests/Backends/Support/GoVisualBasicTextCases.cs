using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;

namespace Polypiler.Backends.Testing;

/// <summary>Numbers whose text Visual Basic lays out (#4560), and the functions that write them.</summary>
internal static class GoVisualBasicTextCases {

  /// <summary>The module of <c>OfDouble(x)</c> with a point and <c>OfSingle(x)</c> with a comma.</summary>
  public static IrModule Module { get; } = new("M", [Writing("OfDouble", IrType.F64, '.'), Writing("OfSingle", IrType.F32, ',')]);

  private static IrFunction Writing(string name, IrType type, char separator) {
    var number = new IrLocal("x", type);
    return new(name, true, IrType.String, [number], [], new([new IrReturn(NumberTextOperations.VisualBasic(new IrLocalRef(number), separator))]));
  }

  // Rows 1 to 4: both forms at each end of the precision, ties in the last digit, a carry through every digit, the names.
  private static readonly double[] _numbers = [
    1.5, -0.25, 1 / 3.0, 2 / 3.0, 100, 1e14, 1e15, -1e15, 999999999999999, 999999999999999.5, 99999999999999.95, 123456789012345.5, 123456789012344.5, 9.9999999999999995, 0.99999999999999999,
    1e-5, 1.5e-7, 1e-15, 1e-16, 0.000012345678901234, 0.0123456789012345, 0.00123456789012345678, 1e20, 1e100, 1.5e-300, double.Epsilon, double.MaxValue, 0, -0.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity,
    0.5, 9999999, 10000000, 9999999.5, 1234567.5, 1234568.5, 0.1f, 1.234567e-2f, 1e-7, 1e-8, float.MaxValue, float.Epsilon
  ];

  /// <summary>The calls: the numbers above and the recorded ones of <c>tests/vectors/numtext/shortest.txt</c>.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. _numbers.Concat(NumberTextModules.Vectors().Where(vector => vector.Kind == "f64").Select(vector => BitConverter.UInt64BitsToDouble(vector.Bits))).Select(number => new PrototypeCall("OfDouble", [number])),
    .. _numbers.Select(number => (float)number).Concat(NumberTextModules.Vectors().Where(vector => vector.Kind == "f32").Select(vector => BitConverter.UInt32BitsToSingle((uint)vector.Bits))).Select(number => new PrototypeCall("OfSingle", [number]))
  ];

}
