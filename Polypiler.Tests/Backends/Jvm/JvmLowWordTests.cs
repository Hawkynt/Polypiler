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
/// The low word of 64-bit arithmetic is computed on <c>int</c> (#3259). The oracles are the 64-bit arithmetic of .NET and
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

  /// <summary>Test design 9: random expressions of up to five levels.</summary>
  [Test]
  public void RandomExpressions_AgreeWithDotNet() {
    var random = new Random(3259);
    IrLocal[] narrower = [_i, _u, _b, _s];
    IrExpr Wide(IrType type, int depth) => (depth == 0 ? random.Next(3) : random.Next(12)) switch {
      0 => new IrConst(type, _values[random.Next(_values.Length)]),
      1 => To(type, R(narrower[random.Next(narrower.Length)])),
      2 => To(type, R(random.Next(2) == 0 ? _x : _y)),
      3 => new IrUnary(IrUnaryOp.BitNot, Wide(type, depth - 1)),
      4 => Bin(IrBinaryOp.ShiftLeft, Wide(type, depth - 1), I(random.Next(70))),
      5 => Bin(IrBinaryOp.ShiftRight, Wide(type, depth - 1), I(random.Next(70))),
      6 => To(type, To(_narrow[random.Next(_narrow.Length)], Wide(type == IrType.I64 ? IrType.U64 : IrType.I64, depth - 1))),
      _ => Bin(_closed[random.Next(_closed.Length)], Wide(type, depth - 1), Wide(type, depth - 1))
    };
    AgreesWithDotNet([.. Enumerable.Range(0, 400).Select(index => (IrExpr)To(_narrow[index % _narrow.Length], Wide(index % 2 == 0 ? IrType.I64 : IrType.U64, 5)))], JvmProfile.Default);
  }

}
