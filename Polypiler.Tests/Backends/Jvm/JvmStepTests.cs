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
/// A variable steps in its own slot, an <c>i32</c> or <c>u32</c> with <c>iinc</c> (#3308). The oracles are the arithmetic
/// of .NET and the verifier of java.
/// </summary>
[TestFixture]
public sealed class JvmStepTests {

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static readonly IrLocal _p = L("p", IrType.I64);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.I32);

  /// <summary>The limits of every type, the numbers next to them and next to zero.</summary>
  private static readonly long[] _values = [
    0, 1, -1, 2, sbyte.MinValue, sbyte.MaxValue, byte.MaxValue, short.MinValue, short.MaxValue, ushort.MaxValue, int.MinValue, int.MaxValue, uint.MaxValue, long.MinValue, long.MaxValue
  ];

  /// <summary>How a step is written and whether its value is read.</summary>
  private static readonly (bool Increment, bool Postfix, bool IsRead)[] _forms = [.. new[] { true, false }.SelectMany(increment => new[] { (increment, true, true), (increment, false, true), (increment, true, false), (increment, false, false) })];

  private static IrConvert To(IrType type, IrExpr value) => new(type, value, IrConversion.Wrap);

  private static long Wrap(IrType type, long value) => unchecked(type.Kind switch {
    IrTypeKind.I8 => (sbyte)value,
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I16 => (short)value,
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.I32 => (int)value,
    IrTypeKind.U32 => (uint)value,
    _ => value
  });

  /// <summary>Whether a step of a value leaves its type.</summary>
  private static bool Overflows(IrType type, long value, bool increment)
    => type == IrType.U64 ? value == (increment ? -1 : 0)
      : type == IrType.I64 ? value == (increment ? long.MaxValue : long.MinValue)
      : Wrap(type, value + (increment ? 1 : -1)) != value + (increment ? 1 : -1);

  private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

  /// <summary>The instructions of each function, whose name is one of the list.</summary>
  private static string[][] Code(params IrFunction[] functions) {
    var listed = JvmMethodLengths.Instructions(new("Steps", functions));
    return [.. functions.Select(function => listed.Single(method => method.Key.StartsWith(function.Name + "(", StringComparison.Ordinal)).Value)];
  }

  /// <summary>Whether a method has an <c>iinc</c>, which javap lists as <c>iinc_w</c> in its long form.</summary>
  private static bool Steps(string[] code) => code.Any(instruction => instruction.StartsWith("iinc", StringComparison.Ordinal));

  /// <summary>Runs every function of a module on every value, <c>F0</c> first, and gives what they return.</summary>
  private static string[] Run(IrModule module, JvmProfile profile, string type, IEnumerable<string> values) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) throws Exception {
          {{type}}[] values = { {{string.Join(", ", values)}} };
          StringBuilder lines = new StringBuilder();
          for (int f = 0; f < {{module.Functions.Count}}; f++) {
            java.lang.reflect.Method method = Steps.class.getMethod("F" + f, {{type}}.class);
            for ({{type}} value : values) lines.append(method.invoke(null, value)).append('\n');
          }
          System.out.print(lines);
        }
      }
      """).Split('\n');
  }

  private static string[] RunOnLongs(IEnumerable<IrStmt[]> bodies, JvmProfile? profile = null)
    => Run(new("Steps", [.. bodies.Select((body, index) => Function("F" + index, IrType.I64, [_p], body))]), profile ?? JvmProfile.Default, "long", _values.Select(value => Text(value) + "L"));

  /// <summary>Test design 1: a loop that counts has one instruction per step.</summary>
  [Test]
  public void ACounter_IsOneInstruction() {
    var bytes = L("bytes", IrType.Array(IrType.U8));
    var count = Function("Count", IrType.I32, [bytes],
      new IrDeclare(_y, I(0)),
      new IrDeclare(_x, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_x), new IrArrayLength(R(bytes))), Block(
        new IrIf(Bin(IrBinaryOp.NotEqual, To(IrType.I32, new IrArrayLoad(R(bytes), R(_x))), I(0)), Block(new IrExprStmt(new IrStep(R(_y), true, true, false))), null)),
        Block(new IrExprStmt(new IrStep(R(_x), true, true, false)))),
      new IrReturn(R(_y)));
    var code = Code(count)[0];
    Assert.That(code.Count(instruction => instruction == "iinc"), Is.EqualTo(2));
    Assert.That(code, Has.No.Member("iadd"));
    Assert.That(RunHarness(JvmEmitter.Emit(new("Steps", [count])), """
      public class Harness {
        public static void main(String[] args) { System.out.println(Steps.Count(new byte[] { 1, 0, 2, -3 })); }
      }
      """), Is.EqualTo("3"));
  }

  /// <summary>Test design 2: the value of a step is loaded before it or behind it, or not at all.</summary>
  [TestCase(true, true, "iload_0 iinc ireturn")]
  [TestCase(false, true, "iinc iload_0 ireturn")]
  [TestCase(true, false, "iinc iload_0 ireturn")]
  [TestCase(false, false, "iinc iload_0 ireturn")]
  public void AStep_NeedsNoFurtherVariable(bool postfix, bool isRead, string expected) {
    var step = new IrStep(R(_x), true, postfix, false);
    var code = Code(isRead ? Function("F", IrType.I32, [_x], new IrReturn(step)) : Function("F", IrType.I32, [_x], new IrExprStmt(step), new IrReturn(R(_x))))[0];
    Assert.That(string.Join(' ', code), Is.EqualTo(expected));
  }

  /// <summary>Test design 2: value and variable of every step of every integer type, at the limits.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryIntegerStep_IsThatOfDotNet(string profile) {
    var cases = _integers.SelectMany(type => _forms.SelectMany(form => new[] { (Type: type, Form: form, Gives: "value"), (Type: type, Form: form, Gives: "variable") })).Where(one => one.Form.IsRead || one.Gives == "variable").ToList();
    var printed = RunOnLongs(cases.Select(one => {
      var x = L("x", one.Type);
      var r = L("r", one.Type);
      var step = new IrStep(R(x), one.Form.Increment, one.Form.Postfix, false);
      return new IrStmt[] {
        new IrDeclare(x, To(one.Type, R(_p))),
        one.Form.IsRead ? new IrDeclare(r, step) : new IrExprStmt(step),
        new IrReturn(To(IrType.I64, R(one.Gives == "value" ? r : x)))
      };
    }), JvmProfile.Parse(profile));
    var expected = cases.SelectMany(one => _values.Select(value => {
      var before = Wrap(one.Type, value);
      var after = Wrap(one.Type, unchecked(before + (one.Form.Increment ? 1 : -1)));
      return Text(one.Gives == "value" && one.Form.Postfix ? before : after);
    }));
    Assert.That(printed, Is.EqualTo(expected));
  }

  /// <summary>Test design 2: the same of the floats.</summary>
  [Test]
  public void EveryFloatStep_IsThatOfDotNet() {
    double[] values = [0, -0.0, 0.5, -1, 16_777_216, 9_007_199_254_740_992, double.PositiveInfinity, double.NaN];
    var cases = new[] { IrType.F32, IrType.F64 }.SelectMany(type => _forms.SelectMany(form => new[] { true, false }.Select(givesValue => (Type: type, Form: form, GivesValue: givesValue)))).Where(one => one.Form.IsRead || !one.GivesValue).ToList();
    var module = new IrModule("Steps", [.. cases.Select((one, index) => {
      var x = L("x", one.Type);
      var r = L("r", one.Type);
      var step = new IrStep(R(x), one.Form.Increment, one.Form.Postfix, false);
      return Function("F" + index, IrType.F64, [_d],
        new IrDeclare(x, new IrConvert(one.Type, R(_d))),
        one.Form.IsRead ? new IrDeclare(r, step) : new IrExprStmt(step),
        new IrReturn(new IrConvert(IrType.F64, R(one.GivesValue ? r : x))));
    })]);
    var printed = Run(module, JvmProfile.Default, "double", values.Select(value => $"Double.longBitsToDouble({Text(BitConverter.DoubleToInt64Bits(value))}L)"));
    var expected = cases.SelectMany(one => values.Select(value => {
      var before = one.Type == IrType.F32 ? (float)value : value;
      var by = one.Form.Increment ? 1 : -1;
      var after = one.Type == IrType.F32 ? (float)before + by : before + by;
      return one.GivesValue && one.Form.Postfix ? before : after;
    }));
    Assert.That(printed.Select(text => double.Parse(text, CultureInfo.InvariantCulture)), Is.EqualTo(expected));
  }

  /// <summary>Test design 3 and 8: a constant is added by <c>iinc</c> where 16 bits hold it, whichever way it is written.</summary>
  [TestCase(-32_769, false)]
  [TestCase(-32_768, true)]
  [TestCase(-129, true)]
  [TestCase(-128, true)]
  [TestCase(0, true)]
  [TestCase(127, true)]
  [TestCase(128, true)]
  [TestCase(32_767, true)]
  [TestCase(32_768, false)]
  [TestCase(int.MinValue, false)]
  public void AnAddedConstant_IsAStep(int amount, bool fits) {
    foreach (var type in new[] { IrType.I32, IrType.U32 }) {
      var x = L("x", type);
      var constant = C(type, Wrap(type, amount));
      IrBinary[] sums = [Bin(IrBinaryOp.Add, R(x), constant), Bin(IrBinaryOp.Add, constant, R(x)), Bin(IrBinaryOp.Subtract, R(x), C(type, Wrap(type, unchecked(-amount))))];
      Assert.That(Code([.. sums.Select((sum, index) => Function("F" + index, type, [x], new IrAssign(x, sum), new IrReturn(R(x))))]).Select(Steps), Is.All.EqualTo(fits));
      Assert.That(RunOnLongs(sums.Select(sum => new IrStmt[] { new IrDeclare(x, To(type, R(_p))), new IrAssign(x, sum), new IrReturn(To(IrType.I64, R(x))) })),
        Is.EqualTo(sums.SelectMany(_ => _values.Select(value => Text(Wrap(type, value + amount))))));
    }
  }

  /// <summary>Test design 8: what is no sum of the variable itself and a constant, or has a check, is computed.</summary>
  [Test]
  public void AnotherAssignment_IsNoStep() {
    IrExpr[] others = [
      Bin(IrBinaryOp.Subtract, I(5), R(_x)), Bin(IrBinaryOp.Add, R(_y), I(5)), Bin(IrBinaryOp.Add, I(5), R(_y)), Bin(IrBinaryOp.Add, R(_x), R(_y)), Bin(IrBinaryOp.Subtract, R(_y), I(5)),
      Bin(IrBinaryOp.Multiply, R(_x), I(5)), Bin(IrBinaryOp.AddChecked, R(_x), I(5)), Bin(IrBinaryOp.SubtractChecked, R(_x), I(5)), R(_y)
    ];
    Assert.That(Code([.. others.Select((other, index) => Function("F" + index, IrType.I32, [_x, _y], new IrAssign(_x, other), new IrReturn(R(_x))))]).Select(Steps), Is.All.False);

    var wide = L("w", IrType.I64);
    Assert.That(Code(Function("F", IrType.I64, [wide], new IrAssign(wide, Bin(IrBinaryOp.Add, R(wide), I64(5))), new IrReturn(R(wide))))[0], Is.EqualTo(new[] { "lload_0", "ldc2_w", "ladd", "lstore_0", "lload_0", "lreturn" }));
  }

  /// <summary>Test design 4: a slot behind the first 256 and an amount of more than 8 bits need the long form.</summary>
  [Test]
  public void TheLongForm_ReachesEverySlotAndAmount() {
    IrLocal[] locals = [.. Enumerable.Range(0, 260).Select(index => L("v" + index, IrType.I32))];
    var before = locals.Select((local, index) => (IrStmt)new IrDeclare(local, I(index)));
    // Two slots hold the parameter: these variables are in the slots 2 to 261.
    var steps = locals.Select((local, index) => (IrStmt)new IrAssign(local, Bin(IrBinaryOp.Add, R(local), I(index % 2 == 0 ? 100 : -1000))));
    var sum = locals.Select((local, index) => (IrExpr)Bin(IrBinaryOp.Multiply, R(local), I(index + 1))).Aggregate((left, right) => Bin(IrBinaryOp.Add, left, right));
    var printed = RunOnLongs([[.. before, .. steps, new IrReturn(Bin(IrBinaryOp.Add, R(_p), To(IrType.I64, sum)))]]);
    var expected = Enumerable.Range(0, 260).Sum(index => (long)(index + (index % 2 == 0 ? 100 : -1000)) * (index + 1));
    Assert.That(printed, Is.EqualTo(_values.Select(value => Text(unchecked(value + expected)))));
  }

  /// <summary>Test design 5: a step that leaves its type traps before the variable is written.</summary>
  [Test]
  public void ATrap_LeavesTheVariable() {
    const long Mark = 0x5A5A_0000_0000;
    var cases = _integers.SelectMany(type => _forms.Select(form => (Type: type, Form: form))).ToList();
    var printed = RunOnLongs(cases.Select(one => {
      var x = L("x", one.Type);
      var r = L("r", one.Type);
      var step = new IrStep(R(x), one.Form.Increment, one.Form.Postfix, true);
      return new IrStmt[] {
        new IrDeclare(x, To(one.Type, R(_p))),
        new IrTry(Block(one.Form.IsRead ? new IrDeclare(r, step) : new IrExprStmt(step), new IrReturn(To(IrType.I64, R(one.Form.IsRead ? r : x)))),
          [new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(Bin(IrBinaryOp.Xor, To(IrType.I64, R(x)), I64(Mark)))))], null),
        new IrReturn(I64(0))
      };
    }));
    var expected = cases.SelectMany(one => _values.Select(value => {
      var before = Wrap(one.Type, value);
      return Text(Overflows(one.Type, before, one.Form.Increment) ? before ^ Mark
        : one.Form is { Postfix: true, IsRead: true } ? before
        : Wrap(one.Type, unchecked(before + (one.Form.Increment ? 1 : -1))));
    }));
    Assert.That(printed, Is.EqualTo(expected));
  }

  /// <summary>Test design 6: a variable that is no slot, a global and an element step where they are, read or not.</summary>
  [Test]
  public void AnotherPlace_IsStepped() {
    var global = new IrGlobal("total", IrType.I32, I(0));
    var a = L("a", IrType.Array(IrType.I32));
    var function = IrType.Function(IrType.I32);
    var pointer = IrType.Pointer(IrType.I32);
    IrExpr narrow = To(IrType.I32, R(_p));
    var bodies = _forms.SelectMany(form => {
      IrStmt[] Around(IrStmt[] before, IrExpr place) {
        var step = new IrStep(place, form.Increment, form.Postfix, false);
        // The value where it is read, and the place behind the step.
        return [new IrDeclare(_y, I(0)), .. before, form.IsRead ? new IrAssign(_y, step) : new IrExprStmt(step),
          new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, To(IrType.I64, R(_y)), I64(1L << 20)), To(IrType.I64, place)))];
      }

      return new[] {
        Around([new IrGlobalAssign(global, narrow)], new IrGlobalRef(global)),
        Around([new IrDeclare(a, new IrNewArray(IrType.Array(IrType.I32), I(3))), new IrStore(R(a), I(1), narrow)], new IrArrayLoad(R(a), I(1))),
        Around([new IrDeclare(_x, narrow), new IrDeclare(L("f", function), new IrLambda(function, [_x], [], [], Block(new IrReturn(R(_x)))))], R(_x)),
        Around([new IrDeclare(_x, narrow), new IrDeclare(L("at", pointer), new IrIntrinsic(IrIntrinsicOp.AddressOf, pointer, [R(_x)]))], R(_x))
      };
    }).ToList();
    var module = new IrModule("Steps", [.. bodies.Select((body, index) => Function("F" + index, IrType.I64, [_p], body))]) { Globals = [global] };
    var printed = Run(module, JvmProfile.Default, "long", _values.Select(value => Text(value) + "L"));
    var expected = _forms.SelectMany(form => Enumerable.Repeat(form, 4)).SelectMany(form => _values.Select(value => {
      var before = (int)Wrap(IrType.I32, value);
      var after = unchecked(before + (form.Increment ? 1 : -1));
      return Text((!form.IsRead ? 0 : form.Postfix ? before : after) * (1L << 20) + after);
    }));
    Assert.That(printed, Is.EqualTo(expected));
    Assert.That(JvmMethodLengths.Instructions(module).Values.Select(Steps), Is.All.False);
  }

  /// <summary>Test design 6: a closure steps the variable it shares, and a byte of an array is read as 0 to 255 before it is stepped.</summary>
  [Test]
  public void AClosureAndAByte_AreStepped() {
    var function = IrType.Function(IrType.I32);
    var next = L("next", function);
    var bytes = L("bytes", IrType.Array(IrType.U8));
    IrExpr First() => new IrArrayLoad(R(bytes), I(0));
    Assert.That(RunOnLongs([
      [
        new IrDeclare(_x, To(IrType.I32, R(_p))),
        new IrDeclare(next, new IrLambda(function, [_x], [], [], Block(new IrReturn(new IrStep(R(_x), true, true, false))))),
        new IrDeclare(_y, new IrInvoke(IrType.I32, R(next), [])),
        new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, To(IrType.I64, R(_y)), I64(1L << 20)), To(IrType.I64, R(_x))))
      ],
      [
        new IrDeclare(bytes, new IrNewArray(IrType.Array(IrType.U8), I(1))),
        new IrStore(R(bytes), I(0), To(IrType.U8, R(_p))),
        new IrDeclare(_y, To(IrType.I32, new IrStep(First(), true, true, false))),
        new IrReturn(To(IrType.I64, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_y), I(1000)), To(IrType.I32, First()))))
      ]
    ]), Is.EqualTo(_values.Select(value => Text(((int)Wrap(IrType.I32, value) * (1L << 20)) + unchecked((int)Wrap(IrType.I32, value) + 1)))
      .Concat(_values.Select(value => Text(((byte)value * 1000) + (byte)(value + 1))))));
  }

  /// <summary>Test design 7: a step reads its variable, which starts at zero where nothing wrote it.</summary>
  [Test]
  public void AStepBeforeTheFirstWrite_StartsAtZero()
    => Assert.That(RunOnLongs([[new IrDeclare(_x, null), new IrIf(Bin(IrBinaryOp.Greater, R(_p), I64(0)), Block(new IrAssign(_x, I(41))), null), new IrExprStmt(new IrStep(R(_x), true, true, false)), new IrReturn(To(IrType.I64, R(_x)))]]),
      Is.EqualTo(_values.Select(value => value > 0 ? "42" : "1")));

  /// <summary>A step inside an expression leaves what the expression has read already.</summary>
  [Test]
  public void AStepInsideAnExpression_LeavesWhatWasRead()
    => Assert.That(RunOnLongs([[
        new IrDeclare(_x, I(10)),
        // 10 * 100 + 10, then 12 * 100: the variable read, x++, ++x.
        new IrDeclare(_y, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_x), I(100)), new IrStep(R(_x), true, true, false)), Bin(IrBinaryOp.Multiply, new IrStep(R(_x), true, false, false), I(100)))),
        new IrReturn(To(IrType.I64, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_y), I(100)), R(_x))))
      ]]),
      Is.EqualTo(_values.Select(_ => "221012")));

  /// <summary>The element of an array, the global and the element of a view a step of a type has, with the statement that writes a value there first.</summary>
  private static (IrExpr Place, IrStmt[] Before)[] Places(IrType type, IrGlobal global) {
    var a = L("a", IrType.Array(type));
    var view = L("view", IrType.Span(type));
    return [
      (new IrArrayLoad(R(a), I(1)), [new IrDeclare(a, new IrNewArray(a.Type, I(3))), new IrStore(R(a), I(1), To(type, R(_p)))]),
      (new IrGlobalRef(global), [new IrGlobalAssign(global, To(type, R(_p)))]),
      (new IrArrayLoad(R(view), I(1)), [new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.StackAlloc, view.Type, [I(3)])), new IrStore(R(view), I(1), To(type, R(_p)))])
    ];
  }

  /// <summary>#3530, test design 1 and 2: an element and a global step on the operand stack, their array and index loaded once.</summary>
  [TestCase("i32", true, true, "aload_0 iconst_1 dup2 iaload dup_x2 iconst_1 iadd iastore ireturn", "getstatic dup iconst_1 iadd putstatic ireturn")]
  [TestCase("i32", false, true, "aload_0 iconst_1 dup2 iaload iconst_1 iadd dup_x2 iastore ireturn", "getstatic iconst_1 iadd dup putstatic ireturn")]
  [TestCase("i32", true, false, "aload_0 iconst_1 dup2 iaload iconst_1 iadd iastore return", "getstatic iconst_1 iadd putstatic return")]
  [TestCase("i64", true, true, "aload_0 iconst_1 dup2 laload dup2_x2 lconst_1 ladd lastore lreturn", "getstatic dup2 lconst_1 ladd putstatic lreturn")]
  [TestCase("i64", false, true, "aload_0 iconst_1 dup2 laload lconst_1 ladd dup2_x2 lastore lreturn", "getstatic lconst_1 ladd dup2 putstatic lreturn")]
  [TestCase("f64", false, false, "aload_0 iconst_1 dup2 daload dconst_1 dadd dastore return", "getstatic dconst_1 dadd putstatic return")]
  [TestCase("u8", true, true, "aload_0 iconst_1 dup2 baload sipush iand dup_x2 iconst_1 iadd sipush iand bastore ireturn", "getstatic sipush iand dup iconst_1 iadd sipush iand putstatic ireturn")]
  public void AnElementAndAGlobal_StepOnTheStack(string name, bool postfix, bool isRead, string element, string ofGlobal) {
    var type = name switch { "i32" => IrType.I32, "i64" => IrType.I64, "u8" => IrType.U8, _ => IrType.F64 };
    var a = L("a", IrType.Array(type));
    var global = new IrGlobal("total", type, new IrConst(type, 0));
    IrFunction Of(string function, IrExpr place) {
      var step = new IrStep(place, true, postfix, false);
      return isRead ? Function(function, type, [a], new IrReturn(step)) : Function(function, IrType.Void, [a], new IrExprStmt(step));
    }

    var listed = JvmMethodLengths.Instructions(new("Steps", [Of("Element", new IrArrayLoad(R(a), I(1))), Of("Global", new IrGlobalRef(global))]) { Globals = [global] });
    Assert.That(string.Join(' ', listed.Single(method => method.Key.StartsWith("Element(", StringComparison.Ordinal)).Value), Is.EqualTo(element));
    Assert.That(string.Join(' ', listed.Single(method => method.Key.StartsWith("Global(", StringComparison.Ordinal)).Value), Is.EqualTo(ofGlobal));
  }

  /// <summary>#3530, test design 2 to 4: value and place of every step of an element, a global and an element of a view (#3535), at the limits of every integer type, wrapping and trapping.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryStepOfAnotherPlace_IsThatOfDotNet(string profile) {
    const long Mark = 0x5A5A_0000_0000;
    var globals = _integers.ToDictionary(type => type, type => new IrGlobal("g" + type, type, new IrConst(type, 0)));
    var cases = _integers.SelectMany(type => _forms.SelectMany(form => new[] { true, false }.SelectMany(trap => new[] { 0, 1, 2 }.SelectMany(place => new[] { true, false }.Select(givesValue => (Type: type, Form: form, Trap: trap, Place: place, GivesValue: givesValue))))))
      .Where(one => one.Form.IsRead || !one.GivesValue).ToList();
    var module = new IrModule("Steps", [.. cases.Select((one, index) => {
      var (place, before) = Places(one.Type, globals[one.Type])[one.Place];
      var r = L("r", one.Type);
      var step = new IrStep(place, one.Form.Increment, one.Form.Postfix, one.Trap);
      return Function("F" + index, IrType.I64, [_p], [.. before,
        new IrTry(Block(one.Form.IsRead ? new IrDeclare(r, step) : new IrExprStmt(step), new IrReturn(To(IrType.I64, one.GivesValue ? R(r) : place))),
          [new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(Bin(IrBinaryOp.Xor, To(IrType.I64, place), I64(Mark)))))], null),
        new IrReturn(I64(0))]);
    })]) { Globals = [.. globals.Values] };
    var printed = Run(module, JvmProfile.Parse(profile), "long", _values.Select(value => Text(value) + "L"));
    var expected = cases.SelectMany(one => _values.Select(value => {
      var before = Wrap(one.Type, value);
      return Text(one.Trap && Overflows(one.Type, before, one.Form.Increment) ? before ^ Mark
        : one.GivesValue && one.Form.Postfix ? before
        : Wrap(one.Type, unchecked(before + (one.Form.Increment ? 1 : -1))));
    }));
    Assert.That(printed, Is.EqualTo(expected));
  }

  /// <summary>#3530, test design 2: the same of the floats.</summary>
  [Test]
  public void EveryFloatStepOfAnotherPlace_IsThatOfDotNet() {
    double[] values = [0, -0.0, 0.5, -1, 16_777_216, 9_007_199_254_740_992, double.PositiveInfinity, double.NaN];
    var cases = new[] { IrType.F32, IrType.F64 }.SelectMany(type => _forms.SelectMany(form => new[] { 0, 1, 2 }.SelectMany(place => new[] { true, false }.Select(givesValue => (Type: type, Form: form, Place: place, GivesValue: givesValue))))).Where(one => one.Form.IsRead || !one.GivesValue).ToList();
    var globals = new[] { IrType.F32, IrType.F64 }.ToDictionary(type => type, type => new IrGlobal("g" + type, type, new IrConst(type, 0)));
    var module = new IrModule("Steps", [.. cases.Select((one, index) => {
      var a = L("a", IrType.Array(one.Type));
      var r = L("r", one.Type);
      var first = new IrConvert(one.Type, R(_d));
      var view = L("view", IrType.Span(one.Type));
      IrExpr place = one.Place == 1 ? new IrGlobalRef(globals[one.Type]) : new IrArrayLoad(R(one.Place == 0 ? a : view), I(1));
      var step = new IrStep(place, one.Form.Increment, one.Form.Postfix, false);
      return Function("F" + index, IrType.F64, [_d],
        new IrDeclare(a, new IrNewArray(a.Type, I(3))),
        new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [R(a)])),
        one.Place == 1 ? new IrGlobalAssign(globals[one.Type], first) : new IrStore(R(a), I(1), first),
        one.Form.IsRead ? new IrDeclare(r, step) : new IrExprStmt(step),
        new IrReturn(new IrConvert(IrType.F64, one.GivesValue ? R(r) : place)));
    })]) { Globals = [.. globals.Values] };
    var printed = Run(module, JvmProfile.Default, "double", values.Select(value => $"Double.longBitsToDouble({Text(BitConverter.DoubleToInt64Bits(value))}L)"));
    var expected = cases.SelectMany(one => values.Select(value => {
      var before = one.Type == IrType.F32 ? (float)value : value;
      var by = one.Form.Increment ? 1 : -1;
      var after = one.Type == IrType.F32 ? (float)before + by : before + by;
      return one.GivesValue && one.Form.Postfix ? before : after;
    }));
    Assert.That(printed.Select(text => double.Parse(text, CultureInfo.InvariantCulture)), Is.EqualTo(expected));
  }

  /// <summary>#3535, test design 4: a step behind a view traps, although the array under it goes on.</summary>
  [Test]
  public void AnIndexBehindAView_Traps() {
    var a = L("a", IrType.Array(IrType.I32));
    var view = L("view", IrType.Span(IrType.I32));
    var module = new IrModule("Steps", [Function("F0", IrType.I32, [_x],
      new IrDeclare(a, new IrNewArray(a.Type, I(2))),
      new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [R(a), I(0), I(1)])),
      new IrTry(Block(new IrExprStmt(new IrStep(new IrArrayLoad(R(view), R(_x)), true, true, false))), [new IrCatch(IrExceptionClass.IndexOutOfRangeException, null, null, Block(new IrReturn(I(-1))))], null),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrArrayLoad(R(a), I(0)), I(10)), new IrArrayLoad(R(a), I(1)))))]);
    Assert.That(Run(module, JvmProfile.Default, "int", ["-1", "0", "1"]), Is.EqualTo(new[] { "-1", "10", "-1" }));
  }

  /// <summary>#3530, test design 5: a step outside the array traps and stores nothing; the ends of the array step.</summary>
  [Test]
  public void AnIndexOutsideTheArray_TrapsAndStoresNothing() {
    var a = L("a", IrType.Array(IrType.I32));
    IrExpr Element(int index) => new IrArrayLoad(R(a), I(index));
    var module = new IrModule("Steps", [Function("F0", IrType.I32, [_x],
      new IrDeclare(a, new IrNewArray(a.Type, I(2))),
      new IrDeclare(_y, I(0)),
      new IrTry(Block(new IrAssign(_y, new IrStep(new IrArrayLoad(R(a), R(_x)), true, false, false))), [new IrCatch(IrExceptionClass.IndexOutOfRangeException, null, null, Block(new IrAssign(_y, I(9))))], null),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_y), I(100)), Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Element(0), I(10)), Element(1)))))]);
    Assert.That(Run(module, JvmProfile.Default, "int", ["-1", "0", "1", "2"]), Is.EqualTo(new[] { "900", "110", "101", "900" }));
  }

  /// <summary>#3530, test design 5: an index that throws leaves the array, and nothing is written behind it.</summary>
  [Test]
  public void AnIndexThatThrows_StepsNothing() {
    var a = L("a", IrType.Array(IrType.I32));
    var thrown = new IrThrowExpression(IrType.I32, new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("x")]));
    var module = new IrModule("Steps", [Function("F0", IrType.I32, [_x],
      new IrDeclare(a, new IrNewArray(a.Type, I(1))),
      new IrStore(R(a), I(0), R(_x)),
      new IrTry(Block(new IrReturn(new IrStep(new IrArrayLoad(R(a), thrown), true, true, false))), [new IrCatch(IrExceptionClass.Exception, null, null, Block(new IrReturn(new IrArrayLoad(R(a), I(0)))))], null),
      new IrReturn(I(-1)))]);
    Assert.That(Run(module, JvmProfile.Default, "int", ["5"]), Is.EqualTo(new[] { "5" }));
    Assert.That(JvmMethodLengths.Instructions(module).Values.SelectMany(code => code), Has.No.Member("dup2"));
  }

  /// <summary>#3530, test design 6 and 7: the array and the index run once, the array first, and what the stack holds already stays there.</summary>
  [Test]
  public void AnArrayAndAnIndexWithEffects_RunOnce() {
    var trace = new IrGlobal("trace", IrType.I32, I(0));
    var a = L("a", IrType.Array(IrType.I32));
    IrStmt Traced(int digit) => new IrGlobalAssign(trace, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrGlobalRef(trace), I(10)), I(digit)));
    var step = new IrStep(new IrArrayLoad(new IrCall("Array", a.Type, [R(a)]), new IrCall("Index", IrType.I32, [])), true, true, false);
    var module = new IrModule("Steps", [
      Function("F0", IrType.I32, [_x],
        new IrGlobalAssign(trace, I(0)),
        new IrDeclare(a, new IrNewArray(a.Type, I(2))),
        new IrStore(R(a), I(1), R(_x)),
        // x + a[1]++ * a[1], then the trace behind it.
        new IrDeclare(_y, Bin(IrBinaryOp.Add, R(_x), Bin(IrBinaryOp.Multiply, step, new IrArrayLoad(R(a), I(1))))),
        new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_y), I(100)), new IrGlobalRef(trace)))),
      Function("Array", false, a.Type, [a], Traced(1), new IrReturn(R(a))),
      Function("Index", false, IrType.I32, [], Traced(2), new IrReturn(I(1)))
    ]) { Globals = [trace] };
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) { System.out.println(Steps.F0(5) + " " + Steps.F0(-1)); }
      }
      """), Is.EqualTo("3512 -88"));
  }

}
