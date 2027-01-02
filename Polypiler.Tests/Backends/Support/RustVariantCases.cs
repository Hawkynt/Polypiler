using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Values of the dynamic type for the Rust backend (#4757), as modules whose public functions take the number of a case and
/// give an integer: what the interpreter gives is the expected value.
/// </summary>
internal static class RustVariantCases {

  private static readonly IrType _items = IrType.Array(IrType.Variant);

  /// <summary>The kinds the backend writes.</summary>
  public static IReadOnlyList<IrVariantTag> Written { get; } = [
    .. IrVariants.Tags.Where(tag => tag is not (IrVariantTag.Object or IrVariantTag.Decimal or IrVariantTag.Sequence or IrVariantTag.Map or IrVariantTag.Function))
  ];

  /// <summary>The calls of a module: every public function that takes and gives an integer, with every case.</summary>
  public static IReadOnlyList<PrototypeCall> Calls(IrModule module, int cases)
    => [.. module.Functions.Where(function => function.IsPublic && function.ReturnType == IrType.I32 && function.Parameters is [{ Type.Kind: IrTypeKind.I32 }])
      .SelectMany(function => Enumerable.Range(0, cases).Select(number => new PrototypeCall(function.Name, [(object)number])))];

  public static IrLocal L(string name, IrType type) => new(name, type);

  public static IrLocalRef R(IrLocal local) => new(local);

  public static IrConst I(long value) => new(IrType.I32, value);

  public static IrBlock Block(params IrStmt[] statements) => new(statements);

  public static IrFunction Function(string name, bool isPublic, IrType result, IrLocal[] parameters, params IrStmt[] body)
    => new(name, isPublic, result, parameters, [.. IrClosures.Within(new IrBlock(body)).OfType<IrDeclare>().Select(declaration => declaration.Local)], new IrBlock(body));

  public static IrVariantOf Number(int value) => new(IrVariantTag.I32, I(value));

  public static IrVariantOf Text(string value) => new(IrVariantTag.String, new IrStrConst(value));

  public static IrVariantOf Missing(IrVariantTag tag) => new(tag, null);

  public static IrBinary AreEqual(IrExpr left, IrExpr right) => new(IrBinaryOp.Equal, left, right);

  private static IrFunction Of(string name, IrLocal which, params IrStmt[] body) => Function(name, true, IrType.I32, [which], body);

  private static IrVariantValue As(IrExpr value, IrVariantTag tag) => new(value, tag);

  private static IrExpr OneIf(IrExpr condition) => new IrConditional(condition, I(1), I(0));

  private static IrExpr Plus(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  /// <summary>What a kind may hold, and the question whether a payload read is just that.</summary>
  public static (IrExpr Payload, Func<IrExpr, IrExpr> Holds) Sample(IrVariantTag tag) {
    (IrExpr, Func<IrExpr, IrExpr>) Equal(IrExpr value) => (value, read => AreEqual(read, value));
    (IrExpr, Func<IrExpr, IrExpr>) Widened(IrType type, long value) => (new IrConst(type, value), read => AreEqual(new IrConvert(IrType.I32, read, IrConversion.Wrap), I(value)));
    return tag switch {
      IrVariantTag.I16 => Widened(IrType.I16, short.MinValue),
      IrVariantTag.U8 => Widened(IrType.U8, byte.MaxValue),
      IrVariantTag.I32 => Equal(I(int.MaxValue)),
      IrVariantTag.F32 => Equal(new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1.5f))),
      IrVariantTag.F64 => Equal(new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 2.5))),
      IrVariantTag.Currency => Equal(new IrConst(IrVariants.PayloadType(tag)!, 12345678901L)),
      IrVariantTag.Date => Equal(new IrConst(IrVariants.PayloadType(tag)!, IrOperators.Bits(IrType.F64, 36526.5))),
      IrVariantTag.String => (new IrStrConst("text"), read => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [read, new IrStrConst("text")])),
      IrVariantTag.Bool => (new IrConst(IrType.Bool, 1), read => read),
      IrVariantTag.I64 => Equal(new IrConst(IrType.I64, long.MinValue)),
      IrVariantTag.U64 => Equal(new IrConst(IrType.U64, -1)),
      _ => Equal(new IrBigConst(BigInteger.Pow(2, 70)))
    };
  }

  /// <summary>A module that makes a value of every kind, asks each for its kind and reads each as every one.</summary>
  public static IrModule Kinds() {
    var which = L("which", IrType.I32);
    IrCall Made() => new("Make", IrType.Variant, [R(which)]);
    return new IrModule("Kinds", [
      Function("Make", true, IrType.Variant, [which], [
        .. Written.Select((tag, index) => new IrIf(AreEqual(R(which), I(index)), Block(new IrReturn(new IrVariantOf(tag, IrVariants.IsMissing(tag) ? null : Sample(tag).Payload))), null)),
        new IrReturn(Missing(IrVariantTag.Empty))
      ]),
      Of("Kind", which, new IrReturn(new IrVariantTagOf(Made()))),
      .. Written.Select(tag => Of($"Is{tag}", which, new IrReturn(OneIf(AreEqual(new IrVariantTagOf(Made()), I((int)tag)))))),
      .. Written.Select(tag => Of($"IsNo{tag}", which, new IrReturn(OneIf(new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(Made()), I((int)tag)))))),
      .. Written.Where(tag => !IrVariants.IsMissing(tag)).Select(tag => Of($"Holds{tag}", which, new IrReturn(OneIf(Sample(tag).Holds(As(Made(), tag))))))
    ]);
  }

  /// <summary>Values in every place: a variable, parameters that are read, kept and assigned, a result, elements, a choice, a closure.</summary>
  public static IrModule Places() {
    var which = L("which", IrType.I32);
    var (v, w, items, get, big, text) = (L("v", IrType.Variant), L("w", IrType.Variant), L("items", _items), L("get", IrType.Function(IrType.I32)), L("big", IrType.BigInt), L("text", IrType.String));
    IrExpr KindOf(IrExpr value) => new IrVariantTagOf(value);
    IrStmt If(int number, params IrStmt[] then) => new IrIf(AreEqual(R(which), I(number)), Block(then), null);
    IrExpr Length(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [value]);
    IrExpr Call(string name, IrType type, params IrExpr[] arguments) => new IrCall(name, type, arguments);
    var two = new IrBigConst(2);
    return new IrModule("Places", [
      Of("Variable", which, new IrDeclare(v, Missing(IrVariantTag.Empty)), If(1, new IrAssign(v, Number(3))), If(2, new IrAssign(v, Missing(IrVariantTag.Undefined))), new IrReturn(KindOf(R(v)))),
      Function("Kind", false, IrType.I32, [v], new IrReturn(KindOf(R(v)))),
      Function("Same", false, IrType.Variant, [v], new IrReturn(R(v))),
      Function("Passed", false, IrType.I32, [v], new IrReturn(Call("Kind", IrType.I32, R(v)))),
      Function("Replaced", false, IrType.I32, [v, which], If(1, new IrAssign(v, Text("a"))), new IrReturn(KindOf(R(v)))),
      Function("Put", false, IrType.Void, [items, v], new IrStore(R(items), I(0), R(v))),
      Of("Parameter", which, new IrDeclare(w, Number(4)), new IrReturn(Plus(Plus(Call("Replaced", IrType.I32, R(w), R(which)), Call("Passed", IrType.I32, R(w))), As(Call("Same", IrType.Variant, R(w)), IrVariantTag.I32)))),
      Of("Made", which, new IrReturn(Plus(Call("Kind", IrType.I32, Text("made")), Call("Kind", IrType.I32, new IrConditional(AreEqual(R(which), I(0)), Number(1), Missing(IrVariantTag.Null)))))),
      Of("Element", which, new IrDeclare(items, new IrNewArray(_items, I(3))), new IrStore(R(items), I(1), Number(1)), new IrStore(R(items), I(2), new IrArrayLoad(R(items), I(1))), new IrReturn(KindOf(new IrArrayLoad(R(items), R(which))))),
      Of("ElementPut", which, new IrDeclare(items, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _items, [Number(1), Text("two"), Missing(IrVariantTag.Null)])),
        new IrExprStmt(Call("Put", IrType.Void, R(items), new IrArrayLoad(R(items), R(which)))), new IrReturn(Call("Kind", IrType.I32, new IrArrayLoad(R(items), I(0))))),
      Of("OwnText", which, new IrDeclare(v, Text("abc")), new IrDeclare(text, As(R(v), IrVariantTag.String)), If(1, new IrAssign(v, Number(1))),
        new IrReturn(Plus(Length(R(text)), KindOf(R(v))))),
      Of("TextInPlace", which, new IrDeclare(v, Text("abc")), new IrReturn(Plus(Length(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [As(R(v), IrVariantTag.String), new IrStrConst("d")])),
        new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [As(R(v), IrVariantTag.String), new IrStrConst("c")])))),
      Of("OwnBig", which, new IrDeclare(v, new IrVariantOf(IrVariantTag.BigInt, new IrBigConst(40))), new IrDeclare(big, As(R(v), IrVariantTag.BigInt)),
        new IrReturn(new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, As(R(v), IrVariantTag.BigInt), two), R(big)), IrConversion.Wrap))),
      Of("Closure", which, new IrDeclare(v, Number(6)), new IrDeclare(get, new IrLambda(get.Type, [v], [], [], Block(new IrReturn(As(R(v), IrVariantTag.I32))))), new IrReturn(Plus(new IrInvoke(IrType.I32, R(get), []), KindOf(R(v))))),
      Of("Selected", which, new IrDeclare(v, new IrConditional(AreEqual(R(which), I(0)), Number(1), Text("b"))),
        new IrSwitch(KindOf(R(v)), [new IrSwitchSection([(int)IrVariantTag.I32], false, Block(new IrReturn(I(10)))), new IrSwitchSection([(int)IrVariantTag.Bool], false, Block(new IrReturn(I(20)))), new IrSwitchSection([], true, Block(new IrReturn(I(30))))]), new IrReturn(I(40)))
    ]);
  }

  /// <summary>Dynamic values made of strings that may be null, tested for it and not: what each compares equal to, measures and gives back.</summary>
  public static IrModule Texts() {
    var (which, v, s, t) = (L("which", IrType.I32), L("v", IrType.Variant), L("s", IrType.String), L("t", IrType.String));
    IrExpr Text(IrExpr value) => As(value, IrVariantTag.String);
    IrExpr Are(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);
    IrExpr Call(string name, IrType type, params IrExpr[] arguments) => new IrCall(name, type, arguments);
    IrExpr Named() => Call("Named", IrType.String, R(which));
    IrExpr Made() => new IrVariantOf(IrVariantTag.String, Named());
    return new IrModule("Texts", [
      Function("Named", false, IrType.String, [which], new IrReturn(new IrConditional(AreEqual(R(which), I(0)), new IrNull(IrType.String), new IrStrConst("name")))),
      Function("IsName", false, IrType.Bool, [v], new IrReturn(Are(Text(R(v)), new IrStrConst("name")))),
      Of("Compared", which, new IrReturn(OneIf(Call("IsName", IrType.Bool, Made())))),
      Of("Kind", which, new IrReturn(new IrVariantTagOf(Made()))),
      Of("Measured", which, new IrDeclare(v, Made()), new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Text(R(v))]))),
      Of("Joined", which, new IrDeclare(v, Made()), new IrDeclare(s, Text(R(v))), new IrReturn(OneIf(new IrIsNull(R(s))))),
      Function("Chosen", true, IrType.I32, [which], new IrDeclare(t, null), new IrReturn(new IrVariantTagOf(new IrConditional(new IrIsNull(new IrBind(t, Named())), Missing(IrVariantTag.Null), new IrVariantOf(IrVariantTag.String, R(t))))))
    ]);
  }

}
