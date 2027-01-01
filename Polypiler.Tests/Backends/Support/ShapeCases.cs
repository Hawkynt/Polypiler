using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The cases of the records of shapes every backend that writes them is checked on (#1596, #1598,
/// #1599): maps of constant keys made records by the de-dynamicization, read, written through an
/// alias and returned as plain values, with the calls and what the interpreter answers.
/// </summary>
internal static class ShapeCases {

  internal static readonly IrType MapType = IrVariants.PayloadType(IrVariantTag.Map)!;

  internal static IrConst I(int value) => new(IrType.I32, value);

  internal static IrExpr Boxed(int value) => new IrVariantOf(IrVariantTag.I32, I(value));

  internal static IrExpr Map(IrLocal local) => new IrVariantValue(new IrLocalRef(local), IrVariantTag.Map);

  internal static IrStmt Put(IrLocal local, string key, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Map(local), new IrStrConst(key), value]));

  internal static IrExpr Get(IrLocal local, string key) => new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [Map(local), new IrStrConst(key)]);

  internal static IrExpr Number(IrExpr variant) => new IrVariantValue(variant, IrVariantTag.I32);

  /// <summary>An allocation site: a new map assigned to the local, then a put per field.</summary>
  internal static IEnumerable<IrStmt> Site(IrLocal local, params (string Key, IrExpr Value)[] fields)
    => fields.Select(field => Put(local, field.Key, field.Value)).Prepend(new IrAssign(local, new IrVariantOf(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, MapType, []))));

  internal static IrFunction Function(string name, IrType returns, IrLocal[] parameters, IrLocal[] locals, IEnumerable<IrStmt> body)
    => new(name, true, returns, parameters, locals, new IrBlock([.. locals.Select(local => (IrStmt)new IrDeclare(local, null)), .. body]));

  /// <summary><c>p = c ? {x: 1, y: 2} : {x: 3, y: 4}; return p.x * 10 + p.y</c>.</summary>
  internal static IrModule TwoLiterals() {
    var p = new IrLocal("p", IrType.Variant);
    var c = new IrLocal("c", IrType.Bool);
    return new IrModule("Shapes", [Function("F", IrType.I32, [c], [p], [
      new IrIf(new IrLocalRef(c), new IrBlock([.. Site(p, ("x", Boxed(1)), ("y", Boxed(2)))]), new IrBlock([.. Site(p, ("x", Boxed(3)), ("y", Boxed(4)))])),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, Number(Get(p, "x")), I(10)), Number(Get(p, "y"))))
    ])]);
  }

  /// <summary>
  /// The module before the de-dynamicization: <c>F(c)</c> builds one of two literals of the keys
  /// <c>x</c> and <c>y</c> and computes <c>p.x * 10 + p.y</c>; <c>Alias(n)</c> builds <c>{v: n}</c>,
  /// writes <c>v</c> through a copy and reads it through the original.
  /// </summary>
  public static IrModule Source() {
    var n = new IrLocal("n", IrType.I32);
    var a = new IrLocal("a", IrType.Variant);
    var b = new IrLocal("b", IrType.Variant);
    var alias = Function("Alias", IrType.I32, [n], [a, b], [
      .. Site(b, ("v", new IrVariantOf(IrVariantTag.I32, new IrLocalRef(n)))),
      new IrAssign(a, new IrLocalRef(b)),
      Put(a, "v", new IrVariantOf(IrVariantTag.I32, new IrBinary(IrBinaryOp.Add, new IrLocalRef(n), I(1)))),
      new IrReturn(Number(Get(b, "v")))
    ]);
    var two = TwoLiterals();
    return two with { Functions = [.. two.Functions, alias] };
  }

  /// <summary>The module with its shapes records, as the pipeline makes it.</summary>
  public static IrModule Module() => DeDynamicize.Run(Source(), VisualBasicFrontend.Semantics, DeDynamicizeOptions.Default);

  /// <summary>Every call of the cases.</summary>
  public static IReadOnlyList<(string Function, object Argument)> Calls() => [("F", true), ("F", false), ("Alias", 4), ("Alias", -2)];

  /// <summary>What the interpreter answers to a call, as the runners write it.</summary>
  public static string Expected((string Function, object Argument) call) => UnionCases.Show(IrInterpreter.Call(Source(), call.Function, [call.Argument]));

}
