using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// Programs that hand an array through an optional (#1798): wrapped with <see cref="IrSome"/>, taken
/// out with <see cref="IrUnwrap"/> or chosen with <see cref="IrCoalesce"/>. Each is either one whose
/// copy of the array a run could tell from sharing, with the copy a backend that copies arrays names,
/// or one no run can tell, with what <c>F()</c> returns.
/// </summary>
public static class OptionalArrayModules {

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static readonly IrType Optional = IrType.Optional(Ints);

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrNewArray New(int length) => new(Ints, I(length));

  private static IrStore Put(IrExpr array, int value) => new(array, I(0), I(value));

  private static IrArrayLoad First(IrExpr array) => new(array, I(0));

  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] body)
    => new(name, true, result, parameters, locals, new IrBlock(body));

  private static IrModule Module(params IrFunction[] functions) => new("M", functions);

  /// <summary>The programs whose copy a run could tell from sharing, each with the copy named.</summary>
  public static IReadOnlyDictionary<string, (IrModule Module, string Copy)> Refused { get; } = BuildRefused();

  /// <summary>The programs whose copies no run can tell from sharing, each with what <c>F()</c> returns.</summary>
  public static IReadOnlyDictionary<string, (IrModule Module, int Result)> Written { get; } = BuildWritten();

  /// <summary>The names of <see cref="Refused"/>, for a test case source.</summary>
  public static IEnumerable<string> RefusedNames => Refused.Keys;

  /// <summary>The names of <see cref="Written"/>, for a test case source.</summary>
  public static IEnumerable<string> WrittenNames => Written.Keys;

  private static Dictionary<string, (IrModule, string)> BuildRefused() {
    var refused = new Dictionary<string, (IrModule, string)>();

    // F(p): o = Some(p); o![0] = 7; return p[0]
    {
      var p = new IrLocal("p", Ints);
      var o = new IrLocal("o", Optional);
      refused["a parameter wrapped and changed"] = (Module(Function("F", IrType.I32, [p], [o],
        new IrDeclare(o, new IrSome(R(p))), Put(new IrUnwrap(R(o)), 7), new IrReturn(First(R(p))))), "the array p assigned to o");
    }

    // o = Some(new int[2]); b = o!; b[0] = 7; return o![0]
    {
      var o = new IrLocal("o", Optional);
      var b = new IrLocal("b", Ints);
      refused["an unwrap into a second local, changed"] = (Module(Function("F", IrType.I32, [], [o, b],
        new IrDeclare(o, new IrSome(New(2))), new IrDeclare(b, new IrUnwrap(R(o))), Put(R(b), 7), new IrReturn(First(new IrUnwrap(R(o)))))), "the array o assigned to b");
    }

    // F(p): a = new int[2]; b = p ?? a; b[0] = 7; return a[0]
    foreach (var (named, copy) in new[] { ("its fallback", "the array a assigned to b"), ("its optional", "the array p assigned to b") }) {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var b = new IrLocal("b", Ints);
      refused[$"?? into a second local, changed, naming {named}"] = (Module(Function("F", IrType.I32, [p], [a, b],
        new IrDeclare(a, New(2)), new IrDeclare(b, new IrCoalesce(R(p), R(a))), Put(R(b), 7), new IrReturn(First(R(a))))), copy);
    }

    // F(p): a = new int[2]; c = a; c[0] = 1; b = p ?? a; b[0] = 7; return a[0] - a is shared through a holder
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var c = new IrLocal("c", Ints);
      var b = new IrLocal("b", Ints);
      refused["?? of a shared array"] = (Module(Function("F", IrType.I32, [p], [a, c, b],
        new IrDeclare(a, New(2)), new IrDeclare(c, R(a)), Put(R(c), 1), new IrDeclare(b, new IrCoalesce(R(p), R(a))), Put(R(b), 7), new IrReturn(First(R(a))))),
        "the shared array a assigned to b");
    }

    // G(p) returns Some(p); F: a = new int[2]; G(a)![0] = 7; return a[0]
    {
      var p = new IrLocal("p", Ints);
      var a = new IrLocal("a", Ints);
      refused["a parameter returned wrapped"] = (Module(
        Function("G", Optional, [p], [], new IrReturn(new IrSome(R(p)))),
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(2)), Put(new IrUnwrap(new IrCall("G", Optional, [R(a)])), 7), new IrReturn(First(R(a))))),
        "the array p assigned to the result");
    }

    // G(p) returns p!; G(p ?? a)
    foreach (var (named, value) in new (string, System.Func<IrLocal, IrLocal, IrExpr>)[] {
      ("unwrapped", (p, _) => new IrUnwrap(R(p))),
      ("through ??", (p, a) => new IrCoalesce(R(p), R(a)))
    }) {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var b = new IrLocal("b", Ints);
      refused[$"an optional parameter returned {named}"] = (Module(
        Function("G", Ints, [p], [a], new IrDeclare(a, New(1)), new IrReturn(value(p, a))),
        Function("F", IrType.I32, [], [b], new IrDeclare(b, New(2)), Put(new IrCall("G", Ints, [new IrSome(R(b))]), 7), new IrReturn(First(R(b))))),
        "the array p assigned to the result");
    }

    // W(p) { p![0] = 7 }; F: a = new int[2]; W(Some(a)); return a[0]
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      refused["an array wrapped for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(new IrUnwrap(R(p)), 7)),
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(2)), new IrExprStmt(new IrCall("W", IrType.Void, [new IrSome(R(a))])), new IrReturn(First(R(a))))),
        "the array a passed to the parameter p of W");
    }

    // W(p) { p[0] = 7 }; F: o = Some(new int[2]); W(o!); return o![0]
    {
      var p = new IrLocal("p", Ints);
      var o = new IrLocal("o", Optional);
      refused["an unwrap for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("F", IrType.I32, [], [o], new IrDeclare(o, new IrSome(New(2))), new IrExprStmt(new IrCall("W", IrType.Void, [new IrUnwrap(R(o))])), new IrReturn(First(new IrUnwrap(R(o)))))),
        "the array o passed to the parameter p of W");
    }

    // W(p) { p[0] = 7 }; F(q): a = new int[2]; W(q ?? a); return a[0]
    {
      var p = new IrLocal("p", Ints);
      var q = new IrLocal("q", Optional);
      var a = new IrLocal("a", Ints);
      refused["?? for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("F", IrType.I32, [q], [a], new IrDeclare(a, New(2)), new IrExprStmt(new IrCall("W", IrType.Void, [new IrCoalesce(R(q), R(a))])), new IrReturn(First(R(a))))),
        "the array a passed to the parameter p of W");
    }

    refused["an array changed after it was made optional"] = (OptionalReferenceModules.AliasedArray(), "the array array assigned to held");
    return refused;
  }

  private static Dictionary<string, (IrModule, int)> BuildWritten() {
    var written = new Dictionary<string, (IrModule, int)>();

    // a = new int[2]; o = Some(a); o![0] = 7; return o![0] + o!.Length
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      written["an owned array moved into an optional"] = (Module(Function("F", IrType.I32, [], [a, o],
        new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))), Put(new IrUnwrap(R(o)), 7),
        new IrReturn(new IrBinary(IrBinaryOp.Add, First(new IrUnwrap(R(o))), new IrArrayLength(new IrUnwrap(R(o))))))), 9);
    }

    // a = new int[2]; o = Some(a); o![1]++; return o![1]
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      written["an element of an optional array incremented"] = (Module(Function("F", IrType.I32, [], [a, o],
        new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))),
        new IrExprStmt(new IrStep(new IrArrayLoad(new IrUnwrap(R(o)), I(1)), true, false, true)),
        new IrReturn(new IrArrayLoad(new IrUnwrap(R(o)), I(1))))), 1);
    }

    // o = Some(new int[0]); return o!.Length
    {
      var o = new IrLocal("o", Optional);
      written["an optional of an array an expression made"] = (Module(Function("F", IrType.I32, [], [o],
        new IrDeclare(o, new IrSome(New(0))), new IrReturn(new IrArrayLength(new IrUnwrap(R(o)))))), 0);
    }

    // o = Some(new int[2]); b = o!; return b.Length
    {
      var o = new IrLocal("o", Optional);
      var b = new IrLocal("b", Ints);
      written["an optional moved out by an unwrap"] = (Module(Function("F", IrType.I32, [], [o, b],
        new IrDeclare(o, new IrSome(New(2))), new IrDeclare(b, new IrUnwrap(R(o))), new IrReturn(new IrArrayLength(R(b))))), 2);
    }

    // G(): a = new int[1]; a[0] = 4; return Some(a); F: return G()![0]
    {
      var a = new IrLocal("a", Ints);
      written["an owned array returned wrapped"] = (Module(
        Function("G", Optional, [], [a], new IrDeclare(a, New(1)), Put(R(a), 4), new IrReturn(new IrSome(R(a)))),
        Function("F", IrType.I32, [], [], new IrReturn(First(new IrUnwrap(new IrCall("G", Optional, [])))))), 4);
    }

    // L(p) returns p!.Length; F: a = new int[3]; return L(Some(a))
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      written["an array wrapped for a parameter that only measures it"] = (Module(
        Function("L", IrType.I32, [p], [], new IrReturn(new IrArrayLength(new IrUnwrap(R(p))))),
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(3)), new IrReturn(new IrCall("L", IrType.I32, [new IrSome(R(a))])))), 3);
    }

    // W(p) { p![0] = 7 }; F: W(Some(new int[2])); return 0
    {
      var p = new IrLocal("p", Optional);
      written["an array made for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(new IrUnwrap(R(p)), 7)),
        Function("F", IrType.I32, [], [], new IrExprStmt(new IrCall("W", IrType.Void, [new IrSome(New(2))])), new IrReturn(I(0)))), 0);
    }

    written["an optional that keeps its array when the variable is given another"] = (OptionalReferenceModules.Rebound(), 2);
    return written;
  }

}
