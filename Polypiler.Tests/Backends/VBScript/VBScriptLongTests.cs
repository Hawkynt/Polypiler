using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptBigIntTests;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>The integers of 64 bits in VBScript (#3504), whose <c>Double</c> holds 53: every value is exact, held to the interpreter.</summary>
[TestFixture]
[Category("EndToEnd")]
public sealed class VBScriptLongTests {

  private static readonly IrType[] _types = [IrType.I64, IrType.U64];

  private static readonly BigInteger[] _edges = [
    0, 1, 2, 255, int.MaxValue, 1L << 31, uint.MaxValue, 1L << 32, (1L << 53) - 1, 1L << 53, (1L << 53) + 1, 0x0123456789ABCDEF, long.MaxValue,
    -1, -2, int.MinValue, -(1L << 32), 1 - (1L << 53), -(1L << 53), -0x0123456789ABCDEF, long.MinValue + 1, long.MinValue, (BigInteger)1 << 63, 0xFEDCBA9876543210, ulong.MaxValue
  ];

  private static bool Holds(IrType type, BigInteger value) => value >= (BigInteger)IrOperators.Minimum(type) && value <= (BigInteger)IrOperators.Maximum(type);

  private static object Of(IrType type, BigInteger value) => type.Kind switch {
    IrTypeKind.I8 => (sbyte)value,
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I16 => (short)value,
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.I32 => (int)value,
    IrTypeKind.U32 => (uint)value,
    IrTypeKind.I64 => (long)value,
    _ => (ulong)value
  };

  private static object[] Edges(IrType type) => [.. _edges.Where(value => Holds(type, value)).Select(value => Of(type, value))];

  private static IrFunction F(string name, IrLocal[] parameters, IrExpr result) => Function(name, result.Type, parameters, new IrReturn(result));

  /// <summary>Test design 2 and 5: every operator on every pair of limits.</summary>
  [Test]
  public void EveryOperator_IsExact([Values(IrTypeKind.I64, IrTypeKind.U64)] IrTypeKind kind) {
    var type = _types.Single(candidate => candidate.Kind == kind);
    var (a, b) = (L("a", type), L("b", type));
    IrBinaryOp[] operators = [
      IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.Remainder, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor,
      IrBinaryOp.AddChecked, IrBinaryOp.SubtractChecked, IrBinaryOp.MultiplyChecked, IrBinaryOp.Less, IrBinaryOp.Equal
    ];
    var unary = new List<IrUnaryOp> { IrUnaryOp.BitNot };
    if (type.IsSigned)
      unary.AddRange([IrUnaryOp.Negate, IrUnaryOp.NegateChecked]);
    var module = new IrModule("M", [
      .. operators.Select(op => F($"Op{op}", [a, b], Bin(op, R(a), R(b)))), .. unary.Select(op => F($"Un{op}", [a], new IrUnary(op, R(a)))),
      F("Least", [a, b], new IrIntrinsic(IrIntrinsicOp.Min, type, [R(a), R(b)])), F("Greatest", [a, b], new IrIntrinsic(IrIntrinsicOp.Max, type, [R(a), R(b)])),
      F("Size", [a], new IrIntrinsic(IrIntrinsicOp.Abs, type, [R(a)])), F("Signum", [a], new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [R(a)]))
    ]);
    var values = Edges(type);
    Compare(module, module.Functions.SelectMany(function => function.Parameters.Count == 1
      ? values.Select(value => (function.Name, new[] { value }))
      : values.SelectMany(left => values.Select(right => (function.Name, new[] { left, right })))));
  }

  /// <summary>Test design 3: shifts and rotations, by a variable and by a constant count.</summary>
  [Test]
  public void AShiftOrARotation_IsExact([Values(IrTypeKind.I64, IrTypeKind.U64)] IrTypeKind kind) {
    var type = _types.Single(candidate => candidate.Kind == kind);
    var (a, n) = (L("a", type), L("n", IrType.I32));
    int[] counts = [0, 1, 23, 24, 31, 32, 33, 63, 64, -1];
    IrExpr[] Forms(IrExpr count) => [
      Bin(IrBinaryOp.ShiftLeft, R(a), count), Bin(IrBinaryOp.ShiftRight, R(a), count), Bin(IrBinaryOp.ShiftRightLogical, R(a), count),
      new IrIntrinsic(IrIntrinsicOp.RotateLeft, type, [R(a), count]), new IrIntrinsic(IrIntrinsicOp.RotateRight, type, [R(a), count])
    ];
    var module = new IrModule("M", [
      .. Forms(R(n)).Select((form, index) => F($"By{index}", [a, n], form)),
      .. counts.SelectMany((count, at) => Forms(I(count)).Select((form, index) => F($"Const{at}x{index}", [a], form)))
    ]);
    var values = Edges(type);
    Compare(module, module.Functions.SelectMany(function => function.Parameters.Count == 1
      ? values.Where((_, index) => index % 3 == 0).Select(value => (function.Name, new[] { value }))
      : values.SelectMany(value => counts.Select(count => (function.Name, new[] { value, count })))));
  }

  /// <summary>Test design 4: between 64 bits and every other type, wrapping and trapping.</summary>
  [Test]
  public void AConversion_IsExact() {
    IrType[] all = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];
    var functions = new List<(IrFunction Function, IrType Source)>();
    foreach (var source in all)
      foreach (var target in all.Where(target => target != source && (target.IsLong || source.IsLong)))
        foreach (var contract in new[] { IrConversion.Wrap, IrConversion.Trap }) {
          var x = L("x", source);
          functions.Add((F($"{contract}{source.Kind}To{target.Kind}", [x], new IrConvert(target, R(x), contract)), source));
        }
    foreach (var source in _types) {
      var x = L("x", source);
      functions.Add((F($"Big{source.Kind}", [x], new IrConvert(IrType.BigInt, R(x))), source));
      functions.Add((F($"Real{source.Kind}", [x], new IrConvert(IrType.F64, R(x))), source));
    }

    var y = L("y", IrType.F64);
    var fromReal = _types.SelectMany(type => new[] { IrConversion.Saturate, IrConversion.Trap }.Select(contract => F($"{contract}RealTo{type.Kind}", [y], new IrConvert(type, R(y), contract)))).ToList();
    double[] reals = [0, 2.9, -2.9, -0.5, 9007199254740994.0, 9223372036854774784.0, 9223372036854775808.0, -9223372036854775808.0, -9223372036854777856.0, 18446744073709549568.0, 18446744073709551616.0, 1e300, -1e300];
    Compare(new("M", [.. functions.Select(entry => entry.Function), .. fromReal]),
      functions.SelectMany(entry => Edges(entry.Source).Select(value => (entry.Function.Name, new[] { value })))
        .Concat(fromReal.SelectMany(function => reals.Select(real => (function.Name, new object[] { real })))));
  }

  /// <summary>Test design 1: multiply, add, rotate and mix as a hash does, and the bit counts of the integer library.</summary>
  [Test]
  public void AHashOfRandomWords_IsExact() {
    var (a, b) = (L("a", IrType.U64), L("b", IrType.U64));
    var mixed = Bin(IrBinaryOp.Xor, new IrIntrinsic(IrIntrinsicOp.RotateLeft, IrType.U64, [Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(a), C(IrType.U64, unchecked((long)0x9E3779B97F4A7C15))), R(b)), I(29)]), Bin(IrBinaryOp.ShiftRight, R(b), I(17)));
    var module = VBScriptEmitter.Legalize(new("M", [
      F("Mix", [a, b], mixed),
      F("Ones", [a], new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [R(a)])), F("Leading", [a], new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [R(a)])),
      F("Trailing", [a], new IrIntrinsic(IrIntrinsicOp.TrailingZeroCount, IrType.I32, [R(a)])),
      F("Extract", [a, b], new IrIntrinsic(IrIntrinsicOp.ParallelBitExtract, IrType.U64, [R(a), R(b)])), F("Deposit", [a, b], new IrIntrinsic(IrIntrinsicOp.ParallelBitDeposit, IrType.U64, [R(a), R(b)]))
    ]), () => PrecomputedImplementations.Module);
    var random = new Random(3504);
    var words = Edges(IrType.U64).Cast<ulong>().Concat(Enumerable.Range(0, 60).Select(_ => (ulong)random.NextInt64(long.MinValue, long.MaxValue))).ToList();
    Compare(module, words.SelectMany((word, index) => new[] { "Mix", "Extract", "Deposit" }.Select(name => (name, new object[] { word, words[(index * 7 + 3) % words.Count] }))
      .Concat(new[] { "Ones", "Leading", "Trailing" }.Select(name => (name, new object[] { word })))));
  }

  /// <summary>Test design 6: a literal, a table, an enum, a switch, <c>++</c>, texts, the equality of records and the bytes of a view.</summary>
  [Test]
  public void APlaceOf64Bits_KeepsItsBits() {
    var (a, n) = (L("a", IrType.U64), L("n", IrType.I32));
    var table = new IrModuleConst("Table", IrType.Array(IrType.U64), [1, -1, 1L << 53, long.MinValue]);
    var flags = new IrEnumType("Flags", IrType.U64, [new("Low", 1), new("High", long.MinValue)]);
    var pair = new IrStructType("Pair", [new("X", IrType.U64, false), new("Y", IrType.I32, false)]);
    var words = new IrStructType("Words", [new("Items", IrType.Array(IrType.U64), false)]);
    var held = L("h", IrType.Struct(words));
    IrExpr Words(IrExpr last) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U64), [C(IrType.U64, 7), last]);
    var step = L("s", IrType.U64);
    var items = L("items", IrType.Array(IrType.U64));
    IrStmt Text(string text) => new IrReturn(new IrStrConst(text));
    var type = IrType.Enum(flags);
    var e = L("e", type);
    var module = new IrModule("M", [
      F("Entry", [n], new IrArrayLoad(new IrConstRef(table), R(n))),
      Function("Kind", IrType.String, [a], new IrSwitch(R(a), [new([5], false, Block(Text("five"))), new([-1, long.MinValue], false, Block(Text("large"))), new([], true, Block(Text("other")))])),
      Function("Next", IrType.U64, [a], new IrDeclare(step, R(a)), new IrExprStmt(new IrStep(R(step), true, false, false)), new IrReturn(R(step))),
      Function("Before", IrType.U64, [a], new IrDeclare(step, R(a)), new IrExprStmt(new IrStep(R(step), false, true, true)), new IrReturn(R(step))),
      F("InDecimal", [a], new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [R(a)])),
      F("Hexadecimal", [a], NumberTextOperations.Radix(R(a), 16, 18, true, RadixMode.SignMagnitude)),
      F("Bits", [a], NumberTextOperations.Radix(new IrConvert(IrType.I64, R(a)), 2, 0, false, RadixMode.TwoComplement)),
      F("Signed", [a], NumberTextOperations.Radix(new IrConvert(IrType.I64, R(a)), 36, 3, false, RadixMode.SignMagnitude)),
      F("Same", [a], new IrStructEquals(new IrStructNew(IrType.Struct(pair), [R(a), I(1)]), new IrStructNew(IrType.Struct(pair), [C(IrType.U64, -1), I(1)]))),
      Function("Itself", IrType.Bool, [a], new IrDeclare(held, new IrStructNew(IrType.Struct(words), [Words(R(a))])), new IrReturn(new IrStructEquals(R(held), R(held)))),
      F("Unlike", [a], new IrStructEquals(new IrStructNew(IrType.Struct(words), [Words(R(a))]), new IrStructNew(IrType.Struct(words), [Words(C(IrType.U64, (1L << 61) + 3))]))),
      F("Equal", [a], new IrGenericEquals(R(a), C(IrType.U64, -1))), F("Order", [a], new IrGenericCompare(R(a), C(IrType.U64, 1L << 60))),
      F("Named", [a], new IrIntrinsic(IrIntrinsicOp.EnumToString, IrType.String, [new IrConvert(type, R(a))])),
      F("Defined", [a], new IrIntrinsic(IrIntrinsicOp.EnumIsDefined, IrType.Bool, [new IrConvert(type, R(a))])),
      F("Flagged", [a], new IrIntrinsic(IrIntrinsicOp.EnumHasFlag, IrType.Bool, [new IrConvert(type, R(a)), C(type, long.MinValue)])),
      Function("Made", IrType.U64, [n], new IrDeclare(items, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U64), [C(IrType.U64, 7), C(IrType.U64, -2)])), new IrReturn(new IrArrayLoad(R(items), R(n))))
    ], [table]) { Types = [flags, pair, words] };
    Compare(module, Enumerable.Range(0, 4).Select(index => ("Entry", new object[] { index })).Concat([("Made", [0]), ("Made", [1])])
      .Concat(module.Functions.Where(function => function.Parameters[0] == a).SelectMany(function => Edges(IrType.U64).Concat([5UL]).Select(value => (function.Name, new[] { value })))));
  }

}
