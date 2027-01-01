using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// A check, a mask or an unsigned call stands only where the operands need it (#3133). The oracles are the arithmetic
/// of .NET, the verifier of java and, for whole programs, the value the interpreter gives.
/// </summary>
[TestFixture]
public sealed class JvmValueBoundsTests {

  private const ulong Int = int.MaxValue;
  private const ulong Word = uint.MaxValue;

  /// <summary><c>sipush 255; iand</c>.</summary>
  private const string Mask = "\u0011\0\u00FF\u007E";

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _v = L("v", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _bytes = L("bytes", IrType.Array(IrType.U8));

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrDeclare Let(IrLocal local, IrExpr? value) => new(local, value);

  private static IrReturn Give(IrExpr value) => new(value);

  private static string Class(params IrFunction[] functions) => string.Concat(JvmEmitter
    .Emit(new IrModule("Bounds", functions), JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class })
    .Select(file => Encoding.Latin1.GetString(file.GetBytes())));

  private static string[] Printed(IrModule module, string profile, IEnumerable<string> calls) {
    var target = JvmProfile.Parse(profile);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    // One method per hundred calls: a method of Java ends at 65,535 bytes. A lambda for each would be a class for each.
    var parts = calls.Chunk(100).ToList();
    return RunHarness(JvmEmitter.Emit(module, target), $$"""
      public class Harness {
        {{string.Join("\n  ", parts.Select((part, index) => $"static Object part{index}(int n) {{ switch (n) {{ {string.Concat(part.Select((call, number) => $"case {number}: return {call}; "))}default: throw new IllegalStateException(); }} }}"))}}
        static Object run(int part, int n) {
          switch (part) { {{string.Concat(parts.Select((_, index) => $"case {index}: return part{index}(n); "))}}default: throw new IllegalStateException(); }
        }
        public static void main(String[] args) {
          StringBuilder out = new StringBuilder();
          int[] sizes = { {{string.Join(", ", parts.Select(part => part.Length))}} };
          for (int part = 0; part < sizes.length; ++part)
            for (int n = 0; n < sizes[part]; ++n) {
              try { out.append(run(part, n)); } catch (ArithmeticException thrown) { out.append("trap"); }
              out.append('\n');
            }
          System.out.print(out);
        }
      }
      """).Split('\n');
  }

  private static string Interpreted(IrModule module, string function, params object[] arguments) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, function, arguments), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "trap";
    }
  }

  private static IEnumerable<TestCaseData> Expressions() {
    IrExpr small = Bin(IrBinaryOp.And, R(_i), I(100)), octet = To(IrType.I32, R(_b));
    IEnumerable<(string Name, IrExpr Value, ulong? Bound)> cases = [
      ("constant", I(7), 7), ("negative constant", I(-1), null), ("largest u32", U32(uint.MaxValue), Word), ("largest u64", U64(ulong.MaxValue), ulong.MaxValue),
      ("true", B(true), 1), ("comparison", Bin(IrBinaryOp.Less, R(_i), I(0)), 1), ("real number", F64(1), null),
      ("i32", R(_i), null), ("u32", R(_u), Word), ("i64", R(_l), null), ("u64", R(_w), ulong.MaxValue), ("u8", R(_b), 255),
      ("array length", new IrArrayLength(R(_bytes)), Int), ("element", new IrArrayLoad(R(_bytes), R(_i)), 255),
      ("string length", new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrStrConst("a")]), Int),
      ("list count", new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])]), Int),
      ("and", small, 100), ("and, constant first", Bin(IrBinaryOp.And, I(100), R(_i)), 100), ("and of two", Bin(IrBinaryOp.And, octet, I(100)), 100),
      ("and of negatives", Bin(IrBinaryOp.And, R(_i), I(-2)), null),
      ("or", Bin(IrBinaryOp.Or, small, octet), 255), ("xor", Bin(IrBinaryOp.Xor, small, I(4)), 127), ("or of zeros", Bin(IrBinaryOp.Or, I(0), I(0)), 1),
      ("or with a negative", Bin(IrBinaryOp.Or, small, R(_i)), null), ("xor of u32", Bin(IrBinaryOp.Xor, R(_u), U32(1)), Word),
      ("shift left", Bin(IrBinaryOp.ShiftLeft, octet, I(8)), 255 << 8), ("shift left to the sign", Bin(IrBinaryOp.ShiftLeft, octet, I(24)), null),
      ("shift left of u32", Bin(IrBinaryOp.ShiftLeft, To(IrType.U32, R(_b)), I(24)), 255u << 24), ("shift left past u32", Bin(IrBinaryOp.ShiftLeft, To(IrType.U32, R(_b)), I(25)), Word),
      ("shift left by a variable", Bin(IrBinaryOp.ShiftLeft, small, R(_v)), null), ("shift left of a negative", Bin(IrBinaryOp.ShiftLeft, R(_i), I(1)), null),
      ("shift right", Bin(IrBinaryOp.ShiftRight, octet, I(4)), 15), ("shift right of a negative", Bin(IrBinaryOp.ShiftRight, R(_i), I(4)), null),
      ("shift right by a variable", Bin(IrBinaryOp.ShiftRight, octet, R(_v)), 255), ("shift right by the width", Bin(IrBinaryOp.ShiftRight, octet, I(32)), 255),
      ("shift right of u32", Bin(IrBinaryOp.ShiftRight, R(_u), I(1)), Int),
      ("logical shift", Bin(IrBinaryOp.ShiftRightLogical, R(_i), I(1)), Int), ("logical shift by 0", Bin(IrBinaryOp.ShiftRightLogical, R(_i), I(0)), null),
      ("logical shift by a variable", Bin(IrBinaryOp.ShiftRightLogical, R(_i), R(_v)), null), ("logical shift of i64", Bin(IrBinaryOp.ShiftRightLogical, R(_l), I(1)), long.MaxValue),
      ("logical shift of a bound", Bin(IrBinaryOp.ShiftRightLogical, octet, I(4)), 15), ("logical shift of u32", Bin(IrBinaryOp.ShiftRightLogical, R(_u), I(24)), 255),
      ("sum", Plus(small, octet), 355), ("sum at the maximum", Plus(I(int.MaxValue - 255), octet), Int), ("sum above it", Plus(I(int.MaxValue - 254), octet), null),
      ("sum of u32 at the maximum", Plus(U32(uint.MaxValue - 255), To(IrType.U32, R(_b))), Word), ("sum of u32 above it", Plus(U32(uint.MaxValue - 1), U32(5)), Word),
      ("sum with a negative", Plus(small, R(_i)), null), ("sum of u64", Plus(R(_w), R(_w)), ulong.MaxValue),
      ("checked sum", Bin(IrBinaryOp.AddChecked, small, octet), 355), ("checked product", Bin(IrBinaryOp.MultiplyChecked, small, octet), 25_500),
      ("product", Bin(IrBinaryOp.Multiply, octet, octet), 65_025), ("product above the maximum", Bin(IrBinaryOp.Multiply, octet, I(int.MaxValue / 255 + 1)), null),
      ("product at it", Bin(IrBinaryOp.Multiply, octet, I(int.MaxValue / 255)), 255ul * (int.MaxValue / 255)), ("product of u64", Bin(IrBinaryOp.Multiply, R(_w), R(_w)), ulong.MaxValue),
      ("difference", Bin(IrBinaryOp.Subtract, small, I(1)), null), ("difference of u32", Bin(IrBinaryOp.Subtract, R(_u), U32(1)), Word),
      ("quotient", Bin(IrBinaryOp.Divide, octet, I(10)), 25), ("quotient by a variable", Bin(IrBinaryOp.Divide, octet, small), 255), ("quotient by 0", Bin(IrBinaryOp.Divide, octet, I(0)), 255),
      ("quotient by a negative", Bin(IrBinaryOp.Divide, octet, I(-1)), null), ("quotient of a negative", Bin(IrBinaryOp.Divide, R(_i), I(10)), null),
      ("remainder", Bin(IrBinaryOp.Remainder, octet, I(10)), 9), ("remainder of less", Bin(IrBinaryOp.Remainder, octet, I(1000)), 255), ("remainder by 0", Bin(IrBinaryOp.Remainder, octet, I(0)), 255),
      ("remainder by a negative", Bin(IrBinaryOp.Remainder, octet, I(-3)), 255), ("remainder by a variable", Bin(IrBinaryOp.Remainder, octet, R(_i)), 255),
      ("remainder of a negative", Bin(IrBinaryOp.Remainder, R(_i), I(10)), null), ("remainder of u32", Bin(IrBinaryOp.Remainder, R(_u), U32(26)), 25),
      ("conditional", new IrConditional(B(true), small, octet), 255), ("conditional with a negative", new IrConditional(B(true), small, R(_i)), null), ("conditional, negative first", new IrConditional(B(true), R(_i), small), null),
      ("conversion", To(IrType.I64, octet), 255), ("conversion that fits", To(IrType.U8, small), 100), ("conversion that cuts", To(IrType.U8, I(256)), 255),
      ("conversion to signed", To(IrType.I8, R(_b)), null), ("conversion of a negative", To(IrType.U32, R(_i)), Word), ("conversion of a word", To(IrType.I64, R(_u)), Word),
      ("conversion of a real number", To(IrType.U32, F64(1), IrConversion.Saturate), Word), ("conversion to a real number", To(IrType.F64, R(_b)), null),
      ("bound value", new IrBind(_v, octet), 255)
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Bound).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 4 and 5: the bound of every operator with a rule, on both sides of the limit of its type.</summary>
  [TestCaseSource(nameof(Expressions))]
  public void Bound_OfAnExpression(object value, object? bound) {
    var bounds = new JvmValueBounds();
    Assert.That((bounds.Of((IrExpr)value), bounds.Of((IrExpr)value)), Is.EqualTo(((ulong?)bound, (ulong?)bound)));
  }

  private static IEnumerable<TestCaseData> Ranges() {
    IrExpr small = Bin(IrBinaryOp.And, R(_i), I(100)), octet = To(IrType.I32, R(_b)), around = Bin(IrBinaryOp.Subtract, small, I(50));
    var (any, longest) = ((int.MinValue, int.MaxValue), (long.MinValue, long.MaxValue));
    IEnumerable<(string Name, IrExpr Value, (Int128 Min, Int128 Max) Range)> cases = [
      ("a bound", small, (0, 100)), ("negative constant", I(-7), (-7, -7)), ("positive constant", I(7), (7, 7)), ("largest u64", U64(ulong.MaxValue), (ulong.MaxValue, ulong.MaxValue)),
      ("i8", R(L("s", IrType.I8)), (sbyte.MinValue, sbyte.MaxValue)), ("i32", R(_i), any), ("i64", R(_l), longest), ("u32", R(_u), (0, uint.MaxValue)),
      ("widened", To(IrType.I64, R(_i)), any), ("widened to unsigned", To(IrType.U64, R(_i)), (0, ulong.MaxValue)), ("cut", To(IrType.I8, R(_i)), (sbyte.MinValue, sbyte.MaxValue)),
      ("cut where it fits", To(IrType.I8, around), (-50, 50)), ("from a real number", To(IrType.I32, F64(1), IrConversion.Saturate), any),
      ("sum", Plus(around, small), (-50, 150)), ("checked sum", Bin(IrBinaryOp.AddChecked, around, I(-1)), (-51, 49)), ("sum above int", Plus(around, I(int.MaxValue)), any),
      ("sum of longs", Plus(To(IrType.I64, R(_i)), I64(1)), (int.MinValue + 1L, 1L << 31)),
      ("difference", around, (-50, 50)), ("checked difference", Bin(IrBinaryOp.SubtractChecked, octet, octet), (-255, 255)), ("difference of u32", Bin(IrBinaryOp.Subtract, To(IrType.U32, R(_b)), U32(1)), (0, uint.MaxValue)),
      ("difference down to the smallest", Bin(IrBinaryOp.Subtract, I(-101), Plus(I(int.MaxValue - 200), small)), (int.MinValue, -101)),
      ("product", Bin(IrBinaryOp.Multiply, around, I(-3)), (-150, 150)), ("product of two", Bin(IrBinaryOp.Multiply, around, Plus(around, I(10))), (-3000, 3000)), ("checked product", Bin(IrBinaryOp.MultiplyChecked, around, I(2)), (-100, 100)),
      ("negation", new IrUnary(IrUnaryOp.Negate, octet), (-255, 0)), ("negation of any", new IrUnary(IrUnaryOp.Negate, R(_i)), any), ("complement", new IrUnary(IrUnaryOp.BitNot, octet), any),
      ("quotient", Bin(IrBinaryOp.Divide, around, I(7)), (-7, 7)), ("quotient by a negative", Bin(IrBinaryOp.Divide, octet, I(-2)), (-127, 0)), ("quotient by 0", Bin(IrBinaryOp.Divide, around, I(0)), any),
      ("quotient by a variable", Bin(IrBinaryOp.Divide, around, small), any), ("quotient by -1", Bin(IrBinaryOp.Divide, R(_i), I(-1)), any),
      ("remainder", Bin(IrBinaryOp.Remainder, R(_i), I(5)), (-4, 4)), ("remainder of less", Bin(IrBinaryOp.Remainder, around, I(1000)), (-50, 50)), ("remainder by a negative", Bin(IrBinaryOp.Remainder, R(_l), I64(-5)), (-4, 4)),
      ("remainder of negatives", Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.Subtract, small, I(200)), I(7)), (-6, 0)), ("remainder by a variable", Bin(IrBinaryOp.Remainder, R(_i), small), (-99, 99)),
      ("remainder by the smallest", Bin(IrBinaryOp.Remainder, R(_i), I(int.MinValue)), (-int.MaxValue, int.MaxValue)), ("remainder by 0", Bin(IrBinaryOp.Remainder, around, I(0)), (0, 0)),
      ("shift", Bin(IrBinaryOp.ShiftRight, around, I(1)), (-25, 25)), ("shift by 33", Bin(IrBinaryOp.ShiftRight, R(_i), I(33)), (int.MinValue >> 1, int.MaxValue >> 1)), ("shift by a variable", Bin(IrBinaryOp.ShiftRight, around, R(_i)), any),
      ("logical shift", Bin(IrBinaryOp.ShiftRightLogical, around, I(0)), any), ("and of negatives", Bin(IrBinaryOp.And, around, I(-2)), any),
      ("choice", new IrConditional(B(true), around, octet), (-50, 255)), ("choice, the smaller last", new IrConditional(B(true), octet, around), (-50, 255))
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Range).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 3 of #3731: the smallest and the largest value of every operator with a rule, negative ones too.</summary>
  [TestCaseSource(nameof(Ranges))]
  public void Range_OfAnExpression(object value, object range)
    => Assert.That(new JvmValueBounds().Range((IrExpr)value), Is.EqualTo(((Int128, Int128))range));

  /// <summary>A constant of the module is as good as the number itself; an array is no number.</summary>
  [TestCase(5, 5ul)]
  [TestCase(-5, null)]
  public void Bound_OfANamedConstant(int value, object? bound)
    => Assert.That(new JvmValueBounds().Of(new IrConstRef(new IrModuleConst("C", IrType.I32, [value]))), Is.EqualTo((ulong?)bound));

  /// <summary>Test design 2: the sign bit decides, of 32 bits and of 64.</summary>
  [Test]
  public void NeverNegative_EndsWhereTheSignBitIsSet() {
    var bounds = new JvmValueBounds();
    Assert.That(new IrExpr[] { U32(0x7FFFFFFF), U32(0x80000000), U64(long.MaxValue), U64(1ul << 63), To(IrType.U64, R(_u)), R(_b), F64(1) }.Select(bounds.IsNeverNegative),
      Is.EqualTo(new[] { true, false, true, false, true, true, false }));
  }

  private static IEnumerable<TestCaseData> Locals() {
    IrExpr octet = To(IrType.I32, R(_b));
    IEnumerable<(string Name, IrStmt[] Body, ulong? Bound)> cases = [
      ("written once", [Let(_v, I(200))], 255),
      ("written twice", [Let(_v, I(1)), new IrAssign(_v, I(300))], 32_767),
      ("written a negative", [Let(_v, I(1)), new IrIf(B(true), Block(new IrAssign(_v, I(-1))), null)], null),
      ("without a value first", [Let(_v, null), new IrAssign(_v, octet)], 255),
      ("from a local that is written later", [Let(_v, I(0)), Let(_x, I(0)), new IrWhile(B(true), Block(new IrAssign(_v, R(_x)), new IrAssign(_x, octet)))], 255),
      ("from a local that turns negative", [Let(_v, I(0)), Let(_x, I(0)), new IrWhile(B(true), Block(new IrAssign(_v, R(_x)), new IrAssign(_x, R(_i))))], null),
      ("counted up", [Let(_v, I(0)), new IrWhile(B(true), Block(new IrAssign(_v, Plus(R(_v), I(1)))))], null),
      ("counted within a mask", [Let(_v, I(0)), new IrWhile(B(true), Block(new IrAssign(_v, Bin(IrBinaryOp.And, Plus(R(_v), I(1)), I(15)))))], 127),
      ("a step", [Let(_v, I(0)), new IrExprStmt(new IrStep(R(_v), true, true, false))], null),
      ("a parameter", [new IrAssign(_v, I(0))], null),
      ("bound in an expression", [new IrExprStmt(new IrBind(_v, octet))], 255),
      ("the element of a list", [Let(_v, I(0)), new IrForEachCollection(new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), []), EnumerationMode.Live, _v, null, Block())], null),
      ("the element of a sequence", [Let(_v, I(0)), new IrForEachSequence(_v, new IrArraySequence(new IrNewArray(IrType.Array(IrType.I32), I(1))), Block())], null),
      ("in a lambda", [Let(_v, I(0)), new IrExprStmt(IrLambda.Of([], IrType.Void, [], Block(new IrAssign(_v, R(_i)))))], null)
    ];
    return cases.Select(entry => new TestCaseData(entry.Body, entry.Bound).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 8 and 9: a local has the largest bound of what is written to it, wherever that stands.</summary>
  [TestCaseSource(nameof(Locals))]
  public void Bound_OfALocal(object body, object? bound)
    => Assert.That(new JvmValueBounds(Block((IrStmt[])body), _ => true).Of(R(_v)), Is.EqualTo((ulong?)bound));

  /// <summary>Test design 9: a local other code writes too, and one that is no integer.</summary>
  [Test]
  public void Bound_OfALocalThatIsShared_IsTheOneOfItsType() {
    var real = L("real", IrType.F64);
    var bounds = new JvmValueBounds(Block(Let(_v, I(1)), Let(_u, U32(1)), Let(real, F64(1))), local => local == real);
    Assert.That(new[] { bounds.Of(R(_v)), bounds.Of(R(_u)), bounds.Of(R(real)) }, Is.EqualTo(new ulong?[] { null, Word, null }));
  }

  private static IEnumerable<TestCaseData> Counters() {
    IrStmt add(int by) => new IrAssign(_v, Plus(R(_v), I(by)));
    IrStmt start = Let(_v, I(0));
    IrExpr compare(IrBinaryOp op, IrExpr limit) => Bin(op, R(_v), limit);
    var below = compare(IrBinaryOp.Less, I(8));
    var other = Bin(IrBinaryOp.Less, R(_i), I(3));
    IrStmt loop(IrExpr condition, params IrStmt[] body) => new IrFor(condition, Block(body), Block(add(1)));
    IrStmt pass(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, Block([.. body, add(1)]));
    IrStmt call(params IrStmt[] body) => new IrExprStmt(new IrInvoke(IrType.Void, IrLambda.Of([], IrType.Void, [], Block(body)), []));
    IrStmt step(bool isUp) => new IrExprStmt(new IrStep(R(_v), isUp, true, false));
    IEnumerable<(string Name, IrStmt[] Body, ulong? Bound)> cases = [
      ("for", [start, loop(below)], 127),
      ("while", [start, pass(below)], 127),
      ("by 4", [start, new IrFor(below, Block(), Block(add(4)))], 127),
      ("a step", [start, new IrFor(below, Block(), Block(step(true)))], 127),
      ("a step down", [start, new IrFor(below, Block(), Block(step(false)))], null),
      ("at most", [start, loop(compare(IrBinaryOp.LessOrEqual, I(8)))], 127),
      ("the limit first", [start, loop(Bin(IrBinaryOp.Greater, I(8), R(_v)))], 127),
      ("the limit first, at most", [start, loop(Bin(IrBinaryOp.GreaterOrEqual, I(8), R(_v)))], 127),
      ("and", [start, loop(Bin(IrBinaryOp.LogicalAnd, other, below))], 127),
      ("and, both computed", [start, loop(Bin(IrBinaryOp.And, below, other))], 127),
      ("if", [start, new IrWhile(B(true), Block(new IrIf(below, Block(add(1)), null)))], 127),
      ("the smaller of two limits", [start, loop(below, new IrIf(compare(IrBinaryOp.Less, I(1000)), Block(new IrExprStmt(R(_v))), null))], 127),
      ("widened", [start, loop(Bin(IrBinaryOp.Less, To(IrType.I64, R(_v)), I64(8)))], 127),
      ("two locals that limit each other", [start, Let(_x, I(0)), loop(Bin(IrBinaryOp.LogicalAnd, compare(IrBinaryOp.LessOrEqual, R(_x)), Bin(IrBinaryOp.LessOrEqual, R(_x), R(_v))))], 1),
      ("above", [start, loop(compare(IrBinaryOp.Greater, I(8)))], null),
      ("equal", [start, loop(compare(IrBinaryOp.Equal, I(8)))], null),
      ("or", [start, loop(Bin(IrBinaryOp.LogicalOr, other, below))], null),
      ("two constants", [start, loop(Bin(IrBinaryOp.Less, I(1), I(8)))], null),
      ("floats", [start, loop(Bin(IrBinaryOp.Less, F64(1), F64(8)))], null),
      ("cut", [start, loop(Bin(IrBinaryOp.Less, To(IrType.U8, R(_v)), C(IrType.U8, 8)))], null),
      ("at most 126", [start, loop(compare(IrBinaryOp.LessOrEqual, I(126)))], 127),
      ("at most 127", [start, loop(compare(IrBinaryOp.LessOrEqual, I(127)))], 255),
      ("below 127", [start, loop(compare(IrBinaryOp.Less, I(127)))], 127),
      ("below 128", [start, loop(compare(IrBinaryOp.Less, I(128)))], 255),
      ("below 0", [start, loop(compare(IrBinaryOp.Less, I(0)))], 1),
      ("below any", [start, loop(compare(IrBinaryOp.Less, R(_i)))], Int),
      ("below any, by 2", [start, new IrFor(compare(IrBinaryOp.Less, R(_i)), Block(), Block(add(2)))], null),
      ("at most any", [start, loop(compare(IrBinaryOp.LessOrEqual, R(_i)))], null),
      ("below a length", [start, loop(compare(IrBinaryOp.Less, new IrArrayLength(R(_bytes))))], Int),
      ("below any, widened", [start, loop(Bin(IrBinaryOp.Less, To(IrType.I64, R(_v)), To(IrType.I64, R(_i))))], Int),
      ("below any long", [start, loop(Bin(IrBinaryOp.Less, To(IrType.I64, R(_v)), R(_l)))], null),
      ("written in the body", [start, loop(below, add(1))], null),
      ("set in the body", [start, new IrWhile(below, Block(new IrAssign(_v, Plus(Bin(IrBinaryOp.Multiply, R(_v), I(2)), I(1)))))], 127),
      ("written in the body before a step", [start, pass(below, add(1))], null),
      ("written in a branch", [start, pass(below, new IrIf(other, Block(add(1)), null))], null),
      ("written by a step", [start, pass(below, step(true))], null),
      ("written by a binding", [start, pass(below, new IrExprStmt(new IrBind(_v, R(_v))))], null),
      ("written by a lambda in place", [start, pass(below, call(add(1)))], null),
      ("written by the element of a list", [start, loop(below, new IrForEachCollection(new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), []), EnumerationMode.Live, _v, null, Block()))], null),
      ("written by the condition", [start, pass(Bin(IrBinaryOp.LogicalAnd, below, Bin(IrBinaryOp.Less, new IrStep(R(_v), true, true, false), I(9))))], null),
      ("written in its own value", [start, new IrWhile(below, Block(new IrAssign(_v, Plus(new IrStep(R(_v), true, true, false), R(_v)))))], null),
      ("before an inner loop", [start, new IrWhile(below, Block(add(1), new IrWhile(other, Block(new IrExprStmt(R(_i))))))], 127),
      ("behind an inner loop", [start, pass(below, new IrWhile(other, Block(new IrExprStmt(R(_i)))))], 127),
      ("behind an inner loop that writes it", [start, pass(below, new IrWhile(other, Block(new IrAssign(_v, I(0)))))], null),
      ("in an inner loop", [start, new IrWhile(below, Block(new IrWhile(other, Block(add(1)))))], null),
      ("in an inner loop with the limit", [start, new IrWhile(below, Block(new IrWhile(below, Block(add(1)))))], 127),
      ("in the step of an inner loop", [start, new IrWhile(below, Block(loop(other)))], null),
      ("from a negative", [Let(_v, I(-1)), loop(below)], null),
      ("a parameter", [loop(below)], null),
      ("from another local", [Let(_v, I(0)), Let(_x, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_x), I(8)), Block(new IrAssign(_v, Bin(IrBinaryOp.Multiply, R(_x), I(4)))), Block(new IrAssign(_x, Plus(R(_x), I(1)))))], 127),
      ("do", [start, new IrDoWhile(Block(add(1)), below)], null),
      ("the else", [start, new IrWhile(B(true), Block(new IrIf(below, Block(), Block(add(1)))))], null),
      ("behind the if", [start, new IrWhile(B(true), Block(new IrIf(below, Block(), null), add(1)))], null),
      ("in a switch", [start, new IrWhile(below, Block(new IrSwitch(R(_i), [new IrSwitchSection([1], false, Block(add(1)))])))], null),
      ("behind a switch", [start, pass(below, new IrSwitch(R(_i), [new IrSwitchSection([1], false, Block(new IrExprStmt(R(_i))))]))], 127),
      ("in a try", [start, new IrWhile(below, Block(new IrTry(Block(add(1)), [], Block())))], null)
    ];
    return cases.Select(entry => new TestCaseData(entry.Body, entry.Bound).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design of #3687: a value written under a condition of its loop or <c>if</c> is bounded by it, up to the next write.</summary>
  [TestCaseSource(nameof(Counters))]
  public void Bound_OfACounter(object body, object? bound)
    => Assert.That(new JvmValueBounds(Block((IrStmt[])body), _ => true).Of(R(_v)), Is.EqualTo((ulong?)bound));

  /// <summary>Test design of #3687: a counter other code writes too has no limit.</summary>
  [Test]
  public void Bound_OfACounterThatIsShared_IsTheOneOfItsType() {
    var body = Block(Let(_v, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_v), I(8)), Block(), Block(new IrAssign(_v, Plus(R(_v), I(1))))));
    Assert.That(new JvmValueBounds(body, _ => false).Of(R(_v)), Is.Null);
  }

  private static IEnumerable<TestCaseData> Shapes() {
    var u32 = To(IrType.U32, R(_b));
    IrExpr less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);
    IEnumerable<(string Name, IrExpr Value, string Absent, string Present)> cases = [
      ("constant index", less(U32(3), To(IrType.U32, new IrArrayLength(R(_bytes)))), "compareUnsigned", ""),
      ("byte index", less(u32, To(IrType.U32, new IrArrayLength(R(_bytes)))), "compareUnsigned", ""),
      ("any index", less(R(_u), To(IrType.U32, new IrArrayLength(R(_bytes)))), "\0", "compareUnsigned"),
      ("byte above 0", Bin(IrBinaryOp.Greater, u32, U32(0)), "compareUnsigned", ""),
      ("any above 0", Bin(IrBinaryOp.Greater, R(_u), U32(0)), "\0", "compareUnsigned"),
      ("wide byte", less(To(IrType.U64, R(_b)), To(IrType.U64, R(_u))), "compareUnsigned", ""),
      ("any wide", less(R(_w), U64(5)), "\0", "compareUnsigned"),
      ("unsigned remainder", Bin(IrBinaryOp.Remainder, u32, U32(26)), "remainderUnsigned", ""),
      ("any unsigned remainder", Bin(IrBinaryOp.Remainder, R(_u), new IrBinary(IrBinaryOp.Or, R(_u), U32(1))), "\0", "remainderUnsigned"),
      ("unsigned quotient by the sign bit", Bin(IrBinaryOp.Divide, u32, U32(0x80000001)), "\0", "divideUnsigned"),
      ("remainder by 16", Bin(IrBinaryOp.Remainder, R(_i), I(16)), "overflow", ""),
      ("remainder by -1", Bin(IrBinaryOp.Remainder, R(_i), I(-1)), "\0", "overflow"),
      ("quotient of 100", Bin(IrBinaryOp.Divide, I(-100), R(_i)), "overflow", ""),
      ("quotient of the minimum", Bin(IrBinaryOp.Divide, I(int.MinValue), R(_i)), "\0", "overflow"),
      ("quotient of a byte", Bin(IrBinaryOp.Divide, To(IrType.I32, R(_b)), R(_i)), "overflow", ""),
      ("quotient by a byte", Bin(IrBinaryOp.Divide, R(_l), To(IrType.I64, R(_b))), "overflow", ""),
      ("any quotient", Bin(IrBinaryOp.Divide, R(_l), R(_l)), "\0", "overflow"),
      ("trap that cannot happen", To(IrType.U8, Bin(IrBinaryOp.And, R(_i), I(255)), IrConversion.Trap), "overflow", ""),
      ("trap that can", To(IrType.U8, Bin(IrBinaryOp.And, R(_i), I(256)), IrConversion.Trap), "\0", "overflow"),
      ("trap from 64 bits that cannot", To(IrType.I32, Bin(IrBinaryOp.And, R(_l), I64(int.MaxValue)), IrConversion.Trap), "toIntExact", ""),
      ("trap from 64 bits that can", To(IrType.I32, Bin(IrBinaryOp.And, R(_l), I64(1L << 31)), IrConversion.Trap), "\0", "toIntExact")
    ];
    return cases.Select(entry => new TestCaseData(entry.Value, entry.Absent, entry.Present).SetArgDisplayNames(entry.Name));
  }

  /// <summary>Test design 1, 2, 3 and 7: which instructions a method has; an unsigned call and an exception are names in the constants of its class.</summary>
  [TestCaseSource(nameof(Shapes))]
  public void Method_HasTheCallOrTheCheck_OnlyWhereItsOperandsNeedIt(object value, string absent, string present) {
    var text = Class(Function("F", ((IrExpr)value).Type, [_i, _u, _l, _w, _b, _bytes], Give((IrExpr)value)));
    if (absent != "\0")
      Assert.That(text, Does.Not.Contain(absent));

    Assert.That(text, Does.Contain(present));
  }

  /// <summary>Test design 6 and 10: a mask stands where a byte comes in, not where it is loaded again or where the value fits.</summary>
  [Test]
  public void Byte_InASlot_IsMaskedOnce() {
    int Masks(params IrStmt[] body) => Class(Function("F", IrType.I32, [_bytes, _i], body)).Split(Mask).Length - 1;
    var loaded = Let(_b, new IrArrayLoad(R(_bytes), I(0)));
    Assert.Multiple(() => {
      Assert.That(Masks(loaded, Give(Plus(To(IrType.I32, R(_b)), To(IrType.I32, R(_b))))), Is.EqualTo(1));
      Assert.That(Masks(Let(_b, To(IrType.U8, R(_i))), Give(To(IrType.I32, R(_b)))), Is.EqualTo(1));
      Assert.That(Masks(Let(_b, To(IrType.U8, Bin(IrBinaryOp.ShiftRightLogical, R(_i), I(24)))), Give(To(IrType.I32, R(_b)))), Is.Zero);
      Assert.That(Masks(Let(_b, To(IrType.U8, Bin(IrBinaryOp.ShiftRightLogical, R(_i), I(23)))), Give(To(IrType.I32, R(_b)))), Is.EqualTo(1));
    });
  }

  private static readonly (IrType Type, string Java, Int128[] Ends)[] _wide = [
    (IrType.I32, "int", [int.MinValue, -1, 0, 1, 7, int.MaxValue]),
    (IrType.U32, "int", [0, 1, 7, int.MaxValue, 1u << 31, uint.MaxValue]),
    (IrType.I64, "long", [long.MinValue, -1, 0, 1, 7, long.MaxValue]),
    (IrType.U64, "long", [0, 1, 7, long.MaxValue, 1ul << 63, ulong.MaxValue])
  ];

  private static readonly IrBinaryOp[] _operators = [IrBinaryOp.Divide, IrBinaryOp.Remainder, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];

  private static string Literal(Int128 value, string java) => java == "int" ? $"{unchecked((int)value)}" : $"{unchecked((long)value)}L";

  /// <summary>What the operator gives in the numbers themselves, as the bits of a <c>long</c>.</summary>
  private static string Exact(IrBinaryOp op, IrType type, Int128 left, Int128 right) {
    if (op is not (IrBinaryOp.Divide or IrBinaryOp.Remainder))
      return op switch { IrBinaryOp.Less => left < right, IrBinaryOp.LessOrEqual => left <= right, IrBinaryOp.Greater => left > right, _ => left >= right } ? "1" : "0";

    // .NET throws for the minimum by -1, the remainder of it too.
    if (right == 0 || left / right > IrOperators.Maximum(type))
      return "trap";

    return $"{unchecked((long)(op == IrBinaryOp.Divide ? left / right : left % right))}";
  }

  /// <summary>Test design 2 and 3: every operator with every end of its type as a constant on each side, and with both sides halved.</summary>
  [TestCase("jvm/8"), TestCase("jvm/21"), Category("Slow")]
  public void Operators_AtTheEndsOfEachType_GiveWhatDotNetGives(string profile) {
    var (functions, calls, expected) = (new List<IrFunction>(), new List<string>(), new List<string>());
    foreach (var (type, java, ends) in _wide)
      foreach (var op in _operators) {
        var (a, b) = (L("a", type), L("b", type));
        string Add(IrLocal[] parameters, IrExpr left, IrExpr right) {
          var name = $"F{functions.Count}";
          var value = Bin(op, left, right);
          functions.Add(Function(name, IrType.I64, parameters, Give(value.Type == IrType.Bool ? new IrConditional(value, I64(1), I64(0)) : To(IrType.I64, value))));
          return $"Bounds.{name}";
        }

        void Call(string name, string arguments, Int128 left, Int128 right) {
          calls.Add($"{name}({arguments})");
          expected.Add(Exact(op, type, left, right));
        }

        var (both, halves) = (Add([a, b], R(a), R(b)), Add([a, b], Bin(IrBinaryOp.ShiftRightLogical, R(a), I(1)), Bin(IrBinaryOp.ShiftRightLogical, R(b), I(1))));
        var unsigned = (Int128)(type.IsLong ? ulong.MaxValue : uint.MaxValue);
        foreach (var end in ends) {
          var constant = new IrConst(type, unchecked((long)end));
          var (first, second) = (Add([a], constant, R(a)), Add([a], R(a), constant));
          foreach (var other in ends) {
            Call(first, Literal(other, java), end, other);
            Call(second, Literal(other, java), other, end);
            Call(both, $"{Literal(end, java)}, {Literal(other, java)}", end, other);
            Call(halves, $"{Literal(end, java)}, {Literal(other, java)}", (end & unsigned) >> 1, (other & unsigned) >> 1);
          }
        }
      }

    Assert.That(Printed(new IrModule("Bounds", functions), profile, calls), Is.EqualTo(expected));
  }

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  /// <summary>Test design 6: every conversion of a value that is as large as its type, and of one known to be a byte or half of its type.</summary>
  [Test, Category("Slow")]
  public void Conversions_OfEveryPairOfTypes_GiveWhatDotNetGives() {
    var (functions, calls, expected) = (new List<IrFunction>(), new List<string>(), new List<string>());
    long[] values = [0, 1, 127, 128, 255, 256, 32_767, 32_768, 65_535, 65_536, int.MaxValue, 1L << 31, uint.MaxValue, 1L << 32, long.MaxValue, long.MinValue, -1, -129];
    foreach (var from in _integers)
      foreach (var to in new[] { IrType.F32, IrType.F64 }.Concat(_integers))
        for (var kind = 0; kind < 3; ++kind) {
          var name = $"C{functions.Count}";
          var shift = kind == 2 ? 65 - from.Bits : 0;
          var first = kind == 1 ? To(IrType.U8, R(_l)) : kind == 2 ? Bin(IrBinaryOp.ShiftRightLogical, R(_l), I(shift)) : (IrExpr)R(_l);
          var value = To(to, To(from, first));
          functions.Add(Function(name, to.IsFloat ? IrType.F64 : IrType.I64, [_l], Give(To(to.IsFloat ? IrType.F64 : IrType.I64, value))));
          foreach (var number in values) {
            var start = kind == 1 ? (byte)number : kind == 2 ? (long)((ulong)number >> shift) : number;
            var held = IrOperators.Number(from, from.Kind switch {
              IrTypeKind.I8 => (sbyte)start,
              IrTypeKind.U8 => (byte)start,
              IrTypeKind.I16 => (short)start,
              IrTypeKind.U16 => (ushort)start,
              IrTypeKind.I32 => (int)start,
              IrTypeKind.U32 => (uint)start,
              _ => start
            });
            calls.Add(to.IsFloat ? $"Double.doubleToLongBits(Bounds.{name}({number}L))" : $"Bounds.{name}({number}L)");
            expected.Add($"{to.Kind switch {
              IrTypeKind.F32 => BitConverter.DoubleToInt64Bits(held < 0 ? (float)(long)held : (float)(ulong)held),
              IrTypeKind.F64 => BitConverter.DoubleToInt64Bits(held < 0 ? (double)(long)held : (double)(ulong)held),
              IrTypeKind.I8 => (sbyte)held,
              IrTypeKind.U8 => (byte)held,
              IrTypeKind.I16 => (short)held,
              IrTypeKind.U16 => (ushort)held,
              IrTypeKind.I32 => (int)held,
              IrTypeKind.U32 => (uint)held,
              _ => (long)held
            }}");
          }
        }

    // -2^63 has no literal of its own in Java.
    Assert.That(Printed(new IrModule("Bounds", functions), "jvm/21", calls.Select(call => call.Replace("-9223372036854775808L", "Long.MIN_VALUE"))), Is.EqualTo(expected));
  }

  /// <summary>Test design 7: a trapping conversion gives the value that fits and throws for the one that does not.</summary>
  [Test, Category("Slow")]
  public void TrappingConversion_ThrowsOnlyForAValueOutside() {
    IrFunction Cut(string name, IrType to, long mask) => Function(name, IrType.I64, [_l], Give(To(IrType.I64, To(to, Bin(IrBinaryOp.And, R(_l), I64(mask)), IrConversion.Trap))));
    var module = new IrModule("Bounds", [Cut("A", IrType.U8, 255), Cut("B", IrType.U8, 511), Cut("C", IrType.I32, int.MaxValue), Cut("D", IrType.I32, uint.MaxValue), Cut("E", IrType.I8, 127)]);
    Assert.That(Printed(module, "jvm/21", ["Bounds.A(-1L)", "Bounds.B(255L)", "Bounds.B(256L)", "Bounds.C(-1L)", "Bounds.D(2147483647L)", "Bounds.D(2147483648L)", "Bounds.E(-1L)"]),
      Is.EqualTo(new[] { "255", "255", "trap", "2147483647", "2147483647", "trap", "127" }));
  }

  /// <summary>
  /// Test design 10: every operation that gives a byte or a 16-bit number leaves it within its type, straight and
  /// through a local, which is loaded without a mask.
  /// </summary>
  [Test, Category("Slow")]
  public void NarrowOperations_GiveAValueOfTheirType() {
    var functions = new List<IrFunction>();
    foreach (var type in new[] { IrType.U8, IrType.U16 }) {
      var (a, b, c, kept) = (L("a", type), L("b", type), L("c", type), L("kept", type));
      IrExpr[][] operands = [[R(a)], [R(a), R(b)], [R(a), R(b), R(c)], [R(a), I(1)], [R(a), I(2), I(5)], [R(a), R(b), I(1)], [To(IrType.U8, R(a)), To(IrType.U8, R(b)), I(1)], [To(IrType.U8, R(a)), To(IrType.U8, R(b))]];
      foreach (var op in Enum.GetValues<IrIntrinsicOp>())
        foreach (var arguments in operands) {
          if (!IrOperators.Accepts(op, type, [.. arguments.Select(argument => argument.Type)]))
            continue;

          var value = new IrIntrinsic(op, type, arguments);
          var function = Function($"N{functions.Count}", IrType.I32, [a, b, c], Let(kept, value), Give(Plus(Bin(IrBinaryOp.Multiply, To(IrType.I32, value), I(65_536)), To(IrType.I32, R(kept)))));
          var module = new IrModule("Bounds", [function]);
          if (IrVerifier.Verify(module).Count == 0 && JvmEmitter.Check(module, JvmProfile.Java21).Count == 0)
            functions.Add(function);
        }
    }

    Assert.That(functions, Has.Count.GreaterThanOrEqualTo(20));
    var all = new IrModule("Bounds", functions);
    (int A, int B, int C)[] values = [(0, 0, 0), (255, 255, 255), (128, 127, 1), (1, 254, 85), (200, 100, 170)];
    var (calls, expected) = (new List<string>(), new List<string>());
    foreach (var function in functions)
      foreach (var (a, b, c) in values) {
        var isByte = function.Parameters[0].Type == IrType.U8;
        int[] arguments = isByte ? [a, b, c] : [a * 257, b * 257, c * 257];
        calls.Add($"Bounds.{function.Name}({string.Join(", ", arguments.Select(value => $"({(isByte ? "byte" : "char")}) {value}"))})");
        expected.Add(Interpreted(all, function.Name, [.. arguments.Select(value => isByte ? (object)(byte)value : (ushort)value)]));
      }

    Assert.That(Printed(all, "jvm/21", calls), Is.EqualTo(expected), string.Join(", ", functions.Select(function => $"{function.Name} {((IrIntrinsic)((IrDeclare)function.Body.Statements[0]).Initializer!).Op}")));
  }

  /// <summary>Test design 9 and 10: a byte that comes from each place a loop, a step, a closure or a reference takes it from.</summary>
  [TestCase("jvm/8"), TestCase("jvm/21"), Category("Slow")]
  public void Bytes_FromEveryPlace_AreNeverNegative(string profile) {
    var sum = L("sum", IrType.I32);
    var list = L("list", IrType.List(IrType.U8));
    var map = L("map", IrType.Map(IrType.U8, IrType.U8, MapOrder.Insertion));
    var (write, at) = (L("write", IrType.Function(IrType.I32)), L("at", IrType.Pointer(IrType.I32)));
    var (key, value) = (L("key", IrType.U8), L("value", IrType.U8));
    IrExpr Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new IrCollection(op, type, arguments);
    IrStmt Mix(IrLocal local) => new IrAssign(sum, Plus(Bin(IrBinaryOp.Multiply, R(sum), I(3)), To(IrType.I32, R(local))));
    IrInvoke Here(IrType type, params IrStmt[] body) => new(type, IrLambda.Of([], type, [], Block(body)), []);
    var module = new IrModule("Bounds", [
      Function("List", IrType.I32, [_b], Let(sum, I(0)), Let(list, Op(IrCollectionOp.ListOf, list.Type, R(_b), C(IrType.U8, 128))),
        new IrForEachCollection(R(list), EnumerationMode.Live, value, null, Block(Mix(value))),
        new IrForEachCollection(R(list), EnumerationMode.Checked, key, null, Block(Mix(key))), Give(R(sum))),
      Function("Map", IrType.I32, [_b], Let(sum, I(0)), Let(map, Op(IrCollectionOp.MapNew, map.Type)), new IrExprStmt(Op(IrCollectionOp.MapPut, IrType.Void, R(map), R(_b), C(IrType.U8, 254))),
        new IrForEachCollection(R(map), EnumerationMode.Live, key, value, Block(Mix(key), Mix(value))), Give(R(sum))),
      Function("Sequence", IrType.I32, [_b], Let(sum, I(0)), Let(_bytes, new IrNewArray(_bytes.Type, I(2))), new IrStore(R(_bytes), I(1), R(_b)),
        new IrForEachSequence(value, new IrArraySequence(R(_bytes)), Block(Mix(value))), Give(R(sum))),
      Function("Step", IrType.I32, [_b], Let(sum, I(0)), Let(value, R(_b)), new IrExprStmt(new IrStep(R(value), true, false, false)), Mix(value),
        new IrExprStmt(new IrStep(R(value), false, true, false)), Mix(value), Give(R(sum))),
      Function("Bound", IrType.I32, [_b], Let(value, C(IrType.U8, 1)), Let(sum, To(IrType.I32, new IrBind(value, new IrArrayLoad(new IrNewArray(_bytes.Type, I(1)), I(0))))), new IrAssign(value, R(_b)), Mix(value), Give(R(sum))),
      Function("Closure", IrType.I32, [_b], Let(_v, I(5)), Let(write, new IrLambda(IrType.Function(IrType.I32), [_v, _b], [], [], Block(new IrAssign(_v, I(int.MinValue)), Give(To(IrType.I32, R(_b)))))),
        Let(sum, new IrInvoke(IrType.I32, R(write), [])), Give(Plus(R(sum), Bin(IrBinaryOp.Remainder, R(_v), I(-3))))),
      Function("InPlace", IrType.I32, [_b], Let(_v, I(5)), Let(sum, Here(IrType.I32, new IrAssign(_v, Bin(IrBinaryOp.Subtract, I(0), To(IrType.I32, R(_b)))), Give(I(1)))),
        Give(new IrConditional(Bin(IrBinaryOp.Less, To(IrType.U32, R(_v)), U32(10)), I(1), Plus(R(_v), R(sum))))),
      Function("Reference", IrType.I32, [_b], Let(_v, I(5)), Let(at, new IrIntrinsic(IrIntrinsicOp.AddressOf, at.Type, [R(_v)])),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [R(at), I(-5)])),
        Give(new IrConditional(Bin(IrBinaryOp.Less, To(IrType.U32, R(_v)), U32(10)), I(1), I(2))))
    ]);

    int[] values = [0, 1, 127, 128, 255];
    Assert.That(Printed(module, profile, module.Functions.SelectMany(function => values.Select(number => $"Bounds.{function.Name}((byte) {number})"))),
      Is.EqualTo(module.Functions.SelectMany(function => values.Select(number => Interpreted(module, function.Name, (byte)number)))));
  }

  /// <summary>Random programs: locals of six types written in a loop, and expressions over them with every operator that has a rule.</summary>
  private sealed class RandomProgram(int seed) {

    private static readonly IrType[] _all = [IrType.U8, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

    private static readonly IrBinaryOp[] _ops = [
      IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor, IrBinaryOp.Divide, IrBinaryOp.Remainder, IrBinaryOp.Remainder,
      IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical, IrBinaryOp.ShiftRightLogical
    ];

    private readonly Random _random = new(seed);
    private readonly IrLocal[] _locals = [.. Enumerable.Range(0, 12).Select(index => L($"v{index}", _all[index % _all.Length]))];

    public IrFunction Make() {
      var (hash, turn) = (L("hash", IrType.I64), L("turn", IrType.I32));
      var written = Enumerable.Range(0, 8).Select(_ => this._locals[this._random.Next(this._locals.Length)]).Select(local => (IrStmt)new IrAssign(local, this.Value(local.Type, 3)));
      IrStmt[] body = [
        Let(hash, I64(17)), .. this._locals.Select(local => Let(local, this.First(local.Type))), Let(turn, I(0)),
        new IrFor(Bin(IrBinaryOp.Less, R(turn), I(3)),
          Block([.. written, .. this._locals.Select(local => new IrAssign(hash, Plus(Bin(IrBinaryOp.Multiply, R(hash), I64(31)), To(IrType.I64, R(local)))))]),
          Block(new IrAssign(turn, Plus(R(turn), I(1))))),
        Give(R(hash))
      ];
      return Function($"P{seed}", IrType.I64, [_i, _l], body);
    }

    private IrConst Constant(IrType type) {
      var (minimum, maximum) = (IrOperators.Minimum(type), IrOperators.Maximum(type));
      Int128[] ends = [0, 1, 2, 3, 15, 127, 255, maximum, maximum >> 1, (maximum >> 1) + 1, minimum, type.IsSigned ? -1 : 26];
      return new(type, unchecked((long)ends[this._random.Next(ends.Length)]));
    }

    private IrExpr First(IrType type) => this._random.Next(3) == 0 ? To(type, R(this._random.Next(2) == 0 ? _i : _l)) : this.Constant(type);

    private IrExpr Value(IrType type, int depth) {
      switch (depth == 0 ? this._random.Next(2) : this._random.Next(type.IsWideInteger ? 9 : 4)) {
        case 0:
          return this.Constant(type);
        case 1:
          return R(this._locals.Where(local => local.Type == type).ElementAt(this._random.Next(2)));
        case 2: {
          var condition = this.Value(_all[this._random.Next(2, _all.Length)], depth - 1);
          return new IrConditional(Bin(_operators[this._random.Next(2, _operators.Length)], condition, this.Value(condition.Type, depth - 1)), this.Value(type, depth - 1), this.Value(type, depth - 1));
        }
        case 3 or 4:
          return To(type, this.Value(_all[this._random.Next(_all.Length)], depth - 1));
        default: {
          var op = _ops[this._random.Next(_ops.Length)];
          var isShift = op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical;
          return Bin(op, this.Value(type, depth - 1), !isShift ? this.Value(type, depth - 1) : this._random.Next(3) > 0 ? I(this._random.Next(70)) : this.Value(IrType.I32, depth - 1));
        }
      }
    }

  }

  /// <summary>Random counters: loops and branches, one in another, whose conditions, steps and bodies read and write the same few locals.</summary>
  private sealed class RandomCounters(int seed) {

    private static readonly IrType[] _all = [IrType.I32, IrType.U32, IrType.I64, IrType.U8, IrType.I32, IrType.U64];

    private readonly IrLocal _broken = L("broken", IrType.I64);
    private Random _random = new(seed);
    private JvmValueBounds? _claimed;
    private IrLocal? _counter;
    private readonly IrLocal[] _locals = [.. Enumerable.Range(0, 4).Select(index => L($"c{index}", _all[(index + seed) % _all.Length]))];
    private readonly IrLocal _hash = L("hash", IrType.I64);
    private readonly IrLocal _fuel = L("fuel", IrType.I32);

    public IrFunction Make() {
      IrStmt[] body = [
        Let(this._hash, I64(17)), Let(this._fuel, I(40)),
        .. this._locals.Select(local => Let(local, this._random.Next(6) switch { 0 => To(local.Type, R(_i)), 1 or 2 => this.Limit(local.Type), _ => new IrConst(local.Type, this._random.Next(3)) })),
        .. this.Statements(2), Give(R(this._hash))
      ];
      return Function($"P{seed}", IrType.I64, [_i, _l], body);
    }

    /// <summary>How many locals that could be negative have a bound.</summary>
    public int Claims { get; private set; }

    /// <summary>The same program, which counts how often a local is outside of the bound the backend takes it to have.</summary>
    public IrFunction Checked() {
      this._claimed = new(this.Make().Body, _ => true);
      this.Claims = this._locals.Count(local => local.Type.IsSigned && this._claimed.Of(R(local)) is not null);
      (this._random, this._counter) = (new(seed), null);
      var made = this.Make().Body.Statements;
      return Function($"P{seed}", IrType.I64, [_i, _l], [Let(this._broken, I64(0)), .. made.SkipLast(1), Give(R(this._broken))]);
    }

    private IEnumerable<IrStmt> Checks() => this._locals
      .Where(local => this._claimed?.Of(R(local)) is not null)
      .Select(local => {
        var bound = this._claimed!.Of(R(local))!.Value;
        // Read as an unsigned number, a negative one is above every bound of a signed type.
        return new IrIf(Bin(IrBinaryOp.Greater, To(IrType.U64, R(local)), U64(bound)), Block(new IrAssign(this._broken, Plus(R(this._broken), I64(1)))), null);
      });

    private IrLocal Any() => this._locals[this._random.Next(this._locals.Length)];

    private IrConst Limit(IrType type) {
      Int128[] ends = [125, 126, 127, 128, IrOperators.Maximum(type), IrOperators.Maximum(type) - 1];
      return new(type, unchecked((long)ends[this._random.Next(ends.Length)]));
    }

    private IrExpr Condition() {
      var local = this._counter = this.Any();
      var limit = this._random.Next(3) switch { 0 => To(local.Type, R(this.Any())), 1 => To(local.Type, R(_l)), _ => (IrExpr)this.Limit(local.Type) };
      IrExpr counter = R(local);
      if (!local.Type.IsWideInteger)
        (counter, limit) = (To(IrType.I32, counter), To(IrType.I32, limit));

      var comparison = this._random.Next(4) switch {
        0 => Bin(IrBinaryOp.LessOrEqual, counter, limit),
        1 => Bin(IrBinaryOp.Greater, limit, counter),
        2 => Bin(IrBinaryOp.GreaterOrEqual, limit, counter),
        _ => Bin(IrBinaryOp.Less, counter, limit)
      };
      return this._random.Next(4) == 0 ? Bin(IrBinaryOp.LogicalAnd, comparison, this.Condition()) : comparison;
    }

    /// <summary>A write, mostly of the local compared last: one no condition limits leaves nothing known of a local.</summary>
    private IrStmt Write() {
      var local = this._counter is { } counter && this._random.Next(8) > 0 ? counter : this.Any();
      return this._random.Next(6) switch {
        0 when local.Type.IsWideInteger => new IrExprStmt(new IrStep(R(local), this._random.Next(3) > 0, true, false)),
        1 => new IrAssign(local, Computed(IrBinaryOp.Multiply, local.Type, this.Any(), 3)),
        _ => new IrAssign(local, Computed(this._random.Next(6) == 0 ? IrBinaryOp.Subtract : IrBinaryOp.Add, local.Type, local, this._random.Next(1, 3)))
      };
    }

    /// <summary>A narrow integer is computed as an <c>i32</c> and cut.</summary>
    private static IrExpr Computed(IrBinaryOp op, IrType type, IrLocal local, int constant) {
      var wide = type.IsWideInteger ? type : IrType.I32;
      var value = Bin(op, local.Type == wide ? R(local) : To(wide, R(local)), new IrConst(wide, constant));
      return wide == type ? value : To(type, value);
    }

    /// <summary>What tells a wrong bound: the sign, the high bits and an unsigned comparison of a local.</summary>
    private IrStmt Mix(IrLocal local) => new IrAssign(this._hash, Plus(Bin(IrBinaryOp.Multiply, R(this._hash), I64(31)),
      new IrConditional(Bin(IrBinaryOp.Less, To(IrType.U32, R(local)), U32(1u << 31)), To(IrType.I64, Bin(IrBinaryOp.Remainder, To(IrType.U64, R(local)), U64(1_000_003))), To(IrType.I64, R(local)))));

    private IrStmt[] Statements(int depth) => [.. Enumerable.Range(0, this._random.Next(1, 3)).SelectMany(_ => this.Next(depth).Concat(this.Checks())), this.Mix(this.Any())];

    private IEnumerable<IrStmt> Next(int depth) {
      // Every pass takes from the fuel, so that every program ends.
      IrStmt burn = new IrAssign(this._fuel, Bin(IrBinaryOp.Subtract, R(this._fuel), I(1)));
      IrExpr lit(IrExpr condition) => Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(this._fuel), I(0)), condition);
      return depth == 0 ? [this.Write()] : this._random.Next(5) switch {
        0 => [new IrFor(lit(this.Condition()), Block([burn, .. this.Statements(depth - 1)]), Block(this.Write()))],
        1 => [new IrWhile(lit(this.Condition()), Block([burn, .. this.Statements(depth - 1), this.Write()]))],
        2 => [new IrIf(this.Condition(), Block(this.Statements(depth - 1)), this._random.Next(2) == 0 ? Block(this.Write()) : null)],
        3 => [new IrFor(lit(this.Condition()), Block(burn, new IrIf(this.Condition(), Block(new IrContinue()), null), this.Write()), Block(this.Write(), this.Write()))],
        _ => [this.Write()]
      };
    }

  }

  /// <summary>Test design of #3687: no local of the counters is ever outside of its bound; the interpreter, which knows no bounds, looks.</summary>
  [Test, Category("Slow")]
  public void RandomCounters_StayWithinTheirBounds() {
    (int I, long L)[] arguments = [(0, 3), (-1, -1), (int.MaxValue - 1, long.MaxValue), (100, 1L << 31)];
    var claims = 0;
    Assert.Multiple(() => {
      for (var seed = 0; seed < 1500; ++seed) {
        var program = new RandomCounters(seed);
        var module = new IrModule("Bounds", [program.Checked()]);
        claims += program.Claims;
        Assert.That(IrVerifier.Verify(module), Is.Empty);
        foreach (var (i, l) in arguments)
          Assert.That(Interpreted(module, $"P{seed}", i, l), Is.EqualTo("0"), $"program {seed} of {i} and {l}");
      }
    });
    Assert.That(claims, Is.GreaterThan(1000));
  }

  /// <summary>Test design of #3687: what the counters give is what the interpreter gives.</summary>
  [TestCase("jvm/8"), TestCase("jvm/21"), Category("Slow")]
  public void RandomCounters_GiveWhatTheInterpreterGives(string profile) {
    var module = new IrModule("Bounds", [.. Enumerable.Range(0, 300).Select(seed => new RandomCounters(seed).Make())]);
    (int I, long L)[] arguments = [(0, 3), (-1, -1), (int.MaxValue - 1, long.MaxValue), (100, 1L << 31)];
    var expected = module.Functions.SelectMany(function => arguments.Select(pair => Interpreted(module, function.Name, pair.I, pair.L))).ToList();
    Assert.That(expected.Distinct().Count(), Is.GreaterThan(300));
    Assert.That(Printed(module, profile, module.Functions.SelectMany(function => arguments.Select(pair => $"Bounds.{function.Name}({pair.I}, {pair.L}L)"))), Is.EqualTo(expected));
  }

  /// <summary>Test design 11: what the programs give, or that they stop at a division, is what the interpreter gives.</summary>
  [TestCase("jvm/8"), TestCase("jvm/21"), Category("Slow")]
  public void RandomPrograms_GiveWhatTheInterpreterGives(string profile) {
    var module = new IrModule("Bounds", [.. Enumerable.Range(0, 200).Select(seed => new RandomProgram(seed).Make())]);
    (int I, long L)[] arguments = [(0, 0), (-1, -1), (int.MaxValue, long.MaxValue), (200, 1L << 31), (int.MinValue + 1, 0x1234_5678_9ABC_DEF0)];
    var expected = module.Functions.SelectMany(function => arguments.Select(pair => Interpreted(module, function.Name, pair.I, pair.L))).ToList();
    Assert.That(expected.Count(value => value != "trap"), Is.GreaterThan(500));
    Assert.That(Printed(module, profile, module.Functions.SelectMany(function => arguments.Select(pair => $"Bounds.{function.Name}({pair.I}, {pair.L}L)"))), Is.EqualTo(expected));
  }

}
