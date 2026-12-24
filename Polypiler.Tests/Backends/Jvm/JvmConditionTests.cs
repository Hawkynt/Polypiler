using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The condition of a branch is the jump of its comparison (#3027). The oracles are the verifier of java and the value
/// the interpreter gives; the shape of the code is the one the Java Virtual Machine Specification names.
/// </summary>
[TestFixture]
public sealed class JvmConditionTests {

  private static readonly IrBinaryOp[] _comparisons = [IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];

  private static readonly IrLocal _side = L("side", IrType.I32);
  private static readonly IrLocal _turn = L("turn", IrType.I32);
  private static readonly IrLocal _kept = L("kept", IrType.Bool);

  private static IrUnary Not(IrExpr condition) => new(IrUnaryOp.LogicalNot, condition);

  private static IrStmt Add(IrLocal local, IrExpr value) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), value));

  /// <summary>
  /// A function that uses the condition in every place it can stand and adds up the sides taken, each a digit of its
  /// own; the last one is the condition kept as a boolean.
  /// </summary>
  private static IrFunction Everywhere(string name, IrLocal[] parameters, IrExpr condition) => Function(name, IrType.I32, parameters,
    new IrDeclare(_side, I(0)),
    new IrDeclare(_turn, I(0)),
    new IrIf(condition, Block(Add(_side, I(1))), Block(Add(_side, I(2)))),
    new IrIf(Not(condition), Block(Add(_side, I(10))), null),
    new IrWhile(condition, Block(Add(_side, I(100)), new IrBreak())),
    new IrDoWhile(Block(Add(_side, I(1000)), Add(_turn, I(1)), new IrIf(Bin(IrBinaryOp.Equal, R(_turn), I(2)), Block(new IrBreak()), null)), condition),
    new IrFor(condition, Block(Add(_side, I(10_000)), new IrBreak()), Block()),
    // The first operand waits on the stack while the condition jumps.
    Add(_side, new IrConditional(condition, I(100_000), new IrConditional(Not(condition), I(200_000), I(300_000)))),
    new IrDeclare(_kept, condition),
    new IrIf(R(_kept), Block(Add(_side, I(1_000_000))), null),
    new IrReturn(R(_side)));

  /// <summary>One type: its name in Java, the boundaries and how Java and the interpreter write each of them.</summary>
  private sealed record Operands(IrType Type, string Java, (string Text, object Value)[] Values, IrExpr Zero);

  private static Operands Of<T>(IrType type, string java, IrExpr zero, Func<T, string> text, params T[] values) where T : notnull
    => new(type, java, [.. values.Select(value => (text(value), (object)value))], zero);

  private static IEnumerable<Operands> Types() => [
    Of(IrType.I32, "int", I(0), v => $"{v}", int.MinValue, -1, 0, 1, int.MaxValue),
    Of(IrType.U32, "int", U32(0), v => $"{unchecked((int)v)}", 0u, 1u, 0x7FFFFFFFu, 0x80000000u, uint.MaxValue),
    Of(IrType.I64, "long", I64(0), v => $"{v}L", long.MinValue, -1L, 0L, 1L, long.MaxValue),
    Of(IrType.U64, "long", U64(0), v => $"{unchecked((long)v)}L", 0ul, 1ul, (ulong)long.MaxValue, 1ul << 63, ulong.MaxValue),
    Of(IrType.F32, "float", F32(0), v => $"Float.intBitsToFloat({BitConverter.SingleToInt32Bits(v)})", float.NaN, float.NegativeInfinity, -0f, 0f, 1f, float.PositiveInfinity),
    Of(IrType.F64, "double", F64(0), v => $"Double.longBitsToDouble({BitConverter.DoubleToInt64Bits(v)}L)", double.NaN, double.NegativeInfinity, -0d, 0d, 1d, double.PositiveInfinity),
    Of(IrType.Bool, "boolean", B(false), v => v ? "true" : "false", false, true),
    Of(IrType.BigInt, "java.math.BigInteger", new IrBigConst(0), v => $"new java.math.BigInteger(\"{v}\")", -BigInteger.Pow(2, 80), -1, 0, 1, BigInteger.Pow(2, 80))
  ];

  private static IEnumerable<TestCaseData> TypesAndProfiles()
    => from type in Types()
       from profile in type.Type == IrType.I32 || type.Type == IrType.F64 ? new[] { JvmProfile.Java8, JvmProfile.Java17, JvmProfile.Java21 } : [JvmProfile.Java21]
       select new TestCaseData(type.Type, profile).SetArgDisplayNames($"{type.Type.Representation}", profile.Name);

  /// <summary>Test design 2 to 5: every comparison of every type, against a variable and against the constant 0, in every place.</summary>
  [TestCaseSource(nameof(TypesAndProfiles)), Category("Slow")]
  public void Condition_Comparison_TakesTheSideOfTheInterpreter(IrType type, JvmProfile profile) {
    var operands = Types().Single(candidate => candidate.Type == type);
    var (a, b) = (L("a", type), L("b", type));
    var ops = type == IrType.Bool ? _comparisons[..2] : _comparisons;
    var module = new IrModule("Conditions", [.. ops.SelectMany(op => new[] {
      Everywhere($"{op}", [a, b], Bin(op, R(a), R(b))),
      Everywhere($"{op}Zero", [a], Bin(op, R(a), operands.Zero))
    })]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);

    var values = $"new {operands.Java}[] {{ {string.Join(", ", operands.Values.Select(value => value.Text))} }}";
    var printed = RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) {
          for ({{operands.Java}} a : {{values}}) {
            {{string.Concat(ops.Select(op => $"System.out.println(\"{op}Zero \" + Conditions.{op}Zero(a)); "))}}
            for ({{operands.Java}} b : {{values}}) {
              {{string.Concat(ops.Select(op => $"System.out.println(\"{op} \" + Conditions.{op}(a, b)); "))}}
            }
          }
        }
      }
      """);
    var expected = operands.Values.SelectMany(left => ops.Select(op => $"{op}Zero {IrInterpreter.Call(module, $"{op}Zero", [left.Value])}")
      .Concat(operands.Values.SelectMany(right => ops.Select(op => $"{op} {IrInterpreter.Call(module, $"{op}", [left.Value, right.Value])}"))));
    Assert.That(printed, Is.EqualTo(string.Join('\n', expected)));
  }

  /// <summary>Test design 7: and, or and not nested two deep; each operand adds its digit to a trace, so an operand run twice, out of order or not at all shows.</summary>
  [Test, Category("Slow")]
  public void Condition_NestedLogic_RunsTheSameOperandsInTheSameOrder() {
    var trace = new IrGlobal("trace", IrType.I32, I(0));
    var (digit, value) = (L("digit", IrType.I32), L("value", IrType.Bool));
    var note = Function("Note", IrType.Bool, [digit, value],
      new IrGlobalAssign(trace, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrGlobalRef(trace), I(10)), R(digit))),
      new IrReturn(R(value)));
    IrLocal[] inputs = [L("a", IrType.Bool), L("b", IrType.Bool), L("c", IrType.Bool), L("d", IrType.Bool)];
    IrExpr Leaf(int index) => new IrCall(note.Name, IrType.Bool, [I(index + 1), R(inputs[index])]);
    IrBinaryOp[] logic = [IrBinaryOp.LogicalAnd, IrBinaryOp.LogicalOr];
    var functions = (
      from outer in logic
      from left in logic
      from right in logic
      from negated in Enumerable.Range(0, 8)
      let first = Bin(left, Leaf(0), Leaf(1))
      let second = Bin(right, Leaf(2), Leaf(3))
      let whole = Bin(outer, (negated & 1) == 0 ? first : Not(first), (negated & 2) == 0 ? second : Not(second))
      let condition = (negated & 4) == 0 ? (IrExpr)whole : Not(whole)
      select Function($"{outer}{left}{right}{negated}", IrType.I32, inputs,
        new IrGlobalAssign(trace, I(0)),
        new IrDeclare(_turn, I(0)),
        new IrIf(condition, Block(new IrGlobalAssign(trace, Bin(IrBinaryOp.Add, new IrGlobalRef(trace), I(50_000)))), null),
        // At most two turns: the second jump back is the one not taken.
        new IrDoWhile(Block(Add(_turn, I(1))), Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_turn), I(2)), condition)),
        new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrGlobalRef(trace), I(10)), R(_turn))))).ToArray();
    var module = new IrModule("Conditions", [note, .. functions]) { Globals = [trace] };
    Assert.That(JvmEmitter.Check(module, JvmProfile.Default), Is.Empty);

    var printed = RunHarness(JvmEmitter.Emit(module, JvmProfile.Default), $$"""
      public class Harness {
        public static void main(String[] args) {
          for (int i = 0; i < 16; i++) {
            boolean a = (i & 1) != 0, b = (i & 2) != 0, c = (i & 4) != 0, d = (i & 8) != 0;
            {{string.Join("\n      ", functions.Select(function => $"System.out.println(\"{function.Name} \" + Conditions.{function.Name}(a, b, c, d));"))}}
          }
        }
      }
      """);
    var expected = from i in Enumerable.Range(0, 16)
                   from function in functions
                   select $"{function.Name} {IrInterpreter.Call(module, function.Name, [(i & 1) != 0, (i & 2) != 0, (i & 4) != 0, (i & 8) != 0])}";
    Assert.That(printed, Is.EqualTo(string.Join('\n', expected)));
  }

  /// <summary>Test design 6 and 8: null, an absent value and the identity of references, and the filter of a catch.</summary>
  [Test, Category("Slow")]
  public void Condition_ReferencesAndFilters_TakeTheSideOfTheInterpreter() {
    var none = L("none", IrType.Bool);
    var n = L("n", IrType.I32);
    var thrown = IrType.Object(IrExceptionClass.InvalidOperationException);
    var (first, second) = (L("first", thrown), L("second", thrown));
    var optional = L("optional", IrType.Optional(IrType.I32));
    IrExpr Made() => new IrNew(thrown, IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []);
    IrFunction OfReferences(string name, IrExpr condition) {
      var function = Everywhere(name, [none], condition);
      IrStmt[] start = [
        new IrDeclare(first, Made()),
        new IrDeclare(second, new IrConditional(R(none), new IrNull(thrown), R(first))),
        new IrDeclare(optional, new IrConditional(R(none), new IrNone(IrType.Optional(IrType.I32)), new IrSome(I(5))))
      ];
      return Function(name, IrType.I32, [none], [.. start, .. function.Body.Statements]);
    }

    var filtered = Function("Filtered", IrType.I32, [n],
      new IrTry(Block(new IrThrow(Made())), [
        new IrCatch(IrExceptionClass.InvalidOperationException, null, Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(n), I(0)), Bin(IrBinaryOp.Less, R(n), I(3))), Block(new IrReturn(I(1)))),
        new IrCatch(IrExceptionClass.InvalidOperationException, null, null, Block(new IrReturn(I(2))))
      ], null),
      new IrReturn(I(3)));
    var module = new IrModule("Conditions", [
      OfReferences("Null", new IrIsNull(R(second))),
      OfReferences("Absent", new IrIsNone(R(optional))),
      OfReferences("Same", new IrReferenceEquals(R(first), R(second))),
      filtered
    ]);
    Assert.That(JvmEmitter.Check(module, JvmProfile.Default), Is.Empty);

    string[] names = ["Null", "Absent", "Same"];
    var printed = RunHarness(JvmEmitter.Emit(module, JvmProfile.Default), $$"""
      public class Harness {
        public static void main(String[] args) {
          for (boolean none : new boolean[] { false, true }) {
            {{string.Concat(names.Select(name => $"System.out.println(Conditions.{name}(none)); "))}}
          }
          for (int n = 0; n < 5; n++) System.out.println(Conditions.Filtered(n));
        }
      }
      """);
    var expected = new[] { false, true }.SelectMany(isNone => names.Select(name => IrInterpreter.Call(module, name, [isNone])))
      .Concat(Enumerable.Range(0, 5).Select(value => IrInterpreter.Call(module, "Filtered", [value])));
    Assert.That(printed, Is.EqualTo(string.Join('\n', expected)));
  }

  /// <summary>
  /// The jumps are those of javac, so the frontend reads the emitted class back to the same values: the conditions in
  /// every place, and a loop that tests at its end and begins with a branch (#2992).
  /// </summary>
  [Test]
  public void Condition_ReadBackFromTheClass_TakesTheSameSide() {
    var (a, b) = (L("a", IrType.I32), L("b", IrType.I32));
    IrExpr Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);
    IrExpr Logic(IrBinaryOp op) => Bin(op, Less(R(a), R(b)), Not(Less(R(a), I(1))));
    var module = new IrModule("Conditions", [
      .. _comparisons.Select(op => Everywhere($"{op}", [a, b], Bin(op, R(a), R(b)))),
      Everywhere("And", [a, b], Logic(IrBinaryOp.LogicalAnd)),
      Everywhere("Or", [a, b], Logic(IrBinaryOp.LogicalOr)),
      Function("BranchFirst", IrType.I32, [a, b],
        new IrDeclare(_turn, I(3)),
        new IrDoWhile(Block(
            new IrIf(Less(R(b), R(a)), Block(Add(a, I(-3))), null),
            Add(_turn, I(-1))),
          Bin(IrBinaryOp.LogicalOr, Less(I(0), R(_turn)), Less(I(5), R(a)))),
        new IrReturn(R(a)))
    ]);
    var file = JvmEmitter.Emit(module, JvmProfile.Default, new() { PackageFormat = JvmPackageFormat.Class }).Single();
    var read = JvmFrontend.Import(file.Path, file.GetBytes(), new());
    Assert.That(read.Diagnostics, Is.Empty);
    Assert.Multiple(() => {
      foreach (var function in module.Functions)
        foreach (var left in new[] { -1, 0, 1, 2, 9 })
          foreach (var right in new[] { -1, 0, 1, 2 })
            Assert.That(IrInterpreter.Call(read.Module!, function.Name, [left, right]), Is.EqualTo(IrInterpreter.Call(module, function.Name, [left, right])), $"{function.Name}({left}, {right})");
    });
  }

  /// <summary>The code of a method, found by its length and its bytes.</summary>
  private static void AssertCode(IrFunction function, byte[] code) {
    var bytes = JvmEmitter.Emit(new("Conditions", [function]), null, new() { PackageFormat = JvmPackageFormat.Class }).Single().GetBytes();
    byte[] expected = [0, 0, 0, (byte)code.Length, .. code];
    Assert.That(bytes.AsSpan().IndexOf(expected), Is.Positive, Convert.ToHexString(bytes));
  }

  /// <summary>Test design 1: the loop of <c>hash/sha256.js</c>, as javac writes it but for the place of the test.</summary>
  [Test]
  public void Condition_OfACountingLoop_IsOneJump() {
    var i = L("i", IrType.I32);
    AssertCode(Function("Count", IrType.Void, [], new IrDeclare(i, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(i), I(16)), Block(), Block(Add(i, I(1))))),
      // iconst_0, istore_0, the value every local starts with; iconst_0, istore_0; iload_0, bipush 16, if_icmpge +10; iload_0, iconst_1, iadd, istore_0, goto -10; return.
      [0x03, 0x3B, 0x03, 0x3B, 0x1A, 0x10, 0x10, 0xA2, 0x00, 0x0A, 0x1A, 0x04, 0x60, 0x3B, 0xA7, 0xFF, 0xF6, 0xB1]);
  }

  /// <summary>Test design 5: the constant 0 is not loaded; <c>ifle</c> is the opposite of <c>&gt;</c>.</summary>
  [Test]
  public void Condition_AgainstZero_LoadsNoConstant() {
    var n = L("n", IrType.I32);
    AssertCode(Function("Positive", IrType.I32, [n], new IrIf(Bin(IrBinaryOp.Greater, R(n), I(0)), Block(new IrReturn(I(5))), null), new IrReturn(I(4))),
      // iload_0, ifle +5, iconst_5, ireturn, iconst_4, ireturn.
      [0x1A, 0x9E, 0x00, 0x05, 0x08, 0xAC, 0x07, 0xAC]);
  }

  /// <summary>Test design 9: a comparison that is returned stays a boolean.</summary>
  [Test]
  public void Condition_ThatIsReturned_StaysABoolean() {
    var n = L("n", IrType.I32);
    AssertCode(Function("Below", IrType.Bool, [n], new IrReturn(Bin(IrBinaryOp.Less, R(n), I(16)))),
      // iload_0, bipush 16, if_icmplt +7, iconst_0, goto +4, iconst_1, ireturn.
      [0x1A, 0x10, 0x10, 0xA1, 0x00, 0x07, 0x03, 0xA7, 0x00, 0x04, 0x04, 0xAC]);
  }

}
