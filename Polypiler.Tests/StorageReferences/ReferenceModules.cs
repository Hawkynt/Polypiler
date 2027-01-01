using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Tests.StorageReferences;

/// <summary>The modules the tests of references (ADR 0013) run, verify and lower.</summary>
internal static class ReferenceModules {

  public static IrConst I32(long value) => new(IrType.I32, value);

  public static IrBinary Add(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);

  public static IrLocal Reference(string name, IrLocalMode mode, IrType? type = null) => new(name, type ?? IrType.I32) { Mode = mode };

  public static IrRef Ref(IrLocal local) => new(new IrLocalRef(local));

  public static IrRef Ref(IrExpr place) => new(place);

  public static IrRef Forward(IrLocal reference) => new(new IrRefLoad(reference));

  public static IrStmt Call(string function, params IrExpr[] arguments) => new IrExprStmt(new IrCall(function, IrType.Void, arguments));

  /// <summary><c>static void Inc(ref int x) => x++;</c></summary>
  public static IrFunction Inc() {
    var x = Reference("x", IrLocalMode.Ref);
    return new("Inc", false, IrType.Void, [x], [], new IrBlock([new IrRefStore(x, Add(new IrRefLoad(x), I32(1))), new IrReturn(null)]));
  }

  /// <summary><c>static void Both(ref int a, ref int b) { a += 1; b += 10; }</c>: two references that may name one place.</summary>
  public static IrFunction Both() {
    var a = Reference("a", IrLocalMode.Ref);
    var b = Reference("b", IrLocalMode.Ref);
    return new("Both", false, IrType.Void, [a, b], [], new IrBlock([
      new IrRefStore(a, Add(new IrRefLoad(a), I32(1))),
      new IrRefStore(b, Add(new IrRefLoad(b), I32(10))),
      new IrReturn(null)
    ]));
  }

  /// <summary><c>static int Look(in int x, ref int y) { y += 10; return x; }</c>: a read through <c>in</c> after the place was written by another path.</summary>
  public static IrFunction Look() {
    var x = Reference("x", IrLocalMode.In);
    var y = Reference("y", IrLocalMode.Ref);
    return new("Look", false, IrType.I32, [x, y], [], new IrBlock([
      new IrRefStore(y, Add(new IrRefLoad(y), I32(10))),
      new IrReturn(new IrRefLoad(x))
    ]));
  }

  /// <summary><c>static bool Half(int v, out int h) { h = v / 2; return v % 2 == 0; }</c></summary>
  public static IrFunction Half() {
    var v = new IrLocal("v", IrType.I32);
    var h = Reference("h", IrLocalMode.Out);
    return new("Half", false, IrType.Bool, [v, h], [], new IrBlock([
      new IrRefStore(h, new IrBinary(IrBinaryOp.Divide, new IrLocalRef(v), I32(2))),
      new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.Remainder, new IrLocalRef(v), I32(2)), I32(0)))
    ]));
  }

  /// <summary><c>static void Twice(ref int x) { Inc(ref x); Inc(ref x); }</c>: a reference passed on.</summary>
  public static IrFunction Twice() {
    var x = Reference("x", IrLocalMode.Ref);
    return new("Twice", false, IrType.Void, [x], [], new IrBlock([Call("Inc", Forward(x)), Call("Inc", Forward(x)), new IrReturn(null)]));
  }

  /// <summary><c>static void Ignore(ref int x) { }</c></summary>
  public static IrFunction Ignore() {
    var x = Reference("x", IrLocalMode.Ref);
    return new("Ignore", false, IrType.Void, [x], [], new IrBlock([new IrReturn(null)]));
  }

  /// <summary>A public function that returns an <c>int</c> from its statements, over the given locals.</summary>
  public static IrFunction Entry(string name, IReadOnlyList<IrLocal> locals, params IrStmt[] statements)
    => new(name, true, IrType.I32, [], locals, new IrBlock(statements));

  /// <summary>A module of the helpers above and the given functions.</summary>
  public static IrModule Module(params IrFunction[] functions)
    => new("M", [Inc(), Both(), Look(), Half(), Twice(), Ignore(), .. functions]);

  /// <summary>Every <see cref="IrRefStore"/> and reference of a module, for a test that a lowering left none.</summary>
  public static bool HasReferences(IrModule module) => module.Functions.Any(IrReferences.Uses);

}
