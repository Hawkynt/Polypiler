using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Backends.Testing;

/// <summary>
/// A new array of a union (#3015) holds its first member's zero in every element, as the interpreter fills it: the cases of the unions
/// whose first member is a 32-bit integer, a double and a truth value, beside a string. Each function makes an array of <c>n</c>
/// elements and reads element <c>j</c>: its payload for the tag 0 (a double or a truth value as 0 for its zero, 1 otherwise), else its tag times 1000. Every public function takes and returns <c>i32</c>.
/// </summary>
internal static class FreshUnionCases {

  /// <summary>The unions, each with the name of its function.</summary>
  public static readonly (string Function, IrType Union)[] Unions = [
    ("FreshInt", IrType.Union(IrType.I32, IrType.String)),
    ("FreshDouble", IrType.Union(IrType.F64, IrType.String)),
    ("FreshTruth", IrType.Union(IrType.Bool, IrType.String))
  ];

  /// <summary>The module of the cases.</summary>
  public static IrModule Module() => new("FreshUnions", [.. Unions.Select(each => Function(each.Function, each.Union)), Counted()]);

  /// <summary>An array of a union nothing else of the module names, neither a value nor a variable: only its length is read.</summary>
  private static IrFunction Counted() {
    var length = new IrLocal("n", IrType.I32);
    return new IrFunction("FreshCount", true, IrType.I32, [length], [], new IrBlock([
      new IrReturn(new IrArrayLength(new IrNewArray(IrType.Array(IrType.Union(IrType.BigInt, IrType.Bool)), new IrLocalRef(length))))
    ]));
  }

  private static IrFunction Function(string name, IrType union) {
    var (fresh, length, at, element) = (new IrLocal("a", IrType.Array(union)), new IrLocal("n", IrType.I32), new IrLocal("j", IrType.I32), new IrLocal("e", union));
    var first = union.UnionType!.Members[0];
    IrExpr payload = new IrUnionValue(new IrLocalRef(element), 0) { IsTested = true };
    payload = first == IrType.Bool ? new IrConditional(payload, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0))
      : first == IrType.I32 ? payload : new IrConditional(new IrBinary(IrBinaryOp.Equal, payload, new IrConst(IrType.F64, 0)), new IrConst(IrType.I32, 0), new IrConst(IrType.I32, 1));
    var tag = new IrUnionTagOf(new IrLocalRef(element));
    return new IrFunction(name, true, IrType.I32, [length, at], [fresh, element], new IrBlock([
      new IrDeclare(fresh, new IrNewArray(IrType.Array(union), new IrLocalRef(length))),
      new IrDeclare(element, new IrArrayLoad(new IrLocalRef(fresh), new IrLocalRef(at))),
      new IrReturn(new IrConditional(new IrBinary(IrBinaryOp.Equal, tag, new IrConst(IrType.I32, 0)), payload,
        new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrUnionTagOf(new IrLocalRef(element)), new IrConst(IrType.I32, 1000)), new IrConst(IrType.I32, 0))))
    ]));
  }

  /// <summary>Every call: an array of one element and the last of eight, and the lengths.</summary>
  public static IReadOnlyList<(string Function, int[] Arguments)> Calls()
    => [.. Unions.SelectMany(each => new (string, int[])[] { (each.Function, [1, 0]), (each.Function, [8, 7]) }), ("FreshCount", [0]), ("FreshCount", [3])];
}
