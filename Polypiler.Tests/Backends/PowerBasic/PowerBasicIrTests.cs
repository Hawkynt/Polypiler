using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>The PowerBASIC backend on IR built by hand: the nodes no frontend of the tests produces, and every refusal of the writer.</summary>
[TestFixture]
public sealed class PowerBasicIrTests {

  private static IrConst I32(long value) => new(IrType.I32, value);

  private static IrConst Const(IrType type, long value) => new(type, value);

  private static IrConst F64(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrFunction Function(IrType returns, IReadOnlyList<IrLocal> parameters, params IrStmt[] body)
    => new("F", true, returns, parameters, [], new IrBlock(body));

  private static IrModule Module(params IrFunction[] functions) => new("M", functions);

  private static IrModule Returning(IrType returns, IReadOnlyList<IrLocal> parameters, IrExpr value) => Module(Function(returns, parameters, new IrReturn(value)));

  private static string Emitted(IrModule module) {
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module).Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)), Is.EqualTo(text));
    return text;
  }

  private static string Problems(IrModule module)
    => string.Join("\n", PowerBasicEmitter.Check(module, PowerBasicProfile.Default).Select(problem => problem.ToString()));

  private static IrType TypeOf(string name) => name switch {
    "i8" => IrType.I8,
    "u8" => IrType.U8,
    "i16" => IrType.I16,
    "u16" => IrType.U16,
    "i32" => IrType.I32,
    "u32" => IrType.U32,
    "f32" => IrType.F32,
    "f64" => IrType.F64,
    "bool" => IrType.Bool,
    _ => IrType.String
  };

  [TestCase("u32", IrBinaryOp.Remainder, "F??? = a MOD b")]
  [TestCase("u32", IrBinaryOp.AddChecked, "PlyChkU32???(a + b)")]
  [TestCase("u32", IrBinaryOp.Subtract, "F??? = a - b")]
  [TestCase("u32", IrBinaryOp.ShiftLeft, "SHIFT LEFT tmp, b AND 31")]
  [TestCase("u32", IrBinaryOp.ShiftRight, "SHIFT RIGHT tmp, b AND 31")]
  [TestCase("i32", IrBinaryOp.Xor, "F& = a XOR b")]
  [TestCase("i32", IrBinaryOp.SubtractChecked, "F& = PlyChk32&(a - b)")]
  [TestCase("u32", IrBinaryOp.MultiplyChecked, "F??? = PlyChkU32???(a * b)")]
  [TestCase("u32", IrBinaryOp.Or, "F??? = a OR b")]
  [TestCase("u32", IrBinaryOp.And, "F??? = a AND b")]
  [TestCase("u32", IrBinaryOp.GreaterOrEqual, "F% = a >= b")]
  [TestCase("i32", IrBinaryOp.Greater, "F% = a > b")]
  [TestCase("i32", IrBinaryOp.LessOrEqual, "F% = a <= b")]
  [TestCase("i32", IrBinaryOp.NotEqual, "F% = a <> b")]
  [TestCase("i32", IrBinaryOp.Add, "F& = a + b")]
  [TestCase("i32", IrBinaryOp.Remainder, "F& = PlyRem32&(a, b)")]
  [TestCase("f64", IrBinaryOp.Divide, "F# = PlyDivD#(a, b)")]
  [TestCase("f32", IrBinaryOp.Divide, "F! = a / b")]
  [TestCase("f32", IrBinaryOp.Subtract, "F! = a - b")]
  [TestCase("f64", IrBinaryOp.NotEqual, "F% = NOT PlyEqF%(a, b)")]
  [TestCase("bool", IrBinaryOp.Equal, "F% = a = b")]
  [TestCase("bool", IrBinaryOp.NotEqual, "F% = a <> b")]
  public void Binary_IsWrittenForEachTypeItTakes(string typeName, IrBinaryOp op, string expected) {
    var type = TypeOf(typeName);
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var binary = new IrBinary(op, Ref(a), op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight ? Ref(new IrLocal("b", IrType.I32)) : Ref(b));
    var parameters = op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight ? new[] { a, new IrLocal("b", IrType.I32) } : new[] { a, b };
    var shift = binary with { Right = Ref(parameters[1]) };
    Assert.That(Emitted(Returning(binary.Type, parameters, shift)), Does.Contain(expected));
  }

  [Test]
  public void Binary_WhatPowerBasicHasNoOperatorOf_IsRefused() {
    var (s, n) = (new IrLocal("s", IrType.I64), new IrLocal("n", IrType.I32));
    Assert.That(Problems(Returning(IrType.I64, [s, n], new IrBinary(IrBinaryOp.ShiftLeft, Ref(s), Ref(n)))), Does.Contain("PLY1251: 'ShiftLeft of i64' cannot be expressed"));
  }

  [TestCase(-1, "PlyDiv32&(a, -1)")]
  [TestCase(3, "a \\ 3")]
  public void Divide_ByTheLiteralMinusOne_GoesThroughTheHelper(long divisor, string expected) {
    var a = new IrLocal("a", IrType.I32);
    Assert.That(Emitted(Returning(IrType.I32, [a], new IrBinary(IrBinaryOp.Divide, Ref(a), I32(divisor)))), Does.Contain(expected));
  }

  [TestCase("u32", IrUnaryOp.BitNot, "F??? = NOT a")]
  [TestCase("f64", IrUnaryOp.Negate, "F# = -a")]
  [TestCase("bool", IrUnaryOp.LogicalNot, "F% = NOT a")]
  public void Unary_IsWrittenForEachTypeItTakes(string typeName, IrUnaryOp op, string expected) {
    var a = new IrLocal("a", TypeOf(typeName));
    Assert.That(Emitted(Returning(a.Type, [a], new IrUnary(op, Ref(a)))), Does.Contain(expected));
  }

  [Test]
  public void Unary_FoldsTheNegationOfAFloatLiteral_AndRefusesWhatItHasNoFormOf() {
    Assert.That(Emitted(Returning(IrType.F64, [], new IrUnary(IrUnaryOp.Negate, F64(2.5)))), Does.Contain("F# = -2.5#"));
    var s = new IrLocal("s", IrType.I64);
    Assert.That(Problems(Returning(IrType.I64, [s], new IrUnary(IrUnaryOp.Negate, Ref(s)))), Does.Contain("PLY1251: 'Negate of i64' cannot be expressed"));
  }

  [TestCase("f64", "f32", IrConversion.Wrap, "tmp = a")]
  [TestCase("f32", "f64", IrConversion.Wrap, "F# = a")]
  [TestCase("i32", "f32", IrConversion.Wrap, "tmp = a")]
  [TestCase("f32", "u8", IrConversion.Saturate, "PlySat#(a, 0#, 255#)")]
  [TestCase("f64", "u32", IrConversion.Trap, "PlyChkF#(a, 0#, 4294967295#)")]
  [TestCase("i32", "u32", IrConversion.Wrap, "F??? = PlyWrapU32???(a)")]
  [TestCase("i32", "u32", IrConversion.Trap, "F??? = PlyChkU32???(a)")]
  [TestCase("u32", "i16", IrConversion.Trap, "F% = PlyChk16%(a)")]
  [TestCase("i8", "u8", IrConversion.Trap, "F? = PlyChkU8?(a)")]
  [TestCase("u8", "u32", IrConversion.Wrap, "tmp = a")]
  [TestCase("u8", "i16", IrConversion.Wrap, "F% = a")]
  [TestCase("i16", "i32", IrConversion.Wrap, "F& = CLNG(a)")]
  [TestCase("u16", "u16", IrConversion.Wrap, "F?? = a")]
  public void Convert_WrapsTrapsOrKeepsTheValue(string fromName, string toName, IrConversion contract, string expected) {
    var a = new IrLocal("a", TypeOf(fromName));
    var to = TypeOf(toName);
    Assert.That(Emitted(Returning(to, [a], new IrConvert(to, Ref(a), contract))), Does.Contain(expected));
  }

  [Test]
  public void Convert_OfANarrowLiteral_IsTheLiteral()
    => Assert.That(Emitted(Returning(IrType.I32, [], new IrConvert(IrType.I32, Const(IrType.U8, 200), IrConversion.Wrap))), Does.Contain("F& = 200"));

  [TestCase("i32", "F& = PlyWrap32&(PlyLo???(s))")]
  [TestCase("u32", "F??? = PlyLo???(s)")]
  [TestCase("u8", "F? = PlyWrapU8?(PlyLo???(s))")]
  [TestCase("u64", "F&& = s")]
  public void Convert_OfA64BitInteger_IsItsLowHalf(string typeName, string expected) {
    var to = typeName == "u64" ? IrType.U64 : TypeOf(typeName);
    var s = new IrLocal("s", IrType.I64);
    Assert.That(Emitted(Returning(to, [s], new IrConvert(to, Ref(s), IrConversion.Wrap))), Does.Contain(expected));
  }

  [Test]
  public void Convert_BetweenA64BitIntegerAndAFloat_IsLeftToTheLibrary() {
    var s = new IrLocal("s", IrType.I64);
    Assert.That(Problems(Returning(IrType.F64, [s], new IrConvert(IrType.F64, Ref(s), IrConversion.Wrap))), Does.Contain("'the conversion of i64 to f64' cannot be expressed"));
  }

  [TestCase("bool", 1, "F% = -1")]
  [TestCase("bool", 0, "F% = 0")]
  [TestCase("i32", int.MinValue, "F& = &H80000000&")]
  [TestCase("u32", 4294967295L, "F??? = 4294967295???")]
  [TestCase("u32", 7, "F??? = 7")]
  [TestCase("i8", -5, "F% = -5")]
  public void Literal_IsWrittenInItsType(string typeName, long value, string expected) {
    var type = TypeOf(typeName);
    Assert.That(Emitted(Returning(type, [], Const(type, value))), Does.Contain(expected));
  }

  [Test]
  public void Literal_ThatPowerBasicHasNoFormOf_IsRefused() {
    Assert.That(Problems(Returning(IrType.String, [], new IrStrConst("\u20AC"))), Does.Contain("above code 255"));
  }

  [TestCase("", "F$ = \"\"")]
  [TestCase("\u00E9", "F$ = CHR$(233)")]
  [TestCase("a\nb", "F$ = \"a\" + CHR$(10) + \"b\"")]
  [TestCase("\"", "F$ = CHR$(34)")]
  public void String_IsWrittenWithChrForWhatALiteralCannotHold(string value, string expected)
    => Assert.That(Emitted(Returning(IrType.String, [], new IrStrConst(value))), Does.Contain(expected));

  [Test]
  public void ShortCircuit_EvaluatesAnImpureRightOperandOnlyWhenNeeded() {
    var helper = new IrFunction("G", false, IrType.Bool, [], [], new IrBlock([new IrReturn(Const(IrType.Bool, 1))]));
    var a = new IrLocal("a", IrType.Bool);
    var and = Emitted(Module(Function(IrType.Bool, [a], new IrReturn(new IrBinary(IrBinaryOp.LogicalAnd, Ref(a), new IrCall("G", IrType.Bool, [])))), helper));
    Assert.That(and, Does.Contain("test = a\n  IF test THEN\n    test = G%\n  END IF"));
    var or = Emitted(Module(Function(IrType.Bool, [a], new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, Ref(a), new IrCall("G", IrType.Bool, [])))), helper));
    Assert.That(or, Does.Contain("IF NOT test THEN"));
    var b = new IrLocal("b", IrType.Bool);
    Assert.That(Emitted(Returning(IrType.Bool, [a, b], new IrBinary(IrBinaryOp.LogicalOr, Ref(a), Ref(b)))), Does.Contain("F% = a OR b"));
  }

  [Test]
  public void PureOperands_AreThoseThatCanNeitherTrapNorChangeAnything() {
    var a = new IrLocal("a", IrType.I32);
    var p = new IrLocal("p", IrType.Bool);
    IrExpr[] pure = [
      new IrBinary(IrBinaryOp.Less, new IrUnary(IrUnaryOp.Negate, Ref(a)), I32(1)),
      new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.I32, Const(IrType.U8, 1), IrConversion.Wrap), I32(1)),
      new IrConditional(Ref(p), Ref(p), Const(IrType.Bool, 0)),
      new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Divide, F64(1), F64(2)), F64(1))
    ];
    IrExpr[] impure = [
      new IrBinary(IrBinaryOp.Less, new IrUnary(IrUnaryOp.NegateChecked, Ref(a)), I32(1)),
      new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Divide, Ref(a), I32(2)), I32(1)),
      new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.AddChecked, Ref(a), I32(2)), I32(1)),
      new IrBinary(IrBinaryOp.Less, new IrConvert(IrType.I32, Const(IrType.U32, 1), IrConversion.Trap), I32(1))
    ];
    foreach (var right in pure)
      Assert.That(Emitted(Returning(IrType.Bool, [p, a], new IrBinary(IrBinaryOp.LogicalAnd, Ref(p), right))), Does.Not.Contain("test ="), right.ToString());
    foreach (var right in impure)
      Assert.That(Emitted(Returning(IrType.Bool, [p, a], new IrBinary(IrBinaryOp.LogicalAnd, Ref(p), right))), Does.Contain("test ="), right.ToString());
  }

  [Test]
  public void Conditional_IsAnIfThatAssignsATemporary() {
    var p = new IrLocal("p", IrType.Bool);
    var thrown = new IrThrowExpression(IrType.I32, new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 0), []));
    var text = Emitted(Returning(IrType.I32, [p], new IrConditional(Ref(p), I32(1), thrown)));
    Assert.That(text, Does.Contain("IF p THEN\n    choice = 1\n  ELSE\n    ERROR 6\n    choice = 0\n  END IF"));
    var s = new IrThrowExpression(IrType.String, new IrNew(IrType.Object(IrExceptionClass.DivideByZeroException), IrExceptionClass.Constructor(IrExceptionClass.DivideByZeroException, 0), []));
    Assert.That(Emitted(Returning(IrType.String, [p], new IrConditional(Ref(p), new IrStrConst("x"), s))), Does.Contain("ERROR 11\n    choice = \"\""));
  }

  [TestCase("IndexOutOfRangeException", "ERROR 9")]
  [TestCase("ArgumentException", "ERROR 5")]
  [TestCase("ArgumentOutOfRangeException", "ERROR 5")]
  public void Throw_OfALibraryException_IsItsError(string name, string expected) {
    var type = name switch {
      "IndexOutOfRangeException" => IrExceptionClass.IndexOutOfRangeException,
      "ArgumentException" => IrExceptionClass.ArgumentException,
      _ => IrExceptionClass.ArgumentOutOfRangeException
    };
    Assert.That(Emitted(Module(Function(IrType.Void, [], new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []))))), Does.Contain(expected));
  }

  [Test]
  public void Throw_OfAnythingElse_IsRefused() {
    var other = new IrLocal("other", IrExceptionClass.Reference);
    Assert.That(Problems(Module(Function(IrType.Void, [other], new IrThrow(Ref(other))))), Does.Contain("the throw of an exception other than a new one"));
  }

  [Test]
  public void Arrays_AreDynamicArraysFromZero() {
    var array = new IrLocal("arr", IrType.Array(IrType.I32));
    var n = new IrLocal("n", IrType.I32);
    var table = new IrModuleConst("T", IrType.Array(IrType.I32), [1, 2, 3]);
    var words = IrModuleConst.OfStrings("W", IrType.Array(IrType.String), ["a", "b"]);
    var text = Emitted(new IrModule("M", [new IrFunction("F", true, IrType.I32, [n], [array], new IrBlock([
      new IrDeclare(array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I32(4), Ref(n)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [Ref(array), Ref(n)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayClear, IrType.Void, [Ref(array)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [new IrConstRef(table), I32(0), Ref(array), I32(1), I32(2)])),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Add, new IrArrayLength(new IrConstRef(table)), new IrArrayLength(new IrConstRef(words))),
        new IrBinary(IrBinaryOp.Add, new IrArrayLength(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I32(1)])), new IrArrayLength(new IrNewArray(IrType.Array(IrType.I32), Ref(n))))))
    ]))], [table, words]));
    Assert.That(text, Does.Contain("REDIM arr(0 TO 1)\n  arr(0) = 4\n  arr(1) = n").And.Contain("arr(i) = tmp").And.Contain("arr(i2) = 0")
      .And.Contain("IF from < 0 OR to2 < 0 OR (count < 0 OR (from + count > UBOUND(T) + 1 OR to2 + count > UBOUND(arr) + 1)) THEN\n    ERROR 9\n")
      .And.Contain("arr(to2 + i3) = T(from + i3)").And.Contain("i3 = count - 1").And.Contain("PlyWrap32&(3 + 2)").And.Contain("REDIM elements(0 TO 0)").And.Contain("REDIM made(0 TO n - 1)")
      .And.Contain("W(0) = \"a\""));
  }

  [Test]
  public void Arrays_ThatAreNoVariable_AreRefused() {
    var made = new IrNewArray(IrType.Array(IrType.I32), I32(2));
    var array = new IrLocal("arr", IrType.Array(IrType.I32));
    var other = new IrLocal("other", IrType.Array(IrType.I32));
    var helper = new IrFunction("G", false, IrType.I32, [array], [], new IrBlock([new IrReturn(I32(0))]));
    Assert.That(Problems(Module(Function(IrType.Void, [], new IrStore(made, I32(0), I32(1))))), Does.Contain("a store into an array that is no variable"));
    Assert.That(Problems(Module(Function(IrType.I32, [], new IrReturn(new IrArrayLoad(made, I32(0)))))), Is.Empty);
    Assert.That(Problems(Module(Function(IrType.I32, [], new IrReturn(new IrCall("G", IrType.I32, [made]))), helper)), Is.Empty);
    Assert.That(Problems(Module(Function(IrType.Void, [array], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [made, I32(1)]))))), Does.Contain("'ArrayFill' cannot be expressed"));
    Assert.That(Problems(Module(new IrFunction("F", true, IrType.Void, [array], [other], new IrBlock([new IrDeclare(other, Ref(array))])))), Is.Empty, "an array assigned from another is a handle");
    Assert.That(Problems(Module(Function(IrType.Void, [array], new IrAssign(array, made)))), Does.Contain("the array parameter 'arr' is assigned"));
    Assert.That(Problems(Module(Function(IrType.Void, [array], new IrIf(Const(IrType.Bool, 1), new IrBlock([new IrAssign(array, made)]), null)))), Does.Contain("the array parameter 'arr' is assigned"));
    Assert.That(Problems(Module(Function(IrType.Array(IrType.I32), [], new IrReturn(made)))), Is.Empty);
  }

  [Test]
  public void Steps_StoreTheTargetPlusOne_AndGiveTheValueBeforeOrAfter() {
    var a = new IrLocal("a", IrType.I32);
    var x = new IrLocal("x", IrType.F64);
    var b = new IrLocal("b", IrType.U8);
    var array = new IrLocal("arr", IrType.Array(IrType.I32));
    var text = Emitted(Module(Function(IrType.I32, [a, x, b, array],
      new IrExprStmt(new IrStep(Ref(x), true, false, false)),
      new IrExprStmt(new IrStep(Ref(b), false, true, true)),
      new IrExprStmt(new IrStep(Ref(b), true, true, false)),
      new IrExprStmt(new IrStep(Ref(a), false, true, true)),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrStep(Ref(a), true, true, false), new IrStep(new IrArrayLoad(Ref(array), I32(0)), true, false, false))))));
    Assert.That(text, Does.Contain("x = PlyAddD#(x, 1#)").And.Contain("b = PlyChkU8?(PlyChk32&(CLNG(b) - 1))").And.Contain("b = PlyWrapU8?(PlyWrap32&(CLNG(b) + 1))").And.Contain("a = PlyChk32&(a - 1)")
      .And.Contain("before = a\n  a = a + 1").And.Contain("index = 0\n  arr(index) = PlyWrap32&(arr(index) + 1)\n  after = arr(index)"));
  }

  [Test]
  public void Steps_OfWhatIsNoVariable_AreRefused() {
    var made = new IrNewArray(IrType.Array(IrType.I32), I32(2));
    Assert.That(Problems(Module(Function(IrType.Void, [], new IrExprStmt(new IrStep(new IrArrayLoad(made, I32(0)), true, true, false))))), Does.Contain("a step of something that is no variable"));
  }

  [Test]
  public void Statements_AreWritten() {
    var a = new IrLocal("a", IrType.I32);
    var global = new IrGlobal("Counter", IrType.I32, new IrConditional(Const(IrType.Bool, 1), I32(1), I32(2)));
    var plain = new IrGlobal("Plain", IrType.F64, null);
    var scalar = new IrModuleConst("K", IrType.I32, [7]);
    var name = IrModuleConst.OfStrings("Name", IrType.String, ["pb"]);
    var none = IrModuleConst.OfStrings("None", IrType.String, [""]);
    var zero = new IrModuleConst("Z", IrType.I32, [0]);
    var unused = new IrLocal("unused", IrType.I32);
    var bound = new IrLocal("bound", IrType.I32);
    var sub = new IrFunction("Note", false, IrType.Void, [a], [], new IrBlock([new IrWriteLine(new IrStrConst("note"))]));
    var pure = new IrFunction("Twice", false, IrType.I32, [a], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, Ref(a), Ref(a)))]));
    var module = new IrModule("M", [sub, pure, new IrFunction("F", true, IrType.Void, [a], [unused, bound], new IrBlock([
      new IrExprStmt(new IrCall("Note", IrType.Void, [I32(1)])),
      new IrExprStmt(new IrCall("Twice", IrType.I32, [Ref(a)])),
      new IrExprStmt(Ref(a)),
      new IrGlobalAssign(global, new IrBinary(IrBinaryOp.Add, new IrGlobalRef(global), new IrConstRef(scalar))),
      new IrGlobalAssign(plain, new IrConvert(IrType.F64, new IrConstRef(zero), IrConversion.Wrap)),
      new IrWriteLine(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrConstRef(name), new IrConstRef(none)])),
      new IrIf(new IrBinary(IrBinaryOp.Less, Ref(a), I32(0)), new IrBlock([new IrReturn(null)]), null),
      new IrDeclare(unused, null),
      new IrDeclare(bound, null),
      new IrBlock([new IrAssign(a, new IrBind(bound, I32(3)))])]))], [scalar, name, none, zero]) { Globals = [global, plain] };
    var text = Emitted(module);
    Assert.That(text, Does.Contain("CALL Note(1)").And.Contain("discard = Twice&(a)").And.Contain("Counter = PlyWrap32&(Counter + 7)").And.Contain("Plain = 0")
      .And.Contain("PRINT \"pb\" + \"\"").And.Contain("EXIT SUB").And.Contain("bound = 3\n  a = bound").And.Contain("IF -1 THEN\n    choice = 1")
      .And.Contain("DIM Counter AS SHARED LONG").And.Contain("DIM Plain AS SHARED DOUBLE"));
  }

  [Test]
  public void Loops_WhoseTestNeedsStatements_TestInsideTheLoop() {
    var p = new IrLocal("p", IrType.Bool);
    var a = new IrLocal("a", IrType.I32);
    var test = new IrConditional(Ref(p), Const(IrType.Bool, 1), new IrBinary(IrBinaryOp.Less, Ref(a), I32(3)));
    var text = Emitted(Module(Function(IrType.Void, [p, a],
      new IrWhile(test, new IrBlock([new IrAssign(a, I32(1)), new IrContinue()])),
      new IrDoWhile(new IrBlock([new IrAssign(a, I32(2)), new IrContinue()]), test),
      new IrWhile(Const(IrType.Bool, 1), new IrBlock([new IrBreak()])),
      new IrFor(Ref(p), new IrBlock([new IrSwitch(Ref(a), [new IrSwitchSection([1], false, new IrBlock([new IrContinue()]))])]), new IrBlock([new IrAssign(a, I32(4))])))));
    Assert.That(text, Does.Contain("DO\n    IF p THEN\n      choice = -1\n    ELSE\n      choice = a < 3\n    END IF\n    IF NOT choice THEN\n      EXIT DO\n    END IF\n    a = 1\n    GOTO Continue\nContinue:\n  LOOP"));
    Assert.That(text, Does.Contain("Continue2:\n    IF p THEN\n      choice2 = -1"));
    Assert.That(text, Does.Contain("DO\n    EXIT DO\n  LOOP"));
    Assert.That(text, Does.Contain("DO WHILE p\n    SELECT CASE a\n      CASE 1\n        GOTO Continue3\n    END SELECT\nContinue3:\n    a = 4\n  LOOP"));
  }

  [Test]
  public void Switch_BreakingEarly_JumpsPastTheSelect() {
    var a = new IrLocal("a", IrType.I32);
    var text = Emitted(Module(Function(IrType.I32, [a],
      new IrSwitch(Ref(a), [
        new IrSwitchSection([1], false, new IrBlock([new IrIf(new IrBinary(IrBinaryOp.Less, Ref(a), I32(0)), new IrBlock([new IrBreak()]), null), new IrAssign(a, I32(2)), new IrBlock([new IrBreak()])])),
        new IrSwitchSection([], true, new IrBlock([new IrAssign(a, I32(3)), new IrBreak()]))
      ]),
      new IrReturn(Ref(a)))));
    Assert.That(text, Does.Contain("GOTO EndSelect").And.Contain("END SELECT\nEndSelect:").And.Contain("CASE ELSE\n      a = 3"));
  }

  [Test]
  public void If_ChainsItsElseIfs_UntilOneNeedsStatements() {
    var a = new IrLocal("a", IrType.I32);
    var p = new IrLocal("p", IrType.Bool);
    IrStmt Set(long value) => new IrAssign(a, I32(value));
    var impure = new IrConditional(Ref(p), Ref(p), Const(IrType.Bool, 0));
    var text = Emitted(Module(Function(IrType.Void, [a, p],
      new IrIf(Ref(p), new IrBlock([Set(1)]), new IrBlock([new IrIf(new IrUnary(IrUnaryOp.LogicalNot, Ref(p)), new IrBlock([Set(2)]), new IrBlock([new IrIf(impure, new IrBlock([Set(3)]), new IrBlock([]))]))])))));
    Assert.That(text, Does.Contain("IF p THEN\n    a = 1\n  ELSEIF NOT p THEN\n    a = 2\n  ELSE\n    IF p THEN"));
  }

  [Test]
  public void Control_WithoutAPowerBasicForm_IsRefused() {
    var a = new IrLocal("a", IrType.I32);
    Assert.That(Problems(Module(new IrFunction("F", true, IrType.Async(IrType.Void), [], [], new IrBlock([])))), Does.Contain("'async function' has no form"));
    Assert.That(Problems(Module(Function(IrType.Void, [], new IrBreak()))), Does.Contain("break outside a loop"));
    Assert.That(Problems(Module(Function(IrType.Void, [], new IrContinue()))), Does.Contain("continue outside a loop"));
    var record = new IrStructType("R", [new IrField("V", IrType.I32, false)]);
    var r = new IrLocal("r", IrType.Struct(record));
    Assert.That(Problems(new IrModule("M", [new IrFunction("F", true, IrType.Void, [r], [], new IrBlock([new IrFieldStore(Ref(r), record.Fields[0], I32(1))]))]) { Types = [record] }),
      Does.Contain("'FieldStore' has no form"));
  }

  [Test]
  public void Module_WhatPowerBasicCannotCarry_IsRefused() {
    var record = new IrStructType("R", [new IrField("V", IrType.I32, false)]);
    Assert.That(Problems(Module(Function(IrType.Void, [])) with { Types = [record] }), Does.Contain("the type 'R' (StructType) has no PowerBASIC representation"));
    var foreign = new IrForeignFunction("Beep", true, "kernel32", IrType.Void, []);
    Assert.That(Problems(Module(Function(IrType.Void, [])) with { ForeignFunctions = [foreign] }), Does.Contain("the foreign function 'Beep'"));
    var first = new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([]));
    Assert.That(Problems(Module(first, first with { Name = "RUN" })), Does.Contain("PLY1265: exports 'Run' and 'RUN' both map to the PowerBASIC name 'Run_'"));
  }

  [Test]
  public void Names_ThatPowerBasicReserves_AreRenamed() {
    var print = new IrLocal("print", IrType.I32);
    var text = Emitted(Module(new IrFunction("Len", true, IrType.I32, [print], [], new IrBlock([new IrReturn(Ref(print))])), new IrFunction("Ply", false, IrType.I32, [], [], new IrBlock([new IrReturn(I32(0))]))));
    Assert.That(text, Does.Contain("FUNCTION Len_&(BYVAL print_ AS LONG)").And.Contain("FUNCTION Ply_&()"));
  }

  [TestCase("u32", new long[] { 4294967295L }, "DATA 4294967295")]
  [TestCase("u8", new long[] { 255 }, "DATA 255")]
  [TestCase("f32", new long[] { 1065353216 }, "DATA 1")]
  public void Tables_AreDataLines(string typeName, long[] values, string expected) {
    var type = TypeOf(typeName);
    var table = new IrModuleConst("T", IrType.Array(type), values);
    Assert.That(Emitted(new IrModule("M", [Function(type, [], new IrReturn(new IrArrayLoad(new IrConstRef(table), I32(0))))], [table])), Does.Contain(expected));
  }

  [Test]
  public void ManyTables_ShareOneRestoreAndOneIndex() {
    var t = new IrModuleConst("T", IrType.Array(IrType.I32), [.. Enumerable.Range(0, 9).Select(value => (long)value)]);
    var u = new IrModuleConst("U", IrType.Array(IrType.I32), [9]);
    var text = Emitted(new IrModule("M", [Function(IrType.I32, [], new IrReturn(new IrBinary(IrBinaryOp.Add, new IrArrayLoad(new IrConstRef(t), I32(0)), new IrArrayLoad(new IrConstRef(u), I32(0)))))], [t, u]));
    Assert.That(text, Does.Contain("DATA 0, 1, 2, 3, 4, 5, 6, 7\nDATA 8\nDATA 9"));
    Assert.That(text.Split("RESTORE").Length - 1, Is.EqualTo(1));
    Assert.That(text, Does.Contain("LOCAL PlyIndex AS LONG\n"));
  }

  [Test]
  public void Intrinsics_AreWritten() {
    var s = new IrLocal("s", IrType.String);
    var i = new IrLocal("i", IrType.I32);
    var c = new IrLocal("c", IrType.U16.As(IrLogicalType.Char));
    var x = new IrLocal("x", IrType.F64);
    Assert.That(Emitted(Returning(IrType.String, [s, i, c], new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Ref(s), Ref(i)]),
      new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [Ref(c)])]))), Does.Contain("PlySubstring$(s, i, LEN(s) - i) + CHR$(c)"));
    Assert.That(Emitted(Returning(IrType.I32, [s, i, c], new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [Ref(s), Ref(c), Ref(i)]))), Does.Contain("PlyIndexOf&(s, CHR$(c), i)"));
    Assert.That(Emitted(Returning(IrType.F64, [x], new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [Ref(x)]))), Does.Contain("tmp = FIX(x)"));
    Assert.That(Problems(Returning(IrType.F64, [x], new IrIntrinsic(IrIntrinsicOp.Sin, IrType.F64, [Ref(x)]))), Does.Contain("'Sin' cannot be expressed"));
  }

  [Test]
  public void Calls_OfAFunctionTheModuleDoesNotDefine_AreLeftToTheVerifier()
    => Assert.That(Problems(Module(Function(IrType.I32, [], new IrReturn(new IrCall("Missing", IrType.I32, []))))), Does.Contain("Missing").And.Not.Contain("PLY12"));

  [Test]
  public void Sequence_HoldsEarlierOperandsWhenALaterOneNeedsStatements() {
    var a = new IrLocal("a", IrType.I32);
    var p = new IrLocal("p", IrType.Bool);
    var array = new IrLocal("arr", IrType.Array(IrType.I32));
    var helper = new IrFunction("G", false, IrType.I32, [array, a, a], [], new IrBlock([new IrReturn(Ref(a))]));
    var text = Emitted(Module(Function(IrType.I32, [a, p, array], new IrReturn(new IrCall("G", IrType.I32, [Ref(array), Ref(a), new IrConditional(Ref(p), I32(1), I32(2))]))), helper with { Parameters = [array, a, new IrLocal("b", IrType.I32)] }));
    Assert.That(text, Does.Contain("tmp = a\n  IF p THEN").And.Contain("G&(arr(), tmp, choice)"));
  }

  [Test]
  public void StandardOutput_PrintsWithoutALineEnd() {
    var text = Emitted(Module(Function(IrType.Void, [], new IrExprStmt(new IrHost(IrHostOp.WriteOutput, IrType.Void, [new IrStrConst("KAT\n")])))));
    Assert.That(text, Does.Contain("PRINT \"KAT\" + CHR$(10);"));
  }

  [Test]
  public void NullString_IsItsOwnText_ThatOnlyItselfEquals() {
    var a = new IrLocal("a", IrType.String);
    var tested = Emitted(Module(new IrFunction("F", true, IrType.Bool, [a], [], new IrBlock([new IrReturn(new IrIsNull(new IrLocalRef(a)))]))));
    Assert.That(tested, Does.Contain("F% = a = CHR$(0, 110, 117, 108, 108, 0)"));
    var made = Emitted(Module(Function(IrType.String, [], new IrReturn(new IrNull(IrType.String)))));
    Assert.That(made, Does.Contain("= CHR$(0, 110, 117, 108, 108, 0)"));
  }

  /// <summary>
  /// #2832: an operation on a string that is <c>null</c> traps as the interpreter's does, where the text that stands
  /// for <c>null</c> would be measured, cut or joined without a word; equality takes <c>null</c>, and a literal and
  /// the result of an operation are never <c>null</c>.
  /// </summary>
  [Test]
  public void OperationOnAStringThatMayBeNull_ChecksIt() {
    var a = new IrLocal("a", IrType.String);
    IrIntrinsic Of(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);
    IrModule Both(IrType type, IrExpr value) => Module(
      Function(type, [a], new IrReturn(value)),
      new IrFunction("Missing", true, IrType.String, [], [], new IrBlock([new IrReturn(new IrNull(IrType.String))])));
    Assert.That(Emitted(Both(IrType.I32, Of(IrIntrinsicOp.StrLength, IrType.I32, Ref(a)))), Does.Contain("F& = LEN(PlyNotNull$(a))").And.Contain("FUNCTION PlyNotNull$(BYVAL s AS STRING)"));
    Assert.That(Emitted(Both(IrType.String, Of(IrIntrinsicOp.StrConcat, IrType.String, Ref(a), new IrStrConst("x")))), Does.Contain("F$ = PlyNotNull$(a) + \"x\""));
    Assert.That(Emitted(Both(IrType.U16, Of(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(a), I32(0)))), Does.Contain("(PlyNotNull$(a), 0)"));
    Assert.That(Emitted(Both(IrType.Bool, Of(IrIntrinsicOp.StrEquals, IrType.Bool, Ref(a), new IrStrConst("x")))), Does.Contain("F% = a = \"x\"").And.Not.Contain("PlyNotNull$"));
    Assert.That(Emitted(Both(IrType.I32, Of(IrIntrinsicOp.StrLength, IrType.I32, Of(IrIntrinsicOp.StrFromCodeUnit, IrType.String, Const(IrType.U16, 65))))), Does.Contain("LEN(CHR$(65))"));
    Assert.That(Emitted(Returning(IrType.I32, [a], Of(IrIntrinsicOp.StrLength, IrType.I32, Ref(a)))), Does.Contain("F& = LEN(a)").And.Not.Contain("PlyNotNull$"), "no string of the module is null");
  }

  /// <summary>#2832: a line of a string that is <c>null</c> is empty, as the interpreter's; standard output takes nothing of it.</summary>
  [TestCase(true, "PRINT ")]
  [TestCase(false, ";")]
  public void OutputOfAStringThatMayBeNull_IsEmpty(bool line, string expected) {
    var a = new IrLocal("a", IrType.String);
    IrStmt write = line ? new IrWriteLine(Ref(a)) : new IrExprStmt(new IrHost(IrHostOp.WriteOutput, IrType.Void, [Ref(a)]));
    var text = Emitted(Module(Function(IrType.Void, [a], new IrIf(new IrIsNull(Ref(a)), new IrBlock([write]), null))));
    Assert.That(text, Does.Match(@"tmp = a\n\s*IF tmp = CHR\$\(0, 110, 117, 108, 108, 0\) THEN\n\s*tmp = """"\n\s*END IF\n\s*PRINT tmp").And.Contain(expected));
  }

  /// <summary>#2832: a variable of the module that starts as <c>null</c> makes its strings ones that may be.</summary>
  [Test]
  public void GlobalThatStartsAsNull_IsCheckedWhereItIsUsed() {
    var global = new IrGlobal("text", IrType.String, new IrNull(IrType.String));
    var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrGlobalRef(global)]);
    Assert.That(Emitted(Returning(IrType.I32, [], length) with { Globals = [global] }), Does.Contain("LEN(PlyNotNull$("));
  }

  [Test]
  public void StandardError_IsRefusedByName()
    => Assert.That(Problems(Module(Function(IrType.Void, [], new IrExprStmt(new IrHost(IrHostOp.WriteError, IrType.Void, [new IrStrConst("e")]))))), Does.Contain("Host"));

  [Test]
  public void ModuleInitializer_RunsOnceBeforeThePublicFunctions() {
    var setup = new IrFunction("setup", false, IrType.Void, [], [], new IrBlock([new IrWriteLine(new IrStrConst("ready"))]));
    var module = new IrModule("M", [setup, Function(IrType.I32, [], new IrReturn(I32(1)))]) { Initializer = "setup" };
    var text = Emitted(module);
    Assert.That(text, Does.Contain("IF NOT PlyReady THEN\n    CALL PlyInit").And.Contain("SUB PlyInit()\n  PlyReady = -1\n  CALL setup\nEND SUB"));
  }
}
