using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Calls of functions that make a word of consecutive bytes, as one load of <c>encoding/binary</c> (#3360). The packages
/// are built and run in <c>tests/features/lang/go/be-go-wrapping.feature</c>.
/// </summary>
[TestFixture]
public sealed class WordCallTests {

  private static readonly IrType _list = IrType.List(IrType.U8);
  private static readonly IrLocal _b = L("b", IrType.Array(IrType.U8)), _c = L("c", IrType.Array(IrType.U8)), _l = L("l", _list), _s = L("s", IrType.Array(IrType.I8)), _r = L("rows", IrType.Array(IrType.Array(IrType.U8)));
  private static readonly IrLocal _i = L("i", IrType.I32), _j = L("j", IrType.I32), _w = L("w", IrType.I64), _u = L("u", IrType.U32);

  private static IrExpr As(IrType type, IrExpr value) => new IrConvert(type, value);

  /// <summary>A function of <paramref name="count"/> numbers that puts number <c>k</c> at byte <c>slot(k)</c> of its result.</summary>
  private static IrFunction Pack(int count, Func<int, int> slot, IrType? result = null, bool masks = true) {
    // Numbers of 16 bits are computed with 32.
    var type = result ?? (count == 8 ? IrType.U64 : IrType.U32);
    var parameters = Enumerable.Range(0, count).Select(index => L("p" + index, type)).ToArray();
    var value = parameters.Select((parameter, index) => {
      IrExpr read = masks ? Bin(IrBinaryOp.And, R(parameter), C(type, 255)) : R(parameter);
      return slot(index) == 0 ? read : Bin(IrBinaryOp.ShiftLeft, read, I(8 * slot(index)));
    }).Aggregate((left, right) => Bin(IrBinaryOp.Or, left, right));
    return count == 2 && result is null ? Made(IrType.U16, parameters, new IrReturn(As(IrType.U16, value))) : Made(type, parameters, new IrReturn(value));
  }

  private static IrFunction Made(IrType type, IrLocal[] parameters, params IrStmt[] body) => Function("pack", type, parameters, body) with { IsPublic = false };

  private static IrFunction Little(int count = 4, IrType? type = null) => Pack(count, index => index, type);

  private static IrFunction Big(int count = 4, IrType? type = null) => Pack(count, index => count - 1 - index, type);

  private static IrExpr Byte(IrExpr array, IrExpr index) => array.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, IrType.U8, [array, index]) : new IrArrayLoad(array, index);

  private static IrExpr Plus(IrExpr index, long amount) => Bin(IrBinaryOp.Add, index, C(index.Type, amount));

  private static string Text(IrFunction pack, TargetPassOptions? passes, params IrExpr[] arguments) {
    var type = pack.Parameters[0].Type;
    var call = new IrCall("pack", pack.ReturnType, [.. arguments.Select(argument => argument.Type == type ? argument : As(type, argument))]);
    return Emitted(new("M", [Function("f", pack.ReturnType, [_b, _c, _l, _s, _r, _i, _j, _w, _u], new IrReturn(call)), pack]), passes);
  }

  private static string Emitted(IrModule module, TargetPassOptions? passes = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes ?? TargetPassOptions.Default).Files.First(file => file.Path == "m.go").Content;
    return text[text.IndexOf("func F(", StringComparison.Ordinal)..].Split("\n}\n")[0];
  }

  private static string Of(IrFunction pack, params IrExpr[] arguments) => Text(pack, null, arguments);

  /// <summary>The bytes of an array from an index on.</summary>
  private static IrExpr[] From(IrExpr array, IrExpr index, int count = 4) => [.. Enumerable.Range(0, count).Select(offset => Byte(array, index is IrConst constant ? I(constant.Value + offset) : offset == 0 ? index : Plus(index, offset)))];

  private static IrExpr[] At(IrExpr array, params int[] indexes) => [.. indexes.Select(index => Byte(array, I(index)))];

  private static void Stays(string text, string why) => Assert.That(text, Does.Contain("pack(").And.Not.Contain("binary."), why);

  [Test]
  public void ConsecutiveBytes_AreOneLoad() => Assert.Multiple(() => {
    Assert.That(Of(Little(), From(R(_b), I(0))), Does.EndWith("\treturn binary.LittleEndian.Uint32(b)"));
    Assert.That(Of(Big(), From(R(_b), I(4))), Does.EndWith("\treturn binary.BigEndian.Uint32(b[4:])"));
    Assert.That(Of(Big(), From(R(_b), R(_i))), Does.EndWith("\treturn binary.BigEndian.Uint32(b[i:])"));
    Assert.That(Of(Little(), From(R(_b), Bin(IrBinaryOp.Multiply, R(_i), I(4)))), Does.EndWith("\treturn binary.LittleEndian.Uint32(b[i*4:])"));
  });

  [Test]
  public void ConsecutiveBytesOfAList_AreOneLoad() => Assert.Multiple(() => {
    Assert.That(Of(Little(), From(R(_l), I(0))), Does.EndWith("\treturn binary.LittleEndian.Uint32(*l)"));
    Assert.That(Of(Big(), From(R(_l), I(12))), Does.EndWith("\treturn binary.BigEndian.Uint32((*l)[12:])"));
    Assert.That(Of(Big(), From(R(_l), R(_i))), Does.EndWith("\treturn binary.BigEndian.Uint32((*l)[i:])"));
  });

  /// <summary>The first byte is at the variable itself, made a float and checked back, the others at sums, which are integers already (#3507).</summary>
  [Test]
  public void BytesFromAnIntegerMadeAFloatOn_AreOneLoad() {
    IrExpr[] Bytes(IrExpr array) => [.. Enumerable.Range(0, 4).Select(offset => Byte(array, new IrConvert(IrType.I32, offset == 0 ? As(IrType.F64, R(_w)) : Plus(R(_w), offset), IrConversion.Trap)))];
    Assert.Multiple(() => {
      Assert.That(Of(Little(), Bytes(R(_b))), Does.EndWith("\treturn binary.LittleEndian.Uint32(b[w:])"));
      Assert.That(Of(Big(), Bytes(R(_l))), Does.EndWith("\treturn binary.BigEndian.Uint32((*l)[w:])"));
    });
  }

  [TestCase(2, "Uint16")]
  [TestCase(4, "Uint32")]
  [TestCase(8, "Uint64")]
  public void EveryWidth_IsRead(int count, string method) => Assert.Multiple(() => {
    Assert.That(Of(Little(count), From(R(_b), R(_i), count)), Does.Contain($"binary.LittleEndian.{method}(b[i:])"));
    Assert.That(Of(Big(count), From(R(_b), R(_i), count)), Does.Contain($"binary.BigEndian.{method}(b[i:])"));
  });

  [Test]
  public void ASignedWord_IsConverted()
    => Assert.That(Of(Big(4, IrType.I32), From(R(_b), R(_i))), Does.EndWith("\treturn int32(binary.BigEndian.Uint32(b[i:]))"));

  /// <summary>Two bytes JavaScript joins give an <c>i32</c>, twice as wide as they are (#4179).</summary>
  [Test]
  public void BytesThatFillAPartOfTheResult_AreOneLoadConverted() => Assert.Multiple(() => {
    Assert.That(Of(Little(2, IrType.I32), From(R(_b), I(2), 2)), Does.EndWith("\treturn int32(binary.LittleEndian.Uint16(b[2:]))"));
    Assert.That(Of(Big(2, IrType.I32), From(R(_b), R(_i), 2)), Does.EndWith("\treturn int32(binary.BigEndian.Uint16(b[i:]))"));
    Assert.That(Of(Little(2, IrType.U32), From(R(_l), R(_i), 2)), Does.EndWith("\treturn uint32(binary.LittleEndian.Uint16((*l)[i:]))"));
    Assert.That(Of(Little(2, IrType.I32), At(R(_b), 1, 0)), Does.EndWith("\treturn int32(binary.BigEndian.Uint16(b))"), "the second byte first");
    Assert.That(Of(Big(2, IrType.U64), From(R(_b), I(0), 2)), Does.EndWith("\treturn uint64(binary.BigEndian.Uint16(b))"));
    Assert.That(Of(Little(4, IrType.U64), From(R(_b), I(0))), Does.EndWith("\treturn uint64(binary.LittleEndian.Uint32(b))"));
    Assert.That(Of(Big(4, IrType.I64), From(R(_b), R(_i))), Does.EndWith("\treturn int64(binary.BigEndian.Uint32(b[i:]))"));
    Assert.That(Of(Pack(2, index => index, IrType.I32, false), From(R(_b), I(0), 2)), Does.EndWith("\treturn int32(binary.LittleEndian.Uint16(b))"), "without masks");
  });

  /// <summary>The conversion of the load is left out where the word is converted again and the first changes nothing.</summary>
  [Test]
  public void AWordConvertedAgain_IsConvertedOnce() => Assert.Multiple(() => {
    string Converted(IrFunction pack, IrType type) {
      var call = new IrCall("pack", pack.ReturnType, [.. From(R(_b), I(0), pack.Parameters.Count).Select(value => As(pack.Parameters[0].Type, value))]);
      return Emitted(new("M", [Function("f", type, [_b], new IrReturn(As(type, call))), pack]));
    }

    Assert.That(Converted(Little(2, IrType.I32), IrType.I64), Does.EndWith("\treturn int64(binary.LittleEndian.Uint16(b))"));
    Assert.That(Converted(Big(2, IrType.I32), IrType.F64), Does.EndWith("\treturn float64(binary.BigEndian.Uint16(b))"));
    Assert.That(Converted(Little(2, IrType.I32), IrType.U32), Does.EndWith("\treturn uint32(binary.LittleEndian.Uint16(b))"));
    // The sign of a word of 32 bits is made by the first.
    Assert.That(Converted(Little(4, IrType.I32), IrType.I64), Does.EndWith("\treturn int64(int32(binary.LittleEndian.Uint32(b)))"));
    Assert.That(Converted(Little(4, IrType.I64), IrType.F64), Does.EndWith("\treturn float64(binary.LittleEndian.Uint32(b))"));
  });

  /// <summary>The bytes have to be all of the result: what is above them would be lost with the load.</summary>
  [Test]
  public void ABodyThatMayPassItsBytes_IsCalled() => Assert.Multiple(() => {
    IrLocal low = L("low", IrType.U32), high = L("high", IrType.U32);
    var amount = I(8);
    string Joined(IrExpr body) => Of(Made(body.Type, [low, high], new IrReturn(body)), From(R(_b), I(0), 2));
    IrExpr Shifted(IrExpr value, IrExpr by) => Bin(IrBinaryOp.ShiftLeft, value, by);
    IrExpr Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Or, left, right);
    IrExpr U(long value) => C(IrType.U32, value);

    // At most 65535, whatever joins the bytes.
    const string load = "\treturn uint32(binary.LittleEndian.Uint16(b))";
    Assert.That(Joined(Bin(IrBinaryOp.Add, R(low), Shifted(R(high), amount))), Does.EndWith(load), "a sum");
    Assert.That(Joined(Bin(IrBinaryOp.Xor, R(low), Shifted(R(high), amount))), Does.EndWith(load), "an exclusive or");
    Assert.That(Joined(Bin(IrBinaryOp.And, Or(R(low), Shifted(R(high), amount)), U(65535))), Does.EndWith(load), "cut by a mask");
    Assert.That(Joined(As(IrType.I32, Or(R(low), Shifted(R(high), amount)))), Does.EndWith("\treturn int32(binary.LittleEndian.Uint16(b))"), "a conversion that keeps it");

    // The low 16 bits are the word in all of these.
    Stays(Joined(Or(Or(R(low), Shifted(R(high), amount)), U(65536))), "65536");
    Stays(Joined(Bin(IrBinaryOp.Add, Or(R(low), Shifted(R(high), amount)), U(65536))), "a sum that passes it");
    Stays(Joined(Or(R(low), Or(Shifted(R(high), amount), Shifted(R(high), I(16))))), "a byte above the bytes");
    Stays(Joined(Or(R(low), Or(Shifted(R(high), amount), Shifted(R(high), I(24))))), "a byte at the end of the result");
    Stays(Joined(Or(Or(R(low), Shifted(R(high), amount)), Shifted(R(low), I(25)))), "a byte shifted out of the result");
    Stays(Joined(Bin(IrBinaryOp.Subtract, Or(R(low), Shifted(R(high), amount)), U(65536))), "a difference");
    Stays(Joined(Or(R(low), Bin(IrBinaryOp.Multiply, R(high), U(65792)))), "a product");
    Stays(Joined(Or(R(low), Shifted(Bin(IrBinaryOp.Multiply, R(high), U(1)), amount))), "a product that is shifted");
    Stays(Joined(Or(R(low), Bin(IrBinaryOp.ShiftLeft, R(high), As(IrType.I32, R(high))))), "a shift by a variable");
    Stays(Joined(As(IrType.I32, As(IrType.I16, Or(R(low), Shifted(R(high), amount))))), "a sign");
    Stays(Of(Pack(2, index => 2 * index, IrType.I32), From(R(_b), I(0), 2)), "bytes 16 bits apart");
  });

  [Test]
  public void TheOrderOfTheArguments_DecidesWithTheFunction() => Assert.Multiple(() => {
    Assert.That(Of(Little(), At(R(_b), 3, 2, 1, 0)), Does.Contain("binary.BigEndian.Uint32(b)"));
    Assert.That(Of(Big(), At(R(_b), 7, 6, 5, 4)), Does.Contain("binary.LittleEndian.Uint32(b[4:])"));
    Stays(Of(Little(), At(R(_b), 0, 1, 3, 2)), "out of order");
    Stays(Of(Pack(4, index => index ^ 1), At(R(_b), 0, 1, 2, 3)), "a function of another order");
  });

  [Test]
  public void AFunctionWithoutMasks_IsReadToo() => Assert.That(Of(Pack(4, index => index, null, false), From(R(_b), I(0))), Does.Contain("binary.LittleEndian.Uint32(b)"));

  [Test]
  public void AGapOrARepetition_Stays() => Assert.Multiple(() => {
    Stays(Of(Little(), At(R(_b), 0, 1, 2, 4)), "a gap");
    Stays(Of(Little(), At(R(_b), 0, 1, 2, 2)), "twice the same");
    Stays(Of(Little(), Byte(R(_b), I(0)), Byte(R(_b), I(1)), Byte(R(_b), I(2)), Byte(R(_c), I(3))), "two arrays");
    Stays(Of(Little(), Byte(R(_b), R(_i)), Byte(R(_b), Plus(R(_i), 1)), Byte(R(_b), Plus(R(_j), 2)), Byte(R(_b), Plus(R(_i), 3))), "two variables");
    Stays(Of(Little(), Byte(R(_b), R(_i)), Byte(R(_b), I(1)), Byte(R(_b), I(2)), Byte(R(_b), I(3))), "a variable and constants");
    Stays(Of(Little(), Byte(R(_b), I(0)), Byte(R(_b), I(1)), Byte(R(_b), I(2)), R(_u)), "a number");
    Stays(Of(Little(), R(_u), Byte(R(_b), I(1)), Byte(R(_b), I(2)), Byte(R(_b), I(3))), "a number first");
    Stays(Of(Little(), From(R(_s), I(0))), "signed bytes");
    Stays(Of(Little(), Byte(R(_b), I(int.MinValue)), Byte(R(_b), I(-1)), Byte(R(_b), I(0)), Byte(R(_b), I(int.MaxValue))), "the ends of the range");
  });

  [Test]
  public void AnIndex_IsReadInEveryForm() => Assert.Multiple(() => {
    IrExpr[] Bytes(params IrExpr[] indexes) => [.. indexes.Select(index => Byte(R(_b), index))];
    Assert.That(Of(Little(), Bytes(Bin(IrBinaryOp.Subtract, R(_i), I(4)), Bin(IrBinaryOp.Subtract, R(_i), I(3)), Bin(IrBinaryOp.Subtract, R(_i), I(2)), Plus(R(_i), -1))), Does.Contain("binary.LittleEndian.Uint32(b[i-4:])"), "counted from the end");
    Assert.That(Of(Little(), Bytes(Bin(IrBinaryOp.Add, I(1), R(_i)), Plus(R(_i), 2), Plus(Plus(R(_i), 1), 2), Plus(R(_i), 4))), Does.Contain("Uint32(b[1+i:])"), "sums of sums");
    Assert.That(Of(Little(), Bytes(I(-1), I(0), I(1), I(2))), Does.Contain("var t int32 = -1\n\treturn binary.LittleEndian.Uint32(b[t:])"), "Go refuses the index -1");
  });

  /// <summary>An index of 64 bits that has to fit 32 is outside every array where it does not (#3461).</summary>
  [Test]
  public void AWideIndex_IsReadFromTheLowestByte() => Assert.Multiple(() => {
    IrExpr Wide(IrExpr index, long amount) => Byte(R(_b), new IrConvert(IrType.I32, amount == 0 ? index : Plus(index, amount)) { Contract = IrConversion.Trap });
    Assert.That(Of(Little(), Wide(R(_w), 0), Wide(R(_w), 1), Wide(R(_w), 2), Wide(R(_w), 3)), Does.Contain("binary.LittleEndian.Uint32(b[w:])"));
    var narrow = As(IrType.I64, R(_i));
    Assert.That(Of(Little(), Byte(R(_b), R(_i)), Wide(narrow, 1), Wide(narrow, 2), Wide(narrow, 3)), Does.Contain("binary.LittleEndian.Uint32(b[i:])"), "one of 32 bits beside them");
    Stays(Of(Little(), Wide(R(_w), 3), Wide(R(_w), 2), Wide(R(_w), 1), Wide(R(_w), 0)), "the highest first");
  });

  /// <summary>Cut to 32 bits, sums of one base stay a constant apart, and one that wraps is outside.</summary>
  [Test]
  public void AnIndexCutTo32Bits_IsRead() => Assert.Multiple(() => {
    IrExpr Cut(IrExpr index, long amount) => Byte(R(_b), As(IrType.I32, amount == 0 ? index : Plus(index, amount)));
    var product = Bin(IrBinaryOp.Multiply, As(IrType.I64, R(_i)), C(IrType.I64, 4));
    Assert.That(Of(Big(), Cut(product, 0), Cut(product, 1), Cut(product, 2), Cut(product, 3)), Does.Contain("binary.BigEndian.Uint32(b[i*4:])"));
    Assert.That(Of(Little(), Cut(product, 3), Cut(product, 2), Cut(product, 1), Cut(product, 0)), Does.Contain("binary.BigEndian.Uint32(b[i*4:])"), "the highest first");
    Stays(Of(Little(), Cut(R(_w), 0), Cut(R(_w), 1), Cut(R(_w), 2), Byte(R(_b), new IrConvert(IrType.I32, Plus(R(_w), 3)) { Contract = IrConversion.Trap })), "one that traps behind those that are cut");
    Stays(Of(Little(), Cut(R(_w), 0), Cut(R(_w), 1), Cut(R(_w), 2), Cut(R(_w), (1L << 32) + 3)), "a distance of more than 32 bits");
  });

  [Test]
  public void WhatWrites_IsNotEvaluatedOnce() => Assert.Multiple(() => {
    IrExpr Next(IrLocal local) => new IrStep(R(local), true, true, false);
    var next = Next(_i);
    Stays(Of(Little(), [.. Enumerable.Range(0, 4).Select(offset => Byte(R(_b), offset == 0 ? next : Plus(next, offset)))]), "a step in the index");
    var row = new IrArrayLoad(R(_r), next);
    Stays(Of(Little(), From(row, I(0))), "a step in the array");
    Assert.That(Of(Little(), From(new IrArrayLoad(R(_r), R(_i)), I(0))), Does.Contain("binary.LittleEndian.Uint32(rows[i])"), "a row");
  });

  [Test]
  public void AFieldAndAnElementOfAList_AreRead() {
    var field = new IrField("Buffer", IrType.Array(IrType.U8), false);
    var type = new IrStructType("S", [field]);
    var held = L("held", IrType.Struct(type));
    var pack = Big();
    var call = new IrCall("pack", IrType.U32, [.. From(new IrFieldLoad(R(held), field), Byte(R(_l), I(0)) is var first ? As(IrType.I32, first) : I(0)).Select(value => As(IrType.U32, value))]);
    Assert.That(Emitted(new IrModule("M", [Function("f", IrType.U32, [held, _l], new IrReturn(call)), pack]) { Types = [type] }), Does.Contain("binary.BigEndian.Uint32(held.Buffer[int32((*l)[0]):])"));
  }

  [Test]
  public void AFunctionThatIsNoWord_IsCalled() => Assert.Multiple(() => {
    var numbers = Enumerable.Range(0, 4).Select(index => L("p" + index, IrType.U32)).ToArray();
    IrLocal[] pair = numbers[..2];
    var two = From(R(_b), I(0), 2);
    Stays(Of(Made(IrType.U16, pair, new IrReturn(As(IrType.U16, R(pair[0])))), two), "a parameter not read");
    Stays(Of(Made(IrType.U16, pair, new IrReturn(As(IrType.U16, Bin(IrBinaryOp.Multiply, R(pair[0]), R(pair[1]))))), two), "a product");
    Stays(Of(Made(IrType.U32, pair, new IrAssign(pair[0], C(IrType.U32, 1)), new IrReturn(R(pair[0]))), two), "two statements");
    Stays(Of(Made(IrType.U32, numbers[..3], new IrReturn(R(numbers[0]))), From(R(_b), I(0), 3)), "three bytes");
    // The bytes it leaves out may lie outside.
    Stays(Of(Made(IrType.U16, numbers, new IrReturn(As(IrType.U16, Bin(IrBinaryOp.Or, R(numbers[0]), Bin(IrBinaryOp.ShiftLeft, R(numbers[1]), I(8)))))), From(R(_b), I(0))), "two of four");
  });

  [Test]
  public void AFunctionOfTheLibrary_StaysCalled() {
    var pack = Little();
    var call = new IrCall("pack", IrType.U32, [.. From(R(_b), I(0)).Select(value => As(IrType.U32, value))]);
    var module = new IrModule("M", [Function("f", IrType.U32, [_b], new IrReturn(call)), pack]);
    Assert.That(Emitted(module), Does.Contain("binary."));
    var legal = GoEmitter.Legalize(new IrModule("M", [Function("f", IrType.F64, [L("x", IrType.F64)], new IrReturn(new IrIntrinsic(IrIntrinsicOp.Sin, IrType.F64, [R(L("x", IrType.F64))])))]), () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate);
    Assert.That(legal.Implementations, Is.Not.Empty);
    Stays(Emitted(module with { Implementations = [("pack", legal.Implementations[0].Implementation)] }), "its notice names it");
  }

  [Test]
  public void AnotherFunctionBesideIt_IsCalled() {
    var word = new IrCall("pack", IrType.U32, [.. From(R(_b), I(0)).Select(value => As(IrType.U32, value))]);
    var other = Function("other", IrType.U32, [_u], new IrReturn(Bin(IrBinaryOp.Add, R(_u), C(IrType.U32, 1)))) with { IsPublic = false };
    Assert.That(Emitted(new IrModule("M", [Function("f", IrType.U32, [_b], new IrReturn(new IrCall("other", IrType.U32, [word]))), Little(), other])), Does.Contain("other(binary.LittleEndian.Uint32(b))"));
  }

  [Test]
  public void ACallForItsTrap_StaysAStatement() {
    var call = new IrCall("pack", IrType.U32, [.. From(R(_b), I(0)).Select(value => As(IrType.U32, value))]);
    Assert.That(Emitted(new IrModule("M", [Function("f", IrType.Void, [_b], new IrExprStmt(call)), Little()])), Does.Contain("\t_ = binary.LittleEndian.Uint32(b)").Or.Contain("\tbinary.LittleEndian.Uint32(b)"));
  }

  [Test]
  public void TheOptions_SwitchItOff() => Assert.Multiple(() => {
    var bytes = From(R(_b), I(0));
    Stays(Text(Little(), TargetPassOptions.None, bytes), "--opt none");
    Stays(Text(Little(), new TargetPassOptions { Disabled = new HashSet<string> { "O0140" } }, bytes), "--disable-opt O0140");
  });

}
