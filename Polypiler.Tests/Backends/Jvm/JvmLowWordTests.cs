using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The low word of 64-bit arithmetic is computed on <c>int</c> (#3259), and so are quotients, shifts to the right and
/// comparisons of operands that fit one (#3731). The oracles are the 64-bit arithmetic of .NET and
/// the verifier of java.
/// </summary>
[TestFixture]
public sealed class JvmLowWordTests {

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _s = L("s", IrType.I16);
  private static readonly IrLocal _x = L("x", IrType.I64);
  private static readonly IrLocal _y = L("y", IrType.I64);
  private static readonly IrLocal[] _parameters = [_i, _u, _b, _s, _x, _y];

  private static readonly IrType[] _narrow = [IrType.I32, IrType.U32, IrType.I16, IrType.U16, IrType.I8, IrType.U8];

  private static readonly IrBinaryOp[] _closed = [IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor];

  /// <summary>The limits of the types and the numbers next to zero.</summary>
  private static readonly long[] _values = [0, 1, -1, 7, 255, 32_768, int.MaxValue, int.MinValue, uint.MaxValue, 1L << 32, long.MaxValue, long.MinValue, 0x1234_5678_9ABC_DEF0];

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IrExpr Long(IrLocal local) => To(IrType.I64, R(local));

  /// <summary>The instructions of a function that cuts an <c>i64</c> or <c>u64</c> to an <c>i32</c>.</summary>
  private static string[] Code(IrExpr value, IrConversion contract = IrConversion.Wrap)
    => JvmMethodLengths.Instructions(new("Low", [Function("F", IrType.I32, [_i, _x, _y], new IrReturn(To(IrType.I32, value, contract)))])).Single(method => method.Key.StartsWith('F')).Value;

  /// <summary>What .NET computes: an <c>i64</c> or <c>u64</c> as its bits, a narrower integer as its value.</summary>
  private static long Value(IrExpr expression, IReadOnlyDictionary<IrLocal, long> locals) => expression switch {
    IrConst constant => constant.Value,
    IrLocalRef local => locals[local.Local],
    IrConvert convert => Wrap(convert.Type, Value(convert.Operand, locals)),
    IrUnary { Op: IrUnaryOp.Negate } unary => Wrap(unary.Type, unchecked(-Value(unary.Operand, locals))),
    IrUnary unary => Wrap(unary.Type, ~Value(unary.Operand, locals)),
    IrConditional choice => Value(Value(choice.Condition, locals) != 0 ? choice.WhenTrue : choice.WhenFalse, locals),
    IrBinary binary => Wrap(binary.Type, Value(binary, Value(binary.Left, locals), Value(binary.Right, locals))),
    _ => throw new NotSupportedException(expression.GetType().Name)
  };

  private static long Value(IrBinary binary, long left, long right) => unchecked(binary.Op switch {
    IrBinaryOp.Add => left + right,
    IrBinaryOp.Subtract => left - right,
    IrBinaryOp.Multiply => left * right,
    IrBinaryOp.And => left & right,
    IrBinaryOp.Or => left | right,
    IrBinaryOp.Xor => left ^ right,
    IrBinaryOp.ShiftLeft => left << (int)right,
    IrBinaryOp.ShiftRight when binary.Type.Integral == IrType.U64 => (long)((ulong)left >> (int)right),
    IrBinaryOp.ShiftRight => left >> (int)right,
    IrBinaryOp.ShiftRightLogical => left >>> (int)right,
    IrBinaryOp.Divide => binary.Type.Integral == IrType.U64 ? (long)((ulong)left / (ulong)right) : left / right,
    IrBinaryOp.Remainder => binary.Type.Integral == IrType.U64 ? (long)((ulong)left % (ulong)right) : left % right,
    IrBinaryOp.Equal => left == right ? 1 : 0,
    IrBinaryOp.NotEqual => left != right ? 1 : 0,
    IrBinaryOp.LessOrEqual => left <= right ? 1 : 0,
    IrBinaryOp.Greater => left > right ? 1 : 0,
    IrBinaryOp.GreaterOrEqual => left >= right ? 1 : 0,
    IrBinaryOp.Less => left < right ? 1 : 0,
    _ => throw new NotSupportedException(binary.Op.ToString())
  });

  private static long Wrap(IrType type, long value) => unchecked(type.Kind switch {
    IrTypeKind.I8 => (sbyte)value,
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I16 => (short)value,
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.I32 => (int)value,
    IrTypeKind.U32 => (uint)value,
    _ => value
  });

  /// <summary>Runs one function per expression on every row of arguments and compares the results with .NET.</summary>
  private static void AgreesWithDotNet(IReadOnlyList<IrExpr> expressions, JvmProfile profile) {
    // The result is widened, as Java has no unsigned types.
    var module = new IrModule("Low", [.. expressions.Select((expression, index) => Function("F" + index, IrType.I64, _parameters, new IrReturn(To(IrType.I64, expression))))]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    long[][] rows = [.. _values.Select((value, index) => new[] { value, _values[(index + 5) % _values.Length], _values[(index * 3 + 2) % _values.Length] })];
    var printed = RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        static final long[][] ROWS = { {{string.Join(", ", rows.Select(row => "{" + string.Join(", ", row.Select(value => value.ToString(CultureInfo.InvariantCulture) + "L")) + "}"))}} };
        public static void main(String[] args) throws Exception {
          StringBuilder lines = new StringBuilder();
          java.util.Map<String, java.lang.reflect.Method> methods = new java.util.HashMap<>();
          for (java.lang.reflect.Method method : Low.class.getMethods()) methods.put(method.getName(), method);
          for (int f = 0; f < {{expressions.Count}}; f++)
            for (long[] r : ROWS)
              lines.append(methods.get("F" + f).invoke(null, (int) r[0], (int) r[1], (byte) r[1], (short) r[2], r[1], r[2])).append('\n');
          System.out.print(lines);
        }
      }
      """).Split('\n');
    var expected = expressions.SelectMany(expression => rows.Select(row => Value(expression, new Dictionary<IrLocal, long> {
      [_i] = Wrap(IrType.I32, row[0]), [_u] = Wrap(IrType.U32, row[1]), [_b] = Wrap(IrType.U8, row[1]), [_s] = Wrap(IrType.I16, row[2]), [_x] = row[1], [_y] = row[2]
    }).ToString(CultureInfo.InvariantCulture))).ToArray();
    var wrong = expected.Zip(printed).Select((pair, at) => (pair, at)).Where(line => line.pair.First != line.pair.Second).Take(5)
      .Select(line => $"{expressions[line.at / rows.Length]} row {line.at % rows.Length}: {line.pair}");
    Assert.That(printed, Has.Length.EqualTo(expected.Length));
    Assert.That(wrong, Is.Empty);
  }

  /// <summary>Test design 1: an index of an <c>i32</c> counter needs no instruction on <c>long</c>.</summary>
  [Test]
  public void AnIndex_IsComputedOnInt() {
    var table = L("t", IrType.Array(IrType.I32));
    var index = To(IrType.I32, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Long(_i), I64(4)), I64(1)));
    var module = new IrModule("Index", [Function("At", IrType.I32, [table, _i], new IrReturn(new IrArrayLoad(R(table), index)))]);
    Assert.That(JvmMethodLengths.Instructions(module)["At([II)I"], Is.EqualTo(new[] { "aload_0", "iload_1", "iconst_4", "imul", "iconst_1", "iadd", "iaload", "ireturn" }));
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) { System.out.println(Index.At(new int[] { 1, 2, 3, 4, 5, 60 }, 1)); }
      }
      """), Is.EqualTo("60"));
  }

  /// <summary>Test design 2 and 3: every operation, over every narrower type, cut to every narrower type, at the limits.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryOperation_HasTheLowWordOfDotNet(string profile) {
    IrLocal[] narrower = [_i, _u, _b, _s];
    var wide = narrower.SelectMany(local => _closed.SelectMany(op => new[] { IrType.I64, IrType.U64 }.Select(type => (IrExpr)Bin(op, To(type, R(local)), To(type, R(_x))))))
      .Concat(_closed.Select(op => Bin(op, R(_x), R(_y))))
      .Concat(new long[] { 0, 1, 31, 32, 63, 64 }.Select(count => Bin(IrBinaryOp.ShiftLeft, Long(_u), I((int)count))))
      .Concat([new IrUnary(IrUnaryOp.Negate, Long(_i)), new IrUnary(IrUnaryOp.BitNot, Long(_u)), new IrUnary(IrUnaryOp.BitNot, To(IrType.U64, R(_x)))]);
    AgreesWithDotNet([.. wide.SelectMany((value, index) => new[] { To(_narrow[index % _narrow.Length], value), To(_narrow[(index / 6 + index + 1) % _narrow.Length], value) })], JvmProfile.Parse(profile));
  }

  /// <summary>Test design 3: a count that leaves something of the low word is taken by <c>int</c>, as 64 is no shift.</summary>
  [TestCase(0, true), TestCase(31, true), TestCase(32, false), TestCase(63, false), TestCase(64, true)]
  public void AShift_StaysOnLongFrom32On(int count, bool onInt) {
    var code = Code(Bin(IrBinaryOp.ShiftLeft, Long(_i), I(count)));
    Assert.That(code.Contains("ishl"), Is.EqualTo(onInt));
    Assert.That(code.Contains("lshl"), Is.EqualTo(!onInt));
  }

  /// <summary>A choice of two integers that need no conversion is one of <c>int</c> (#3463); one of a <c>long</c> stays one, cut once.</summary>
  [Test]
  public void AChoice_IsOfIntsWhereNeitherSideIsCut() {
    var less = Bin(IrBinaryOp.Less, R(_x), R(_y));
    var ints = Bin(IrBinaryOp.Add, new IrConditional(less, Long(_i), Long(_u)), I64(1));
    var longs = new[] { new IrConditional(less, R(_x), Long(_i)), new IrConditional(less, Long(_i), R(_x)) };
    Assert.That(Code(new IrConditional(less, Long(_i), I64(1))), Does.Not.Contain("i2l").And.Not.Contain("l2i"));
    foreach (var choice in longs)
      Assert.That(Code(choice).Count(instruction => instruction == "l2i"), Is.EqualTo(1));
    AgreesWithDotNet([To(IrType.I32, ints), .. longs.Select(value => To(IrType.I32, value))], JvmProfile.Default);
  }

  /// <summary>Test design 3: a count that is no constant may be 32 or more.</summary>
  [Test]
  public void AnUnknownCount_StaysOnLong() => Assert.That(Code(Bin(IrBinaryOp.ShiftLeft, Long(_i), R(_i))), Does.Contain("lshl").And.Not.Contain("ishl"));

  /// <summary>Test design 4: one conversion stays one; two would be one more than before.</summary>
  [Test]
  public void OneLong_IsCutFirst_TwoAreAddedFirst() {
    Assert.That(Code(Bin(IrBinaryOp.Add, R(_x), I64(4))), Is.EqualTo(new[] { "lload_1", "l2i", "iconst_4", "iadd", "ireturn" }));
    Assert.That(Code(Bin(IrBinaryOp.Add, I64(1L << 32 | 4), R(_x))), Is.EqualTo(new[] { "iconst_4", "lload_1", "l2i", "iadd", "ireturn" }));
    Assert.That(Code(Bin(IrBinaryOp.Add, R(_x), R(_y))), Is.EqualTo(new[] { "lload_1", "lload_3", "ladd", "l2i", "ireturn" }));
    Assert.That(Code(Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Add, R(_x), R(_y)), I64(3))), Is.EqualTo(new[] { "lload_1", "lload_3", "ladd", "l2i", "iconst_3", "imul", "ireturn" }));
  }

  /// <summary>Test design 5: what bit 32 and above reach is computed on <c>long</c>.</summary>
  [TestCase(IrBinaryOp.Divide, "ldiv"), TestCase(IrBinaryOp.Remainder, "lrem"), TestCase(IrBinaryOp.ShiftRight, "lshr"), TestCase(IrBinaryOp.ShiftRightLogical, "lushr")]
  public void WhatHighBitsReach_StaysOnLong(IrBinaryOp op, string instruction) {
    var count = op is IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical ? I(3) : I64(3);
    Assert.That(Code(Bin(IrBinaryOp.Add, Bin(op, R(_x), count), I64(1))).Where(name => name == instruction || name == "iadd"), Is.EqualTo(new[] { instruction, "iadd" }));
  }

  /// <summary>A number from 0 to 15, one from -8 to 7 and one of a byte, as 64-bit integers.</summary>
  private static IrExpr Nibble(IrType type) => To(type, Bin(IrBinaryOp.And, R(_i), I(15)));

  private static IrExpr Signed() => Bin(IrBinaryOp.Subtract, Nibble(IrType.I64), I64(8));

  private static readonly IrBinaryOp[] _comparisons = [IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];

  private static IEnumerable<TestCaseData> IntArithmetic() {
    IrExpr plus(IrExpr left, long right) => Bin(IrBinaryOp.Add, left, I64(right));
    IrExpr any = Long(_i);
    IEnumerable<(string Name, IrExpr Value, string[] Code)> cases = [
      ("remainder", Bin(IrBinaryOp.Remainder, plus(Nibble(IrType.I64), 4), I64(5)), ["iload_0", "bipush", "iand", "iconst_4", "iadd", "iconst_5", "irem", "ireturn"]),
      ("remainder of any int", Bin(IrBinaryOp.Remainder, any, I64(5)), ["iload_0", "iconst_5", "irem", "ireturn"]),
      ("remainder of a negative", Bin(IrBinaryOp.Remainder, Signed(), I64(3)), ["iload_0", "bipush", "iand", "bipush", "isub", "iconst_3", "irem", "ireturn"]),
      ("remainder of u64", Bin(IrBinaryOp.Remainder, Nibble(IrType.U64), U64(5)), ["iload_0", "bipush", "iand", "iconst_5", "irem", "ireturn"]),
      ("quotient", Bin(IrBinaryOp.Divide, any, I64(4)), ["iload_0", "iconst_4", "idiv", "ireturn"]),
      ("quotient by a byte", Bin(IrBinaryOp.Divide, any, Bin(IrBinaryOp.Add, Nibble(IrType.I64), I64(1))), ["iload_0", "iload_0", "bipush", "iand", "iconst_1", "iadd", "idiv", "ireturn"]),
      ("remainder of a remainder", Bin(IrBinaryOp.Remainder, plus(Bin(IrBinaryOp.Remainder, any, I64(5)), 5), I64(5)), ["iload_0", "iconst_5", "irem", "iconst_5", "iadd", "iconst_5", "irem", "ireturn"]),
      ("shift", Bin(IrBinaryOp.ShiftRight, any, I(2)), ["iload_0", "iconst_2", "ishr", "ireturn"]),
      ("shift by 31", Bin(IrBinaryOp.ShiftRight, any, I(31)), ["iload_0", "bipush", "ishr", "ireturn"]),
      ("shift by 63", Bin(IrBinaryOp.ShiftRight, any, I(63)), ["iload_0", "bipush", "ishr", "ireturn"]),
      ("shift by 64", Bin(IrBinaryOp.ShiftRight, any, I(66)), ["iload_0", "iconst_2", "ishr", "ireturn"]),
      ("logical shift", Bin(IrBinaryOp.ShiftRightLogical, Nibble(IrType.I64), I(2)), ["iload_0", "bipush", "iand", "iconst_2", "ishr", "ireturn"]),
      ("one long that fits", Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.And, R(_x), I64(255)), I64(5)), ["lload_1", "l2i", "sipush", "iand", "iconst_5", "irem", "ireturn"])
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Code).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 1, 6 and 9 of #3731: what fits an <c>int</c> is divided and shifted as one.</summary>
  [TestCaseSource(nameof(IntArithmetic))]
  public void WhatFitsAnInt_IsDividedOnInt(object value, string[] code) => Assert.That(Code((IrExpr)value), Is.EqualTo(code));

  private static IEnumerable<TestCaseData> LongArithmetic() {
    IrExpr sum(long by) => Bin(IrBinaryOp.Add, Long(_i), I64(by));
    IEnumerable<(string Name, IrExpr Value, string Instruction)> cases = [
      ("a sum above int", Bin(IrBinaryOp.Remainder, sum(1), I64(5)), "lrem"),
      ("a difference below int", Bin(IrBinaryOp.Divide, sum(-1), I64(5)), "ldiv"),
      ("a divisor above int", Bin(IrBinaryOp.Remainder, Long(_i), I64(1L << 31)), "lrem"),
      ("the smallest int by -1", Bin(IrBinaryOp.Divide, Long(_i), I64(-1)), "ldiv"),
      ("the smallest int by any", Bin(IrBinaryOp.Remainder, Long(_i), Long(_i)), "lrem"),
      ("a u32", Bin(IrBinaryOp.Remainder, To(IrType.I64, To(IrType.U32, R(_i))), I64(5)), "lrem"),
      ("a negative u64", Bin(IrBinaryOp.Remainder, To(IrType.U64, R(_i)), U64(5)), "remainderUnsigned"),
      ("two longs", Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.And, R(_x), I64(255)), Bin(IrBinaryOp.Or, Bin(IrBinaryOp.And, R(_y), I64(255)), I64(1))), "lrem"),
      ("a shifted sum", Bin(IrBinaryOp.ShiftRight, sum(1), I(1)), "lshr"),
      ("a logical shift of a negative", Bin(IrBinaryOp.ShiftRightLogical, Long(_i), I(1)), "lushr"),
      ("a shift by a variable", Bin(IrBinaryOp.ShiftRight, Long(_i), R(_i)), "lshr")
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Instruction).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 4, 5 and 9 of #3731: what may leave <c>int</c>, or overflow in it, stays on <c>long</c>.</summary>
  [TestCaseSource(nameof(LongArithmetic))]
  public void WhatMayLeaveInt_StaysOnLong(object value, string instruction) {
    var code = Code((IrExpr)value);
    Assert.That(code, instruction == "remainderUnsigned" ? Does.Contain("invokestatic") : Does.Contain(instruction));
    Assert.That(code, Has.None.EqualTo("irem").And.None.EqualTo("idiv").And.None.EqualTo("ishr"));
  }

  /// <summary>Test design 4 of #3731: the last sum and the last difference that are an <c>int</c>.</summary>
  [TestCase(IrBinaryOp.Add, int.MaxValue - 15L, true), TestCase(IrBinaryOp.Add, int.MaxValue - 14L, false)]
  [TestCase(IrBinaryOp.Subtract, 1L << 31, true), TestCase(IrBinaryOp.Subtract, (1L << 31) + 1, false)]
  public void ASum_IsAnIntUpToTheEndsOfInt(IrBinaryOp op, long by, bool onInt)
    => Assert.That(Code(Bin(IrBinaryOp.Remainder, Bin(op, Nibble(IrType.I64), I64(by)), I64(5))).Contains("irem"), Is.EqualTo(onInt));

  /// <summary>Test design 2 of #3731: two 64-bit integers that fit are compared as <c>int</c>s, and one with 0 by its sign.</summary>
  [Test]
  public void WhatFitsAnInt_IsComparedOnInt() {
    string[] Compare(IrExpr left, IrExpr right) => Code(new IrConditional(Bin(IrBinaryOp.Less, left, right), I64(1), I64(0)));
    Assert.Multiple(() => {
      Assert.That(Compare(Long(_i), I64(5)).Take(3), Is.EqualTo(new[] { "iload_0", "iconst_5", "if_icmpge" }));
      Assert.That(Compare(Bin(IrBinaryOp.Remainder, Signed(), I64(4)), I64(0)).Skip(5).Take(3), Is.EqualTo(new[] { "iconst_4", "irem", "ifge" }));
      Assert.That(Compare(Nibble(IrType.U64), U64(5)), Does.Not.Contain("invokestatic").And.Contain("if_icmpge"));
      // A long is no int without a conversion, and the largest number of a side may be one too many.
      Assert.That(Compare(Bin(IrBinaryOp.And, R(_x), I64(255)), I64(5)), Does.Contain("lcmp"));
      Assert.That(Compare(Long(_i), R(_x)), Does.Contain("lcmp"));
      Assert.That(Compare(Bin(IrBinaryOp.Add, Long(_i), I64(1)), I64(5)), Does.Contain("lcmp"));
      Assert.That(Compare(Long(_i), I64(1L << 31)), Does.Contain("lcmp"));
      Assert.That(Compare(To(IrType.U64, R(_i)), U64(5)), Does.Contain("invokestatic"));
    });
  }

  /// <summary>Test design 8 of #3731: a trap that the range excludes is not tested for, one below 0 is where the target is unsigned.</summary>
  [Test]
  public void ATrapTheRangeExcludes_HasNoCheck() {
    Assert.That(Code(Signed(), IrConversion.Trap), Is.EqualTo(new[] { "iload_0", "bipush", "iand", "bipush", "isub", "ireturn" }));
    Assert.That(Code(Bin(IrBinaryOp.Subtract, Long(_i), I64(1)), IrConversion.Trap), Does.Contain("invokestatic"));
    Assert.That(Code(To(IrType.I64, To(IrType.U32, Signed(), IrConversion.Trap))), Does.Contain("athrow"));
  }

  /// <summary>Test design 5, 6 and 10 of #3731: every operation on operands inside and outside of <c>int</c>.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryQuotientShiftAndComparison_IsTheOneOfDotNet(string profile) {
    IrExpr[] signed = [Long(_i), Signed(), Long(_u), Long(_b), Long(_s), Bin(IrBinaryOp.Add, Long(_i), I64(1)), Bin(IrBinaryOp.Subtract, Long(_i), I64(1)), new IrUnary(IrUnaryOp.Negate, Long(_i)), R(_x)];
    IrExpr[] unsigned = [To(IrType.U64, R(_i)), Nibble(IrType.U64), To(IrType.U64, R(_u)), To(IrType.U64, R(_b)), To(IrType.U64, R(_x))];
    // Never 0; -1 only beside a dividend that is not the smallest long.
    IrExpr[] divisors = [I64(3), I64(-7), I64(int.MinValue), I64(1L << 31), Bin(IrBinaryOp.Or, Nibble(IrType.I64), I64(1)), Bin(IrBinaryOp.Or, Long(_b), I64(16))];
    int[] counts = [0, 1, 31, 32, 63, 64];
    IrExpr[] results = [
      .. signed.SelectMany(left => divisors.SelectMany(right => new[] { Bin(IrBinaryOp.Divide, left, right), Bin(IrBinaryOp.Remainder, left, right) })),
      .. signed.Take(8).SelectMany(left => new[] { Bin(IrBinaryOp.Divide, left, I64(-1)), Bin(IrBinaryOp.Remainder, left, I64(-1)) }),
      .. unsigned.SelectMany(left => new IrExpr[] { U64(3), U64(1ul << 31), Bin(IrBinaryOp.Or, Nibble(IrType.U64), U64(1)) }.SelectMany(right => new[] { Bin(IrBinaryOp.Divide, left, right), Bin(IrBinaryOp.Remainder, left, right) })),
      .. signed.Concat(unsigned).SelectMany(left => counts.SelectMany(count => new[] { Bin(IrBinaryOp.ShiftRight, left, I(count)), Bin(IrBinaryOp.ShiftRightLogical, left, I(count)) })),
      .. signed.SelectMany(left => signed.Append(I64(0)).Append(I64(int.MaxValue)).SelectMany(right => _comparisons.Select(op => new IrConditional(Bin(op, left, right), I64(1), I64(0)))))
    ];
    AgreesWithDotNet([.. results.Select((value, index) => To(index % 5 == 4 ? IrType.I16 : IrType.I32, value))], JvmProfile.Parse(profile));
  }

  /// <summary>Test design 7 of #3731: a division by 0 on <c>int</c> throws as the one on <c>long</c>.</summary>
  [Test]
  public void ADivisionByZero_Throws() {
    IrFunction Of(string name, IrBinaryOp op) => Function(name, IrType.I32, [_i], new IrReturn(To(IrType.I32, Bin(op, I64(9), Long(_i)))));
    var module = new IrModule("Zero", [Of("Quotient", IrBinaryOp.Divide), Of("Remainder", IrBinaryOp.Remainder)]);
    Assert.That(JvmMethodLengths.Instructions(module).Values.SelectMany(code => code), Does.Contain("idiv").And.Contain("irem").And.Not.Contain("ldiv").And.Not.Contain("lrem"));
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          System.out.print(Zero.Quotient(-2) + " " + Zero.Remainder(-2));
          try { System.out.print(Zero.Quotient(0)); } catch (ArithmeticException thrown) { System.out.print(" !"); }
          try { System.out.print(Zero.Remainder(0)); } catch (ArithmeticException thrown) { System.out.print(" !"); }
        }
      }
      """), Is.EqualTo("-4 1 ! !"));
  }

  /// <summary>Test design 7: a conversion that traps is left out where its operand always fits, by type or by its bounds.</summary>
  [Test]
  public void AConversionThatMayTrap_IsKept() {
    IrExpr Checked(IrType type, IrExpr value) => Bin(IrBinaryOp.Add, To(type, value, IrConversion.Trap), new IrConst(type, 1));
    Assert.That(Code(Checked(IrType.I64, R(_i))), Is.EqualTo(new[] { "iload_0", "iconst_1", "iadd", "ireturn" }));
    Assert.That(Code(Checked(IrType.U64, Bin(IrBinaryOp.And, R(_i), I(15)))), Is.EqualTo(new[] { "iload_0", "bipush", "iand", "iconst_1", "iadd", "ireturn" }));
    Assert.That(Code(Checked(IrType.U64, R(_i))), Does.Contain("athrow"));
  }

  /// <summary>Test design 7: a cut that traps goes through <c>int</c> only where the value is known to fit.</summary>
  [Test]
  public void ACutThatMayTrap_IsChecked() {
    var sum = Bin(IrBinaryOp.Add, To(IrType.I64, Bin(IrBinaryOp.And, R(_i), I(255))), I64(1));
    Assert.That(Code(sum, IrConversion.Trap), Has.Some.EqualTo("iadd").And.None.EqualTo("ladd"));
    Assert.That(Code(Bin(IrBinaryOp.Add, Long(_i), I64(1)), IrConversion.Trap), Has.Some.EqualTo("ladd").And.Some.EqualTo("invokestatic"));
  }

  /// <summary>Test design 6: a trap below the cut is thrown, in its order.</summary>
  [Test]
  public void ATrapBelowTheCut_IsThrown() {
    IrExpr Low(IrExpr left, IrExpr right) => To(IrType.I32, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, left, I64(0)), right));
    var module = new IrModule("Traps", [
      Function("Quotient", IrType.I32, [_x], new IrReturn(Low(Bin(IrBinaryOp.Divide, I64(9), R(_x)), I64(5)))),
      Function("Sum", IrType.I32, [_x], new IrReturn(Low(Bin(IrBinaryOp.AddChecked, R(_x), I64(1)), I64(6))))
    ]);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        interface Body { int run(); }
        static void print(Body body) {
          try { System.out.print(body.run() + " "); } catch (ArithmeticException thrown) { System.out.print("! "); }
        }
        public static void main(String[] args) {
          print(() -> Traps.Quotient(3)); print(() -> Traps.Quotient(0)); print(() -> Traps.Sum(3)); print(() -> Traps.Sum(Long.MAX_VALUE));
        }
      }
      """), Is.EqualTo("5 ! 6 ! "));
  }

  /// <summary>Test design 8: the mask of an unsigned word keeps all of the low word, on either side a smaller one does not.</summary>
  [Test]
  public void TheMaskOfAWord_IsLeftOut() {
    Assert.That(Code(Bin(IrBinaryOp.And, R(_x), I64(0xFFFFFFFF))), Is.EqualTo(new[] { "lload_1", "l2i", "ireturn" }));
    Assert.That(Code(Bin(IrBinaryOp.And, R(_x), I64(0x7FFFFFFF))), Is.EqualTo(new[] { "lload_1", "l2i", "ldc", "iand", "ireturn" }));
  }

  /// <summary>Random 64-bit expressions of up to so many levels over the parameters and the values at the ends of the types.</summary>
  private static Func<IrType, int, IrExpr> RandomWide(Random random) {
    IrLocal[] narrower = [_i, _u, _b, _s];
    return Wide;

    IrExpr Wide(IrType type, int depth) => (depth == 0 ? random.Next(3) : random.Next(15)) switch {
      0 => new IrConst(type, _values[random.Next(_values.Length)]),
      1 => To(type, R(narrower[random.Next(narrower.Length)])),
      2 => To(type, R(random.Next(2) == 0 ? _x : _y)),
      3 => new IrUnary(IrUnaryOp.BitNot, Wide(type, depth - 1)),
      4 => Bin(IrBinaryOp.ShiftLeft, Wide(type, depth - 1), I(random.Next(70))),
      5 => Bin(IrBinaryOp.ShiftRight, Wide(type, depth - 1), I(random.Next(70))),
      12 => Bin(random.Next(2) == 0 ? IrBinaryOp.Divide : IrBinaryOp.Remainder, Wide(type, depth - 1), new IrConst(type, random.Next(2) == 0 ? 7 : 1L << 31)),
      13 => new IrConditional(Bin(_comparisons[type == IrType.I64 ? random.Next(6) : random.Next(2)], Wide(type, depth - 1), Wide(type, depth - 1)), Wide(type, 0), Wide(type, 0)),
      14 => Bin(IrBinaryOp.ShiftRightLogical, Wide(type, depth - 1), I(random.Next(70))),
      6 => To(type, To(_narrow[random.Next(_narrow.Length)], Wide(type == IrType.I64 ? IrType.U64 : IrType.I64, depth - 1))),
      _ => Bin(_closed[random.Next(_closed.Length)], Wide(type, depth - 1), Wide(type, depth - 1))
    };
  }

  /// <summary>Test design 3 of #3731: what .NET computes for a random expression, and for each part of it, is in its range.</summary>
  [Test]
  public void Range_HoldsWhatDotNetComputes() {
    var random = new Random(3731);
    var (wide, bounds, outside, narrowed) = (RandomWide(random), new JvmValueBounds(), new List<string>(), 0);
    for (var round = 0; round < 3_000; ++round) {
      var expression = wide(round % 2 == 0 ? IrType.I64 : IrType.U64, 4);
      foreach (var part in IrTree.Nodes(expression).Where(node => node.Type.IsInteger)) {
        var (min, max) = bounds.Range(part);
        narrowed += min > IrOperators.Minimum(part.Type) || max < IrOperators.Maximum(part.Type) ? 1 : 0;
        for (var row = 0; row < _values.Length; ++row) {
          var (first, second, third) = (_values[row], _values[(row + 5) % _values.Length], _values[random.Next(_values.Length)]);
          var bits = Value(part, new Dictionary<IrLocal, long> {
            [_i] = Wrap(IrType.I32, first), [_u] = Wrap(IrType.U32, second), [_b] = Wrap(IrType.U8, second), [_s] = Wrap(IrType.I16, third), [_x] = second, [_y] = third
          });
          var value = part.Type == IrType.U64 ? (Int128)(ulong)bits : bits;
          if (value < min || value > max)
            outside.Add($"{part}: {value} is not in {min} to {max}");
        }
      }
    }

    Assert.That(outside.Take(3), Is.Empty);
    Assert.That(narrowed, Is.GreaterThan(3_000), "the check says nothing where every range is the one of the type");
  }

  /// <summary>Test design 9: random expressions of up to five levels.</summary>
  [Test]
  public void RandomExpressions_AgreeWithDotNet() {
    var random = new Random(3259);
    var wide = RandomWide(random);
    AgreesWithDotNet([.. Enumerable.Range(0, 400).Select(index => (IrExpr)To(_narrow[index % _narrow.Length], wide(index % 2 == 0 ? IrType.I64 : IrType.U64, 5)))], JvmProfile.Default);
  }

}
