using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// Programs that hand an array through an optional (#1798): wrapped with <see cref="IrSome"/>, taken
/// out with <see cref="IrUnwrap"/> or chosen with <see cref="IrCoalesce"/>. Each is one whose copy of
/// the array a run could tell from sharing, which a backend that copies arrays shares through a holder
/// (#3434) or refuses, naming the copy; or one no run can tell, with what <c>F()</c> returns.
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

  private static IrIsNone Absent(IrExpr optional) => new(optional);

  private static IrNone None() => new(Optional);

  private static IrStmt Give(string function, params IrExpr[] arguments) => new IrReturn(new IrCall(function, IrType.I32, arguments));

  /// <summary>The programs whose copy a run could tell from sharing and whose array has no holder to share, each with the copy named.</summary>
  public static IReadOnlyDictionary<string, (IrModule Module, string Copy)> Refused { get; } = BuildRefused();

  /// <summary>The programs whose array is shared through a holder (#3434), each with what <c>F()</c> returns.</summary>
  public static IReadOnlyDictionary<string, (IrModule Module, int Result)> Shared { get; } = BuildShared();

  /// <summary>The programs whose copies no run can tell from sharing, each with what <c>F()</c> returns.</summary>
  public static IReadOnlyDictionary<string, (IrModule Module, int Result)> Written { get; } = BuildWritten();

  /// <summary>The names of <see cref="Refused"/>, for a test case source.</summary>
  public static IEnumerable<string> RefusedNames => Refused.Keys;

  /// <summary>The names of <see cref="Shared"/>, for a test case source.</summary>
  public static IEnumerable<string> SharedNames => Shared.Keys;

  /// <summary>The names of <see cref="Written"/>, for a test case source.</summary>
  public static IEnumerable<string> WrittenNames => Written.Keys;

  private static Dictionary<string, (IrModule, string)> BuildRefused() {
    var refused = new Dictionary<string, (IrModule, string)>();
    var change = IrType.Function(IrType.Void, Ints);

    // F(g): o = Some(new int[2]); g(o!); return o![0] - g is a function of another script
    {
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", change);
      refused["an unwrap for a function value"] = (Module(
        Function("F", IrType.I32, [g], [o], new IrDeclare(o, new IrSome(New(2))),
          new IrExprStmt(new IrInvoke(IrType.Void, R(g), [new IrUnwrap(R(o))])), new IrReturn(First(new IrUnwrap(R(o)))))), "the array o passed to a function value");
    }

    // F(g): a = new int[2]; o = Some(a); a[0] = 1; g(o ?? a); return a[0]
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", change);
      refused["a shared optional for a function value"] = (Module(
        Function("F", IrType.I32, [g], [a, o], new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))), Put(R(a), 1),
          new IrExprStmt(new IrInvoke(IrType.Void, R(g), [new IrCoalesce(R(o), R(a))])), new IrReturn(First(R(a))))), "the shared array o passed to a function value");
    }

    return refused;
  }

  /// <summary>A class <c>Box</c> with one public field <c>Items</c>, an optional array, and its constructor's function.</summary>
  private static (IrClassType Type, IrField Items, IrFunction Constructor) Box() {
    var type = new IrClassType("Box");
    var items = new IrField("Items", Optional, false);
    type.Define([items]);
    type.DefineMembers([new IrConstructor("Box__ctor")], [], [], []);
    return (type, items, new IrFunction("Box__ctor", false, IrType.Void, [new IrLocal("self", IrType.Object(type))], [], new IrBlock([])));
  }

  private static Dictionary<string, (IrModule, int)> BuildShared() {
    var shared = new Dictionary<string, (IrModule, int)>();

    // W(p) { p[0] = 7 }; F: o = Some(new int[2]); g = W; g(o!); return o![0]
    {
      var p = new IrLocal("p", Ints);
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", IrType.Function(IrType.Void, Ints));
      shared["an unwrap for a function value of the module"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("F", IrType.I32, [], [o, g], new IrDeclare(o, new IrSome(New(2))), new IrDeclare(g, new IrFunctionRef(g.Type, "W")),
          new IrExprStmt(new IrInvoke(IrType.Void, R(g), [new IrUnwrap(R(o))])), new IrReturn(First(new IrUnwrap(R(o)))))), 7);
    }

    // W(p) { p[0] = 7 }; F: a = new int[2]; o = Some(a); a[0] = 1; g = W; g(o ?? a); return a[0]
    {
      var p = new IrLocal("p", Ints);
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", IrType.Function(IrType.Void, Ints));
      shared["?? for a function value of the module"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("F", IrType.I32, [], [a, o, g], new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))), Put(R(a), 1), new IrDeclare(g, new IrFunctionRef(g.Type, "W")),
          new IrExprStmt(new IrInvoke(IrType.Void, R(g), [new IrCoalesce(R(o), R(a))])), new IrReturn(First(R(a))))), 7);
    }

    // W(p) { p![0] = 7 }; F: o = Some(new int[2]); g = W; g(o); return o![0] - the parameter is optional
    {
      var p = new IrLocal("p", Optional);
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", IrType.Function(IrType.Void, Optional));
      shared["an optional parameter of a function value"] = (Module(
        Function("W", IrType.Void, [p], [], Put(new IrUnwrap(R(p)), 7)),
        Function("F", IrType.I32, [], [o, g], new IrDeclare(o, new IrSome(New(2))), new IrDeclare(g, new IrFunctionRef(g.Type, "W")),
          new IrExprStmt(new IrInvoke(IrType.Void, R(g), [R(o)])), new IrReturn(First(new IrUnwrap(R(o)))))), 7);
    }

    // a = new int[2]; o = Some(a); g = () => o!.Length; a[0] = 7; return o![0] + g()
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      var g = new IrLocal("g", IrType.Function(IrType.I32));
      shared["an array wrapped into a captured optional"] = (Module(Function("F", IrType.I32, [], [a, o, g],
        new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))),
        new IrDeclare(g, new IrLambda(g.Type, [o], [], [], new IrBlock([new IrReturn(new IrArrayLength(new IrUnwrap(R(o))))]))),
        Put(R(a), 7), new IrReturn(new IrBinary(IrBinaryOp.Add, First(new IrUnwrap(R(o))), new IrInvoke(IrType.I32, R(g), []))))), 9);
    }

    // H(p): o = Some(p); o![0] = 7; return p[0]
    {
      var p = new IrLocal("p", Ints);
      var o = new IrLocal("o", Optional);
      shared["a parameter wrapped and changed"] = (Module(
        Function("H", IrType.I32, [p], [o], new IrDeclare(o, new IrSome(R(p))), Put(new IrUnwrap(R(o)), 7), new IrReturn(First(R(p)))),
        Function("F", IrType.I32, [], [], Give("H", New(2)))), 7);
    }

    // o = Some(new int[2]); b = o!; b[0] = 7; return o![0]
    {
      var o = new IrLocal("o", Optional);
      var b = new IrLocal("b", Ints);
      shared["an unwrap into a second local, changed"] = (Module(Function("F", IrType.I32, [], [o, b],
        new IrDeclare(o, new IrSome(New(2))), new IrDeclare(b, new IrUnwrap(R(o))), Put(R(b), 7), new IrReturn(First(new IrUnwrap(R(o)))))), 7);
    }

    // H(p): a = new int[2]; b = p ?? a; b[0] = 7; return a[0]
    foreach (var (named, given, result) in new (string, IrExpr, int)[] { ("its fallback", None(), 7), ("its optional", new IrSome(New(2)), 0) }) {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var b = new IrLocal("b", Ints);
      shared[$"?? into a second local, changed, naming {named}"] = (Module(
        Function("H", IrType.I32, [p], [a, b], new IrDeclare(a, New(2)), new IrDeclare(b, new IrCoalesce(R(p), R(a))), Put(R(b), 7), new IrReturn(First(R(a)))),
        Function("F", IrType.I32, [], [], Give("H", given))), result);
    }

    // H(p): a = new int[2]; c = a; c[0] = 1; b = p ?? a; b[0] = 7; return a[0]
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var c = new IrLocal("c", Ints);
      var b = new IrLocal("b", Ints);
      shared["?? of a shared array"] = (Module(
        Function("H", IrType.I32, [p], [a, c, b],
          new IrDeclare(a, New(2)), new IrDeclare(c, R(a)), Put(R(c), 1), new IrDeclare(b, new IrCoalesce(R(p), R(a))), Put(R(b), 7), new IrReturn(First(R(a)))),
        Function("F", IrType.I32, [], [], Give("H", None()))), 7);
    }

    // H(p): a = new int[2]; (p ?? a)[0] = 7; return a[0]
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      shared["an element stored through ??"] = (Module(
        Function("H", IrType.I32, [p], [a], new IrDeclare(a, New(2)), Put(new IrCoalesce(R(p), R(a)), 7), new IrReturn(First(R(a)))),
        Function("F", IrType.I32, [], [], Give("H", None()))), 7);
    }

    // G(p) returns Some(p); F: a = new int[2]; G(a)![0] = 7; return a[0]
    foreach (var tested in new[] { false, true }) {
      var p = new IrLocal("p", Ints);
      var a = new IrLocal("a", Ints);
      shared[tested ? "a parameter returned wrapped, its unwrap tested" : "a parameter returned wrapped"] = (Module(
        Function("G", Optional, [p], [], new IrReturn(new IrSome(R(p)))),
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(2)), Put(new IrUnwrap(new IrCall("G", Optional, [R(a)])) { IsTested = tested }, 7), new IrReturn(First(R(a))))), 7);
    }

    // G(p) returns p!; G(p ?? a)
    foreach (var (named, value) in new (string, System.Func<IrLocal, IrLocal, IrExpr>)[] {
      ("unwrapped", (p, _) => new IrUnwrap(R(p))),
      ("through ??", (p, a) => new IrCoalesce(R(p), R(a)))
    }) {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var b = new IrLocal("b", Ints);
      shared[$"an optional parameter returned {named}"] = (Module(
        Function("G", Ints, [p], [a], new IrDeclare(a, New(1)), new IrReturn(value(p, a))),
        Function("F", IrType.I32, [], [b], new IrDeclare(b, New(2)), Put(new IrCall("G", Ints, [new IrSome(R(b))]), 7), new IrReturn(First(R(b))))), 7);
    }

    // W(p) { p![0] = 7 }; F: a = new int[2]; W(Some(a)); return a[0]
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      shared["an array wrapped for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(new IrUnwrap(R(p)), 7)),
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(2)), new IrExprStmt(new IrCall("W", IrType.Void, [new IrSome(R(a))])), new IrReturn(First(R(a))))), 7);
    }

    // W(p) { p![0] = 7 }; F: o = Some(new int[2]); W(o); return o![0]
    {
      var p = new IrLocal("p", Optional);
      var o = new IrLocal("o", Optional);
      shared["an optional for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(new IrUnwrap(R(p)), 7)),
        Function("F", IrType.I32, [], [o], new IrDeclare(o, new IrSome(New(2))), new IrExprStmt(new IrCall("W", IrType.Void, [R(o)])), new IrReturn(First(new IrUnwrap(R(o)))))), 7);
    }

    // W(p) { p[0] = 7 }; F: o = Some(new int[2]); W(o!); return o![0]
    {
      var p = new IrLocal("p", Ints);
      var o = new IrLocal("o", Optional);
      shared["an unwrap for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("F", IrType.I32, [], [o], new IrDeclare(o, new IrSome(New(2))), new IrExprStmt(new IrCall("W", IrType.Void, [new IrUnwrap(R(o))])), new IrReturn(First(new IrUnwrap(R(o)))))), 7);
    }

    // W(p) { p[0] = 7 }; H(q): a = new int[2]; W(q ?? a); return a[0]
    {
      var p = new IrLocal("p", Ints);
      var q = new IrLocal("q", Optional);
      var a = new IrLocal("a", Ints);
      shared["?? for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("H", IrType.I32, [q], [a], new IrDeclare(a, New(2)), new IrExprStmt(new IrCall("W", IrType.Void, [new IrCoalesce(R(q), R(a))])), new IrReturn(First(R(a)))),
        Function("F", IrType.I32, [], [], Give("H", None()))), 7);
    }

    // W(p) { p[0] = 7 }; H(c): a = new int[2]; b = new int[2]; W(c ? a : b); return a[0]
    {
      var p = new IrLocal("p", Ints);
      var c = new IrLocal("c", IrType.Bool);
      var a = new IrLocal("a", Ints);
      var b = new IrLocal("b", Ints);
      shared["a conditional for a parameter that changes it"] = (Module(
        Function("W", IrType.Void, [p], [], Put(R(p), 7)),
        Function("H", IrType.I32, [c], [a, b], new IrDeclare(a, New(2)), new IrDeclare(b, New(2)), new IrExprStmt(new IrCall("W", IrType.Void, [new IrConditional(R(c), R(a), R(b))])), new IrReturn(First(R(a)))),
        Function("F", IrType.I32, [], [], Give("H", new IrConst(IrType.Bool, 1)))), 7);
    }

    shared["an array changed after it was made optional"] = (OptionalReferenceModules.AliasedArray(), 7);

    // H(c): a = new int[2]; o = c ? Some(a) : none; a[0] = 7; return o is none ? -1 : o![0]
    foreach (var given in new[] { true, false }) {
      var c = new IrLocal("c", IrType.Bool);
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      shared[given ? "an array or none, the array" : "an array or none, none"] = (Module(
        Function("H", IrType.I32, [c], [a, o], new IrDeclare(a, New(2)), new IrDeclare(o, new IrConditional(R(c), new IrSome(R(a)), None())), Put(R(a), 7),
          new IrReturn(new IrConditional(Absent(R(o)), I(-1), First(new IrUnwrap(R(o)) { IsTested = true })))),
        Function("F", IrType.I32, [], [], Give("H", new IrConst(IrType.Bool, given ? 1 : 0)))), given ? 7 : -1);
    }

    // a = new int[0]; o = Some(a); Fill(a, 1); return o is none ? -1 : o!.Length
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      shared["an array of no elements is not none"] = (Module(Function("F", IrType.I32, [], [a, o],
        new IrDeclare(a, New(0)), new IrDeclare(o, new IrSome(R(a))), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [R(a), I(1)])),
        new IrReturn(new IrConditional(Absent(R(o)), I(-1), new IrArrayLength(new IrUnwrap(R(o))))))), 0);
    }

    // a = new int[2]; o = Some(a); o![0]++; Fill(o!, ...) reaches a: return a[0] * 10 + a[1]
    {
      var a = new IrLocal("a", Ints);
      var o = new IrLocal("o", Optional);
      shared["an optional incremented and filled"] = (Module(Function("F", IrType.I32, [], [a, o],
        new IrDeclare(a, New(2)), new IrDeclare(o, new IrSome(R(a))), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [new IrUnwrap(R(o)), I(3)])),
        new IrExprStmt(new IrStep(new IrArrayLoad(new IrUnwrap(R(o)), I(0)), true, false, true)),
        new IrReturn(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, First(R(a)), I(10)), new IrArrayLoad(R(a), I(1)))))), 43);
    }

    // Get(b) returns b.Items; F: b = new Box(); a = new int[2]; n = b.Items is none ? 100 : 0; b.Items = Some(a); a[0] = 7; return n + Get(b)![0]
    {
      var (type, items, constructor) = Box();
      var self = new IrLocal("self", IrType.Object(type));
      var b = new IrLocal("b", IrType.Object(type));
      var a = new IrLocal("a", Ints);
      var n = new IrLocal("n", IrType.I32);
      shared["an optional field given an array and returned"] = (new IrModule("M", [constructor,
        Function("Get", Optional, [self], [], new IrReturn(new IrFieldLoad(R(self), items))),
        Function("F", IrType.I32, [], [b, a, n], new IrDeclare(b, new IrNew(IrType.Object(type), type.Constructors[0], [])), new IrDeclare(a, New(2)),
          new IrDeclare(n, new IrConditional(Absent(new IrFieldLoad(R(b), items)), I(100), I(0))),
          new IrFieldStore(R(b), items, new IrSome(R(a))), Put(R(a), 7),
          new IrReturn(new IrBinary(IrBinaryOp.Add, R(n), First(new IrUnwrap(new IrCall("Get", Optional, [R(b)]))))))]) { Types = [type] }, 107);
    }

    // b = new Box(); b.Items = Some(new int[2]); b.Items![0] = 7; b.Items![0]++; n = b.Items![0]; b.Items = none; return b.Items is none ? n : -1
    {
      var (type, items, constructor) = Box();
      var b = new IrLocal("b", IrType.Object(type));
      var n = new IrLocal("n", IrType.I32);
      IrExpr held = new IrUnwrap(new IrFieldLoad(R(b), items));
      shared["an element stored through an optional field"] = (new IrModule("M", [constructor,
        Function("F", IrType.I32, [], [b, n], new IrDeclare(b, new IrNew(IrType.Object(type), type.Constructors[0], [])),
          new IrFieldStore(R(b), items, new IrSome(New(2))), Put(held, 7), new IrExprStmt(new IrStep(new IrArrayLoad(held, I(0)), true, false, true)),
          new IrDeclare(n, First(held)), new IrFieldStore(R(b), items, None()),
          new IrReturn(new IrConditional(Absent(new IrFieldLoad(R(b), items)), R(n), I(-1))))]) { Types = [type] }, 8);
    }

    // g = none; F: a = new int[2]; g = Some(a); a[0] = 7; return g![0]
    {
      var g = new IrGlobal("g", Optional, None());
      var a = new IrLocal("a", Ints);
      shared["an optional global given an array"] = (new IrModule("M", [
        Function("F", IrType.I32, [], [a], new IrDeclare(a, New(2)), new IrGlobalAssign(g, new IrSome(R(a))), Put(R(a), 7), new IrReturn(First(new IrUnwrap(new IrGlobalRef(g)))))
      ]) { Globals = [g] }, 7);
    }

    return shared;
  }

  /// <summary>
  /// <c>F(give, at, store)</c>: an array of two shared with an optional, or none, whose element
  /// <c>at</c> is stored through the untested unwrap or read.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule Trapping() {
    var give = new IrLocal("give", IrType.Bool);
    var at = new IrLocal("at", IrType.I32);
    var store = new IrLocal("store", IrType.Bool);
    var a = new IrLocal("a", Ints);
    var o = new IrLocal("o", Optional);
    return Module(Function("F", IrType.I32, [give, at, store], [a, o],
      new IrDeclare(a, New(2)), new IrDeclare(o, new IrConditional(R(give), new IrSome(R(a)), None())), Put(R(a), 5),
      new IrIf(R(store), new IrBlock([new IrStore(new IrUnwrap(R(o)), R(at), I(9)), new IrReturn(new IrArrayLoad(R(a), R(at)))]), null),
      new IrReturn(new IrArrayLoad(new IrUnwrap(R(o)), R(at)))));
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

    // o = none; return o is none ? 1 : 0
    {
      var o = new IrLocal("o", Optional);
      written["an optional of no array"] = (Module(Function("F", IrType.I32, [], [o],
        new IrDeclare(o, None()), new IrReturn(new IrConditional(Absent(R(o)), I(1), I(0))))), 1);
    }

    // R(p) returns p is none ? 0 : p![0]; F: a = new int[2]; a[0] = 6; n = R(Some(a)); a[0] = 1; return n - aliased by a parameter that only reads
    {
      var p = new IrLocal("p", Optional);
      var a = new IrLocal("a", Ints);
      var n = new IrLocal("n", IrType.I32);
      written["an array wrapped for a parameter that tests and reads it"] = (Module(
        Function("R", IrType.I32, [p], [], new IrReturn(new IrConditional(Absent(R(p)), I(0), First(new IrUnwrap(R(p)) { IsTested = true })))),
        Function("F", IrType.I32, [], [a, n], new IrDeclare(a, New(2)), Put(R(a), 6), new IrDeclare(n, new IrCall("R", IrType.I32, [new IrSome(R(a))])), Put(R(a), 1), new IrReturn(R(n)))), 6);
    }

    written["an optional that keeps its array when the variable is given another"] = (OptionalReferenceModules.Rebound(), 2);
    return written;
  }

}
