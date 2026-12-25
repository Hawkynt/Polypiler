using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>Copies and fills of arrays (#3082) in C#, and a copy into an array whose capacity Go leaves above its length.</summary>
internal static class GoArrayOperationCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;

    public static class Arrays {
      public static int[] Part(int[] s, int i, int[] t, int j, int n) { Array.Copy(s, i, t, j, n); return t; }
      public static int[] Front(int[] s, int[] t, int n) { Array.Copy(s, 0, t, 0, n); return t; }
      public static int[] Constant(int[] s, int[] t) { Array.Copy(s, 1, t, 2, 3); return t; }
      public static int[] Computed(int[] s, int[] t, int n) { Array.Copy(s, n + 1, t, n * 2, t.Length - n * 2); return t; }
      public static byte[] Slide(byte[] d, int i, int j, int n) { Array.Copy(d, i, d, j, n); return d; }
      public static double[] Doubles(double[] d, double x) { Array.Fill(d, x); return d; }
      public static double[] Zeros(double[] d) { Array.Fill(d, 0.0); return d; }
      public static double[] NegativeZeros(double[] d) { Array.Fill(d, -0.0); return d; }
      public static int[] Same(int[] d, int x) { Array.Fill(d, x); return d; }
      public static int[] Cleared(int[] d) { Array.Clear(d); return d; }
    }
    """;

  private static int[] Few => [1, 2, 3, 4, 5];

  /// <summary>The calls of <see cref="Source"/> the C# compiler's build answers.</summary>
  public static IReadOnlyList<PrototypeCall> Calls => [
    new("Part", [Few, 1, new int[4], 0, 3]), new("Part", [Few, 0, new int[5], 0, 5]), new("Part", [Few, 5, new int[2], 2, 0]), new("Part", [Few, 2, new int[3], 0, 3]),
    new("Front", [Few, new int[5], 5]), new("Front", [Few, new int[2], 0]), new("Front", [Few, new int[6], 2]), new("Constant", [Few, new int[5]]),
    new("Computed", [Few, new int[4], 1]), new("Computed", [Few, new int[4], 2]),
    new("Slide", [new byte[] { 1, 2, 3, 4, 5, 6 }, 0, 2, 4]), new("Slide", [new byte[] { 1, 2, 3, 4, 5, 6 }, 2, 0, 4]), new("Slide", [new byte[] { 1, 2, 3 }, 1, 1, 2]),
    new("Doubles", [new double[3], 2.5]), new("Doubles", [new double[2], double.NaN]), new("Doubles", [new double[0], 1.0]),
    new("Zeros", [new[] { 1.5, -0.0 }]), new("NegativeZeros", [new[] { 1.5, 0.0 }]), new("Same", [Few, -7]), new("Same", [Few, 0]), new("Cleared", [Few]), new("Cleared", [new int[0]])
  ];

  /// <summary>
  /// <c>copy(s, i, t, j, n)</c> with every bound of the caller, <c>kept(s, t, n)</c>, which catches the trap and gives 0, <c>back(s, t)</c> with a constant length of -1, and
  /// <c>grown(s, n)</c>, which copies <c>n</c> elements into the array of a copy, whose capacity <c>append</c> rounds up.
  /// </summary>
  public static IrModule Bounds {
    get {
      var ints = IrType.Array(IrType.I32);
      var (s, t, i, j, n) = (new IrLocal("s", ints), new IrLocal("t", ints), new IrLocal("i", IrType.I32), new IrLocal("j", IrType.I32), new IrLocal("n", IrType.I32));
      static IrExpr Read(IrLocal local) => new IrLocalRef(local);
      static IrExpr Number(int value) => new IrConst(IrType.I32, value);
      static IrStmt Copy(IrLocal from, IrExpr start, IrLocal to, IrExpr at, IrExpr length) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [Read(from), start, Read(to), at, length]));
      return new("Ranges", [
        new IrFunction("copy", true, IrType.Void, [s, i, t, j, n], [], new IrBlock([Copy(s, Read(i), t, Read(j), Read(n))])),
        new IrFunction("kept", true, IrType.I32, [s, t, n], [], new IrBlock([
          new IrTry(new IrBlock([Copy(s, Number(0), t, Number(0), Read(n))]), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([new IrReturn(Number(0))]))], null),
          new IrReturn(Number(1))
        ])),
        new IrFunction("back", true, IrType.Void, [s, t], [], new IrBlock([Copy(s, Number(1), t, Number(1), Number(-1))])),
        new IrFunction("grown", true, IrType.I32, [s, n], [t], new IrBlock([
          new IrDeclare(t, new IrIntrinsic(IrIntrinsicOp.ViewToArray, ints, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.I32), [Read(s), Number(0), Number(3)])])),
          Copy(s, Number(0), t, Number(0), Read(n)),
          new IrReturn(new IrArrayLength(Read(t)))
        ]))
      ]);
    }
  }

  private const string Outside = "trap: index out of range";

  /// <summary>Every call of <see cref="Bounds"/> with its outcome: a range outside its array traps before anything is copied, as <c>kept</c> shows (<see cref="IrIntrinsicOp.ArrayCopy"/>).</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> BoundsCalls { get; } = [
    (new("copy", [new[] { 1, 2 }, 0, new[] { 8, 9 }, 0, 2]), "void | [1,2] | [1,2]"),
    (new("copy", [new[] { 1, 2 }, 1, new[] { 8, 9 }, 0, 2]), Outside), (new("copy", [new[] { 1, 2 }, 0, new[] { 8, 9 }, 1, 2]), Outside),
    (new("copy", [new[] { 1, 2 }, -1, new[] { 8, 9 }, 0, 1]), Outside), (new("copy", [new[] { 1, 2 }, 0, new[] { 8, 9 }, -1, 1]), Outside),
    (new("copy", [new[] { 1, 2 }, 1, new[] { 8, 9 }, 1, -1]), Outside), (new("copy", [new[] { 1, 2 }, 2, new[] { 8, 9 }, 2, 0]), "void | [1,2] | [8,9]"),
    (new("copy", [new[] { 1, 2 }, 3, new[] { 8, 9 }, 0, 0]), Outside), (new("copy", [new[] { 1, 2 }, 1, new[] { 8, 9 }, 1, int.MaxValue]), Outside),
    (new("kept", [new[] { 1, 2 }, new[] { 8, 9 }, 2]), "1 | [1,2] | [1,2]"), (new("kept", [new[] { 1, 2, 3 }, new[] { 8, 9 }, 3]), "0 | [1,2,3] | [8,9]"),
    (new("back", [new[] { 1, 2 }, new[] { 8, 9 }]), Outside),
    (new("grown", [new[] { 1, 2, 3, 4, 5 }, 3]), "3 | [1,2,3,4,5]"), (new("grown", [new[] { 1, 2, 3, 4, 5 }, 4]), Outside)
  ];

}
