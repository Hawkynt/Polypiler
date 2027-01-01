using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Parameters passed by <c>ref</c>, <c>out</c> and <c>in</c> (#3186): every place a reference may name and every type a
/// decoder passes, two references to one place, references passed on, reads of a variable around the calls that write it,
/// and the traps where a reference is bound.
/// </summary>
internal static class GoReferenceCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System.Collections.Generic;

    public sealed class Box { public int Value; public byte[] Data; public Box Next; public Box(int value) { Value = value; } }

    public static class S {
      static int _total;
      static string _name = "a";
      static byte[] Data() => new byte[] { 3, 0x81, 0x82, 5, 200, 7, 9, 0xff, 0x7f, 1 };

      static int Byte(byte[] data, ref int pos) { var value = data[pos]; pos++; return value; }
      static int Var(byte[] data, ref int pos) { var result = 0; var shift = 0; while (true) { int b = Byte(data, ref pos); result |= (b & 127) << shift; if (b < 128) return result; shift += 7; } }
      static bool TryVar(byte[] data, ref int pos, out int value) { value = 0; if (pos >= data.Length) return false; value = Var(data, ref pos); return true; }
      static int Next(ref int x) { x = x * 2 + 1; return x; }
      static void Ignore(ref int x) { }
      static void Swap(ref byte a, ref byte b) { var t = a; a = b; b = t; }
      static void Both(ref int a, ref int b) { a += 10; b += 100; a -= b; }
      static int Look(in int x, ref int y) { y += 10; return x; }
      static int Triple(in int x) => x * 3;
      static int Length(in string s) => s.Length;
      static void Mix(ref uint a, ref ulong b, int by) { a ^= (uint)b; a <<= by; b >>= by; b += a; a |= 1; a &= 0xfffffff0; b *= 3; b /= 7; b %= 1000003; }
      static void Half(ref float f, ref double d, ref bool odd) { f /= 2; d = d * 0.5 + f; odd = !odd; }
      static void Rename(ref string s, int k) { if (k == 0) s = ""; else if (k == 1) s = "one"; else s = s + k; }
      static bool Named(string s) => s.Length > 0;
      static void Name(out string s, bool any) { s = any ? "any" : "none"; }
      static void Plain(ref string s) { s = s + "!"; }
      static void Grow(ref byte[] a, int n) { var b = new byte[n]; for (var i = 0; i < a.Length && i < n; ++i) b[i] = a[i]; a = b; }
      static void Drop(ref byte[] a) { a = null; }
      static void Follow(ref Box b) { b = b.Next; }
      static void Fresh(ref List<int> l, int k) { if (k > 1) l = new List<int> { k }; l.Add(k + 1); }
      static void Set(ref int x, int k) { x = k > 2 ? x + k : k; }
      static int Sum(int a, int b, int c) => a * 10000 + b * 100 + c;

      public static int Decode(int start) { var data = Data(); var pos = start; var sum = 0; while (TryVar(data, ref pos, out var value)) sum = sum * 31 + value; return sum * 100 + pos; }
      public static int Before(int k) { var x = k; return x + Next(ref x); }
      public static int Behind(int k) { var x = k; return Next(ref x) + x; }
      public static int Around(int k) { var x = k; return (x + 1) * 1000 + Next(ref x) * 10 + (x - 1); }
      public static int Twice(int k) { var x = k; return Next(ref x) * 1000 + Next(ref x); }
      public static int Added(int k) { var x = k; x += Next(ref x); return x; }
      public static int Arguments(int k) { var x = k; return Sum(x, Next(ref x), x); }
      public static int Store(int k) { var pos = 0; var a = new int[4]; a[pos] = Next(ref pos) + k; a[pos] += Next(ref pos); return a[0] * 1000 + a[1] * 10 + pos; }
      public static int Condition(int k) { var x = k; return x > 1 && Next(ref x) > 5 ? x : -x; }
      public static int Choice(int k) { var x = k; var y = k > 1 ? Next(ref x) : x; return y * 100 + x; }
      public static int Counter(int k) { var s = 0; for (var i = 0; i < k; i++) { s += i; if (i % 3 == 1) Next(ref i); } return s; }
      public static int While(int k) { var i = 0; while (Next(ref i) < k) { if (i == 3) continue; _total = i; } return i; }
      public static int Element(int i) { var a = new int[] { 5, 6, 7 }; return Next(ref a[i]) * 1000 + a[0] + a[1] + a[2]; }
      public static int Unused(int i) { var a = new int[] { 5, 6, 7 }; Ignore(ref a[i]); return a.Length; }
      public static int Bytes(int i) { var a = new byte[] { 1, 2, 3 }; Swap(ref a[i], ref a[2]); return a[0] * 100 + a[1] * 10 + a[2]; }
      public static int Order(int k) { var a = new int[] { 1, 2, 3 }; var i = 0; Both(ref a[i], ref a[Next(ref i)]); return a[0] * 1000 + a[1] + i + k; }
      public static int Field(int k) { var b = new Box(k); b.Next = new Box(2); Both(ref b.Value, ref b.Next.Value); return b.Value * 1000 + b.Next.Value; }
      public static int Missing(int k) { var b = new Box(0); if (k > 0) b.Next = b; Ignore(ref b.Next.Value); return k; }
      public static int Global(int k) { _total = k; Both(ref _total, ref _total); return _total * 10 + Next(ref _total); }
      public static int Aliased(int k) { var x = k; Both(ref x, ref x); return x + Look(in x, ref x); }
      public static int Forward(int k) { var x = k; Again(ref x); return x; }
      static void Again(ref int x) { Next(ref x); Both(ref x, ref x); Ignore(ref x); }
      public static int Value(int k) { var x = k; return Triple(in x) + Triple(x + 1) + Triple(5) + Length("") + Length("abc"); }
      public static string Wide(int k) { uint a = 0x89abcdef; ulong b = 0xfedcba9876543210; Mix(ref a, ref b, k); Mix(ref a, ref b, k + 3); return a + " " + b; }
      public static double Real(int k) { float f = k; double d = k; var odd = k > 1; Half(ref f, ref d, ref odd); Half(ref f, ref d, ref odd); if (odd) d += 100; return d + f; }
      public static string Text(int k) { var s = "x"; Rename(ref s, k); if (!Named(s)) return "none"; Rename(ref s, k + 1); return s; }
      public static string TextOut(int k) { var any = k > 1; Name(out var s, any); return s; }
      public static string TextPlain(int k) { var s = "p"; Plain(ref s); Plain(ref _name); return s + _name.Length * 0; }
      public static string TextElement(int k) { var a = new string[] { "p", "q" }; Rename(ref a[1], k); return a[0] + a[1]; }
      public static int Array(int k) { var a = new byte[] { 1, 2, 3 }; Grow(ref a, k); var s = a.Length * 100; foreach (var x in a) s += x; return s; }
      public static int ArrayField(int k) { var b = new Box(0); b.Data = new byte[] { 4 }; Grow(ref b.Data, k); if (k == 2) Drop(ref b.Data); return b.Data == null ? -1 : b.Data.Length; }
      public static int Dropped(int k) { var a = new byte[k]; if (a.Length > 1) Drop(ref a); return a.Length; }
      public static int Object(int k) { var b = new Box(1); b.Next = new Box(2); for (var i = 0; i < k; ++i) Follow(ref b); return b.Value; }
      public static int List(int k) { var l = new List<int>(); l.Add(k); var held = l; Fresh(ref l, k); l[0] = 9; return l.Count * 100 + held.Count * 10 + l[0]; }
      public static int Chosen(int k) { var x = 5; Set(ref x, k); return x; }
      public static int Outs(int k) { var data = Data(); var pos = k; var a = new int[1]; var ok = TryVar(data, ref pos, out a[0]); TryVar(data, ref pos, out _); return a[0] * 1000 + pos * 10 + (ok ? 1 : 0); }
    }
    """;

  private static readonly string[] _functions = [
    "Decode", "Before", "Behind", "Around", "Twice", "Added", "Arguments", "Store", "Condition", "Choice", "Counter", "While", "Element", "Unused", "Bytes", "Order", "Field", "Missing", "Global",
    "Aliased", "Forward", "Value", "Wide", "Real", "Text", "TextOut", "TextPlain", "TextElement", "Array", "ArrayField", "Dropped", "Object", "List", "Chosen", "Outs"
  ];

  /// <summary>Every function on both sides of each number it asks for, of the bounds of its arrays and of the end of its data.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. _functions.SelectMany(function => new[] { 0, 1, 2, 3, 4 }.Select(k => new PrototypeCall(function, [k]))), new("Element", [-1]), new("Unused", [-1]), new("Decode", [8]), new("Decode", [10])];

  private static readonly IrType _texts = IrType.Array(IrType.String);

  private static IrConst I(long value) => new(IrType.I32, value);

  private static IrConst F(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrRef To(IrLocal local) => new(R(local));

  private static IrBinary Bin(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBlock Block(params IrStmt[] statements) => new(statements);

  private static IrStmt Do(string function, params IrExpr[] arguments) => new IrExprStmt(new IrCall(function, IrType.Void, arguments));

  private static IrLocal By(IrLocalMode mode, string name, IrType type) => new(name, type) { Mode = mode };

  private static IrFunction Function(string name, bool isPublic, IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] body) => new(name, isPublic, result, parameters, locals, Block(body));

  private static IrCollection List(IrCollectionOp op, IrType result, params IrExpr[] arguments) => new(op, result, arguments);

  /// <summary>
  /// What no C# source the frontend takes gives: strings that may be <c>null</c> and structs passed by reference, a value
  /// passed <c>in</c> beside a reference to the variable it was read from, reference locals, and variables whose
  /// references a call writes behind what the backend would otherwise know of them.
  /// </summary>
  public static IrModule Module { get; } = Built();

  private static IrModule Built() {
    var point = new IrStructType("Point");
    point.Define([new IrField("X", IrType.I32, false), new IrField("Y", IrType.I32, false)]);
    var (points, struct_) = (IrType.Array(IrType.Struct(point)), IrType.Struct(point));
    IrLocal k = new("k", IrType.I32), s = new("s", IrType.String), a = new("a", _texts), i = new("i", IrType.I32), x = new("x", IrType.F64), p = new("p", struct_), ps = new("ps", points), n = new("n", IrType.I32),
      ints = new("ints", IrType.Array(IrType.I32)), l = new("l", IrType.List(IrType.I32));
    IrLocal text = By(IrLocalMode.Ref, "text", IrType.String), texts = By(IrLocalMode.Ref, "texts", _texts), moved = By(IrLocalMode.Ref, "moved", struct_), number = By(IrLocalMode.Ref, "number", IrType.F64),
      whole = By(IrLocalMode.Ref, "whole", IrType.I32), seen = By(IrLocalMode.In, "seen", IrType.I32), list = By(IrLocalMode.Ref, "list", l.Type), at = By(IrLocalMode.Ref, "at", IrType.I32);
    IrExpr Size(IrExpr value) => new IrConditional(new IrIsNull(value), I(-1), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [value]));
    IrExpr Pair(IrExpr first, IrExpr second) => Add(Bin(IrBinaryOp.Multiply, first, I(100)), second);
    IrExpr Texts(params IrExpr[] values) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, _texts, values);
    IrExpr Ints(params long[] values) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, ints.Type, [.. values.Select(I)]);
    IrExpr Clamp(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Saturate);
    var inside = Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(ints))), new IrConvert(IrType.U32, Clamp(R(x)))),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(R(x))), R(x)));
    var other = new IrLocal("other", struct_);
    return new IrModule("Places", [
      Function("Clear", false, IrType.Void, [text, k], [], new IrIf(Bin(IrBinaryOp.Equal, R(k), I(0)), Block(new IrRefStore(text, new IrNull(IrType.String))), Block(new IrRefStore(text, new IrStrConst("text"))))),
      Function("Hollow", false, IrType.Void, [texts, k], [], new IrRefStore(texts, Texts(new IrStrConst("a"), new IrNull(IrType.String))), Do("Clear", new IrRef(new IrArrayLoad(new IrRefLoad(texts), R(k))), I(1))),
      Function("Move", false, IrType.Void, [moved, k], [],
        new IrFieldStore(new IrRefLoad(moved), point.Fields[0], Add(new IrFieldLoad(new IrRefLoad(moved), point.Fields[0]), R(k))), Do("Bump", new IrRef(new IrFieldLoad(new IrRefLoad(moved), point.Fields[1])))),
      Function("Bump", false, IrType.Void, [whole], [], new IrRefStore(whole, Add(new IrRefLoad(whole), I(1))), new IrRefStore(whole, new IrRefLoad(whole))),
      Function("Skip", false, IrType.Void, [number, k], [], new IrRefStore(number, Add(new IrRefLoad(number), Bin(IrBinaryOp.Multiply, F(0.5), new IrConvert(IrType.F64, R(k)))))),
      Function("Look", false, IrType.I32, [seen, whole], [], Do("Bump", new IrRef(new IrRefLoad(whole))), new IrReturn(new IrRefLoad(seen))),
      Function("Empty", false, IrType.Void, [list, k], [], new IrIf(Bin(IrBinaryOp.Greater, R(k), I(1)), Block(new IrRefStore(list, List(IrCollectionOp.ListOf, l.Type, I(1), I(2), I(3)))), null)),
      Function("Null", true, IrType.I32, [k], [s], new IrDeclare(s, new IrStrConst("ab")), Do("Clear", To(s), R(k)), new IrReturn(Size(R(s)))),
      Function("Proven", true, IrType.I32, [k], [s], new IrDeclare(s, new IrStrConst("ab")), Do("Clear", To(s), I(1)),
        new IrIf(new IrIsNull(R(s)), Block(new IrReturn(I(-2))), null), Do("Clear", To(s), R(k)), new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(s)]))),
      Function("Element", true, IrType.I32, [k], [a], new IrDeclare(a, Texts(new IrStrConst("p"), new IrStrConst("qrs"))), Do("Clear", new IrRef(new IrArrayLoad(R(a), I(1))), R(k)),
        new IrReturn(Pair(Size(new IrArrayLoad(R(a), I(0))), Size(new IrArrayLoad(R(a), I(1)))))),
      Function("Replaced", true, IrType.I32, [k], [a], new IrDeclare(a, Texts(new IrStrConst("p"))), Do("Hollow", To(a), R(k)), new IrReturn(Pair(Size(new IrArrayLoad(R(a), I(0))), Size(new IrArrayLoad(R(a), I(1)))))),
      Function("Struct", true, IrType.I32, [k], [p, other], new IrDeclare(p, new IrStructNew(struct_, [I(3), I(4)])), new IrDeclare(other, R(p)), Do("Move", To(p), R(k)), Do("Bump", new IrRef(new IrFieldLoad(R(p), point.Fields[0]))),
        new IrReturn(Add(Pair(new IrFieldLoad(R(p), point.Fields[0]), new IrFieldLoad(R(p), point.Fields[1])), Bin(IrBinaryOp.Multiply, new IrFieldLoad(R(other), point.Fields[0]), I(10000))))),
      Function("Structs", true, IrType.I32, [k], [ps], new IrDeclare(ps, new IrNewArray(points, I(2))), Do("Move", new IrRef(new IrArrayLoad(R(ps), R(k))), I(7)), Do("Bump", new IrRef(new IrFieldLoad(new IrArrayLoad(R(ps), I(1)), point.Fields[0]))),
        new IrReturn(Pair(new IrFieldLoad(new IrArrayLoad(R(ps), I(0)), point.Fields[0]), new IrFieldLoad(new IrArrayLoad(R(ps), I(1)), point.Fields[0])))),
      Function("Copied", true, IrType.I32, [k], [i], new IrDeclare(i, R(k)), new IrReturn(Pair(new IrCall("Look", IrType.I32, [R(i), To(i)]), new IrCall("Look", IrType.I32, [To(i), To(i)])))),
      Function("Local", true, IrType.I32, [k], [ints, i, at], new IrDeclare(ints, Ints(5, 6, 7)), new IrDeclare(i, R(k)), new IrDeclare(at, new IrRef(new IrArrayLoad(R(ints), R(i)))), new IrAssign(i, I(0)),
        Do("Bump", new IrRef(new IrRefLoad(at))), new IrRefStore(at, Add(new IrRefLoad(at), I(10))), new IrReturn(Pair(new IrArrayLoad(R(ints), R(i)), new IrArrayLoad(R(ints), R(k))))),
      Function("Float", true, IrType.I32, [k], [x, n], new IrDeclare(x, F(0)), new IrDeclare(n, I(0)),
        new IrFor(Bin(IrBinaryOp.Less, R(x), F(10)), Block(new IrAssign(n, Add(R(n), Clamp(R(x)))), Do("Skip", To(x), R(k))), Block(new IrAssign(x, Add(R(x), F(1))))), new IrReturn(R(n))),
      Function("Exact", true, IrType.I32, [k], [ints, x], new IrDeclare(ints, Ints(5, 6, 7)), new IrDeclare(x, F(1)),
        new IrIf(inside, Block(Do("Skip", To(x), R(k)), new IrReturn(new IrArrayLoad(R(ints), Clamp(R(x))))), null), new IrReturn(I(-1))),
      Function("Lists", true, IrType.I32, [k], [l, i], new IrDeclare(l, List(IrCollectionOp.ListOf, l.Type, I(5), I(6))), new IrDeclare(i, I(0)),
        new IrExprStmt(List(IrCollectionOp.ListSet, IrType.Void, R(l), R(i), I(8))), Do("Bump", To(i)), new IrIf(Bin(IrBinaryOp.Greater, R(k), I(0)), Block(Do("Bump", To(i))), null),
        new IrIf(Bin(IrBinaryOp.Equal, R(i), List(IrCollectionOp.ListCount, IrType.I32, R(l))), Block(new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, R(l), I(9)))), Block(new IrExprStmt(List(IrCollectionOp.ListSet, IrType.Void, R(l), R(i), I(9))))),
        Do("Empty", To(l), R(k)), new IrReturn(Pair(List(IrCollectionOp.ListCount, IrType.I32, R(l)), List(IrCollectionOp.ListGet, IrType.I32, R(l), I(1))))),
    ]) { Types = [point] };
  }

  /// <summary>The functions of <see cref="Module"/> whose arrays of strings have a <c>null</c> in them, which the interpreter's have not.</summary>
  private static readonly string[] _holed = ["Element", "Replaced"];

  /// <summary>The calls of <see cref="Module"/> the interpreter decides.</summary>
  public static IReadOnlyList<PrototypeCall> ModuleCalls { get; } = [.. Built().Functions.Where(function => function.IsPublic && !_holed.Contains(function.Name))
    .SelectMany(function => new[] { 0, 1, 2, 3 }.Select(k => new PrototypeCall(function.Name, [k])))];

  /// <summary>The calls of <see cref="_holed"/> with their values: a hundred times the length of the first element and the length of the second, -1 for <c>null</c>.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> HoledCalls { get; } = [
    (new("Element", [0]), "99"), (new("Element", [1]), "104"), (new("Replaced", [0]), "399"), (new("Replaced", [1]), "104"),
  ];

}
