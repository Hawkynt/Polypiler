using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Python.Passes;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Python.PythonIr;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// The module the functions issue (#445) asks for: typed functions, <c>__all__</c> with the public
/// functions in snake_case, private ones behind an underscore, the names Python reserves avoided,
/// constants and globals of the module, arrays as lists, steps, and the header; the names that
/// collide are refused. The O0501 pass removes what nothing names.
/// </summary>
[TestFixture]
public sealed class FunctionEmissionTests {

  private static readonly IrLocal _x = L("x", IrType.I32), _y = L("y", IrType.I32);

  private static IrFunction Private(IrFunction function) => function with { IsPublic = false };

  /// <summary>#2444: a block value of assignments under <c>and</c> is a tuple of assignment expressions whose last element is its value; a cell is written through its helper.</summary>
  [Test]
  public void BlockValueOfAssignments_IsATupleOfAssignmentExpressions() {
    var (flag, x, t, n, c, d, e) = (L("flag", IrType.Bool), L("x", IrType.I32), L("t", IrType.I32), L("n", IrType.I32), L("c", IrType.I32), L("d", IrType.I32), L("e", IrType.I32));
    var m = L("m", IrType.I32);
    IrExpr Address(IrLocal local) => new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.I32), [R(local)]);
    var step = new IrBlockValue(new IrBlock([new IrDeclare(t, R(x)), new IrAssign(x, Bin(IrBinaryOp.Add, R(x), I(1)))]), R(t));
    var cells = new IrBlockValue(new IrBlock([
      new IrDeclare(n, null),
      new IrBlock([new IrAssign(n, I(3))]),
      new IrAssign(c, Bin(IrBinaryOp.Add, R(c), I(1))),
      new IrDeclare(d, R(c)),
      new IrDeclare(e, null),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("x"))),
      new IrExprStmt(Address(d)),
      new IrExprStmt(Address(e))
    ]), Bin(IrBinaryOp.Add, R(n), R(d)));
    var bare = new IrBlockValue(new IrBlock([new IrDeclare(m, null)]), I(9));
    var module = new IrModule("Steps", [
      new IrFunction("F", true, IrType.I32, [flag], [x, t, n, c, d, e, m], new IrBlock([
        new IrDeclare(x, I(5)),
        new IrDeclare(c, I(1)),
        new IrExprStmt(Address(c)),
        new IrIf(Bin(IrBinaryOp.LogicalAnd, R(flag), Bin(IrBinaryOp.Greater, step, I(2))), new IrBlock([new IrReturn(new IrConditional(Bin(IrBinaryOp.LogicalAnd, R(flag), Bin(IrBinaryOp.Greater, cells, bare)), I(1), I(0)))]), null),
        new IrReturn(R(x))
      ]))
    ]);
    var content = PythonEmitter.Emit(module).Single().Content;
    Assert.That(content, Does.Contain("((t := x), (x := ").And.Contain(", t)[2] > 2"));
    Assert.That(content, Does.Contain("(n := 3), _ply_put(c, ").And.Contain("(d := [c[0]]), (e := [0]), _ply_write(sys.stderr, \"x\"), ").And.Contain("n + d[0]").And.Contain(")[7]"));
    Assert.That(content, Does.Contain(" > 9 "), "a body that only names a variable is its value alone");
  }

  [Test]
  public void WritesToTheStreams_AreHelperCallsOnSys_AndAnotherHostOperationIsRefused() {
    var text = L("text", IrType.String);
    var module = new IrModule("Log", [
      Function("Log", IrType.Void, [text],
        new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(text))),
        new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("warning\n"))),
        new IrReturn(null))
    ]);
    var content = PythonEmitter.Emit(module).Single().Content;
    Assert.That(content, Does.Contain("\nimport sys\n").And.Contain("    _ply_write(sys.stdout, text)\n    _ply_write(sys.stderr, \"warning\\n\")\n"));
    Assert.That(content, Does.Contain("def _ply_write(stream: object, text: str) -> None:\n    if text is not None:\n        stream.write(text)\n"));
    var exit = new IrModule("Quit", [Function("Quit", IrType.Void, [], new IrExprStmt(IrHost.Of(IrHostOp.Exit, I(3))), new IrReturn(null))]);
    Assert.That(() => PythonEmitter.Emit(exit), Throws.ArgumentException.With.Message.Contains("Host"));
  }

  /// <summary>Standard streams of a byte per character (#3977) are written to the buffer of the stream.</summary>
  [Test]
  public void ByteStreams_AreWrittenToTheBuffer() {
    var text = L("text", IrType.String);
    var content = PythonEmitter.Emit(new IrModule("Log", [
      Function("Log", IrType.Void, [text], new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(text))), new IrReturn(null))
    ]) { StandardStreams = IrTextEncoding.Latin1 }).Single().Content;
    Assert.That(content, Does.Contain("    _ply_write_octets(sys.stdout, text)\n").And.Contain("        data = text.encode(\"latin-1\")\n").And.Not.Contain("def _ply_write("));
  }

  [Test]
  public void Module_IsTyped_AndListsItsPublicFunctionsInAll() {
    var data = L("data", IrType.Array(IrType.U8));
    var module = new IrModule("Hawkynt.Checksums.Adler32", [
      Function("computeChecksum", IrType.I32, [data], new IrReturn(new IrCall("Helper", IrType.I32, [new IrArrayLength(R(data))]))),
      Private(Function("Helper", IrType.I32, [_x], new IrReturn(R(_x)))),
      Function("DivMod", IrType.Void, [_x, _y], new IrReturn(null))
    ]);
    var file = PythonEmitter.Emit(module).Single();
    Assert.That(file.Path, Is.EqualTo("adler32.py"));
    Assert.That(file.Content, Does.StartWith("# Hawkynt.Checksums.Adler32: generated by polypiler. Change the source, not this file.\n# Python profile: py3.14.\n\n__all__ = [\"compute_checksum\", \"div_mod\"]\n"));
    Assert.That(file.Content, Does.Contain("\n\n\ndef compute_checksum(data: list[int]) -> int:\n    return _helper(len(data))\n"));
    Assert.That(file.Content, Does.Contain("def _helper(x: int) -> int:").And.Contain("def div_mod(x: int, y: int) -> None:\n    pass\n"));
    Assert.That(PythonEmitter.FileName(module), Is.EqualTo("adler32.py"));
    Assert.That(PythonEmitter.FunctionNames(module), Is.EqualTo(new Dictionary<string, string> { ["computeChecksum"] = "compute_checksum", ["Helper"] = "_helper", ["DivMod"] = "div_mod" }));
  }

  [Test]
  public void BeforePython39_AListIsAnnotatedWithTyping() {
    var data = L("data", IrType.Array(IrType.F64));
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [data], new IrReturn(new IrArrayLength(R(data))))]), "py3.8");
    Assert.That(text, Does.Contain("from typing import List\n").And.Contain("def f(data: List[float]) -> int:"));
  }

  [Test]
  public void CollidingExports_KeepTheirSourceNames_WhereThoseAreIdentifiers() {
    // darkcrypt-e2.js: fFunc and FFunc are both f_func in snake_case, but Python tells the source names apart.
    var module = new IrModule("M", [Function("fFunc", IrType.I32, [], new IrReturn(I(1))), Function("FFunc", IrType.I32, [], new IrReturn(I(2))), Function("g", IrType.I32, [], new IrReturn(I(3)))]);
    Assert.That(Problems(module), Is.Empty);
    Assert.That(PythonEmitter.FunctionNames(module), Is.EqualTo(new Dictionary<string, string> { ["fFunc"] = "fFunc", ["FFunc"] = "FFunc", ["g"] = "g" }));
    // A keyword among them keeps the underscore it takes: for and For are for_ and For.
    var keyword = new IrModule("M", [Function("for", IrType.I32, [], new IrReturn(I(1))), Function("For", IrType.I32, [], new IrReturn(I(2)))]);
    Assert.That(PythonEmitter.FunctionNames(keyword), Is.EqualTo(new Dictionary<string, string> { ["for"] = "for_", ["For"] = "For" }));
  }

  [Test]
  public void CollidingExports_WhoseSourceNamesAreNoIdentifiers_AreRefused_AndNoFileIsWritten() {
    var module = new IrModule("M", [Function("compute-checksum", IrType.I32, [], new IrReturn(I(1))), Function("ComputeChecksum", IrType.I32, [], new IrReturn(I(2)))]);
    Assert.That(Problems(module), Is.EqualTo(new[] { "error PLY1874: exports 'compute-checksum' and 'ComputeChecksum' both map to the Python name 'compute_checksum'" }));
    Assert.That(() => PythonEmitter.Emit(module), Throws.ArgumentException.With.Message.Contains("PLY1874").Or.Message.Contains("compute_checksum"));
    var nameless = new IrModule("M", [Function("$", IrType.I32, [], new IrReturn(I(1)))]);
    Assert.That(Problems(nameless), Is.EqualTo(new[] { "error PLY1874: export '$' has no valid Python name" }));
  }

  [Test]
  public void PrivateNames_TakeTheNextFreeName_AndAvoidTheHelpers() {
    var module = new IrModule("M", [
      Private(Function("Helper", IrType.I32, [], new IrReturn(I(1)))),
      Private(Function("helper", IrType.I32, [], new IrReturn(I(2)))),
      Private(Function("ply_checked", IrType.I32, [], new IrReturn(I(3)))),
      Private(Function("$", IrType.I32, [], new IrReturn(I(4))))
    ]);
    Assert.That(PythonEmitter.FunctionNames(module).Values, Is.EqualTo(new[] { "_helper", "_helper_2", "_ply_checked_2", "_function" }));
  }

  [Test]
  public void Locals_AvoidReservedAndModuleNames_AndOneNameOfTwoTypesIsTwoNames() {
    var len = L("len", IrType.I32);
    var shadow = L("f", IrType.I32);
    var twin = L("x", IrType.F64);
    var module = new IrModule("M", [Function("f", IrType.I32, [len], new IrDeclare(shadow, R(len)), new IrDeclare(twin, C(IrType.F64, BitConverter.DoubleToInt64Bits(1.0))),
      new IrDeclare(_x, R(shadow)), new IrReturn(R(_x)))]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("def f(len_: int) -> int:\n    f_2: int = len_\n    x: float = 1.0\n    x_2: int = f_2\n    return x_2\n"));
  }

  [Test]
  public void ADeclarationWithoutAValue_IsAnAnnotation_AndOnlyTheFirstAssignmentIsAnnotated() {
    var module = new IrModule("M", [Function("f", IrType.I32, [_x], new IrDeclare(_y, null), new IrAssign(_y, R(_x)), new IrAssign(_y, R(_y)), new IrReturn(R(_y)))]);
    Assert.That(Emit(module), Does.Contain("    y: int\n    y = x\n    y = y\n    return y\n"));
    var assigned = new IrModule("M", [Function("f", IrType.I32, [_x], new IrAssign(_x, I(1)), new IrReturn(R(_x)))]);
    Assert.That(Emit(assigned), Does.Contain("    x = 1\n"));
  }

  [Test]
  public void ConstantsAndGlobals_OfTheModule() {
    var scalar = new IrModuleConst("limit", IrType.I32, [5]);
    var table = new IrModuleConst("crcTable", IrType.Array(IrType.U32), [.. Enumerable.Range(0, 9).Select(value => (long)value)]);
    var counter = new IrGlobal("callCount", IrType.I32, null);
    var seeded = new IrGlobal("seed", IrType.U64, new IrCall("Seed", IrType.U64, []));
    var module = new IrModule("M", [
      Function("Count", IrType.I32, [], new IrGlobalAssign(counter, Bin(IrBinaryOp.Add, new IrGlobalRef(counter), new IrConstRef(scalar))),
        new IrReturn(new IrConvert(IrType.I32, new IrArrayLoad(new IrConstRef(table), new IrArrayLength(new IrConstRef(table)))))),
      Function("Seed", IrType.U64, [], new IrReturn(C(IrType.U64, 7))),
      Function("Read", IrType.U64, [], new IrReturn(new IrGlobalRef(seeded)))
    ], [scalar, table]) { Globals = [counter, seeded] };
    var text = Emit(module);
    Assert.That(text, Does.Contain("\n\n\n_LIMIT: int = 5\n_CRC_TABLE = (\n    0, 1, 2, 3, 4, 5, 6, 7,\n    8,\n)\n"));
    Assert.That(text, Does.Contain("def count() -> int:\n    global _call_count\n    _call_count = (((_call_count + _LIMIT) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n    return ((_CRC_TABLE[len(_CRC_TABLE)] & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n"));
    Assert.That(text, Does.EndWith("def read() -> int:\n    return _seed\n\n\n_call_count: int = 0\n_seed: int = seed()\n"));
  }

  [Test]
  public void Arrays_AreLists_WithChecksWherePythonWouldCountFromTheEnd() {
    var module = new IrModule("M", [
      Function("Make", IrType.Array(IrType.F32), [_x], new IrReturn(new IrNewArray(IrType.Array(IrType.F32), R(_x)))),
      Function("Flags", IrType.Array(IrType.U8), [], new IrReturn(new IrNewArray(IrType.Array(IrType.U8), I(2)))),
      Function("Fixed", IrType.Array(IrType.I32), [], new IrReturn(new IrNewArray(IrType.Array(IrType.I32), I(3)))),
      Function("Listed", IrType.Array(IrType.I32), [_x], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [R(_x), I(2)])))
    ]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("def make(x: int) -> list[float]:\n    return [0.0] * _ply_length(x)\n"));
    Assert.That(text, Does.Contain("def flags() -> list[int]:\n    return [0] * 2\n"));
    Assert.That(text, Does.Contain("return [0] * 3\n").And.Contain("return [x, 2]\n"));
  }

  [Test]
  public void Stores_ComputeThePlaceFirstWhereTheValueCanTrap() {
    var data = L("data", IrType.Array(IrType.I32));
    var other = L("other", IrType.Array(IrType.I32));
    var module = new IrModule("M", [
      Function("Put", IrType.Void, [data, _x], new IrStore(R(data), R(_x), Bin(IrBinaryOp.Add, R(_x), I(1))), new IrReturn(null)),
      Function("Trap", IrType.Void, [data, other, _x],
        new IrStore(new IrConditional(Bin(IrBinaryOp.Less, R(_x), I(0)), R(data), R(other)), Bin(IrBinaryOp.Add, R(_x), I(1)), Bin(IrBinaryOp.Divide, I(1), R(_x))),
        new IrStore(new IrConditional(Bin(IrBinaryOp.Less, R(_x), I(0)), R(data), R(other)), I(0), R(_x)),
        new IrReturn(null))
    ]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("def put(data: list[int], x: int) -> None:\n    data[_ply_index(x)] = (((x + 1) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n"));
    Assert.That(text, Does.Contain("    _t1 = data if x < 0 else other\n    _t2 = (((x + 1) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n    _t1[_ply_index(_t2)] = _ply_sdiv(1, x, -2147483648)\n"));
    Assert.That(text, Does.Contain("    (data if x < 0 else other)[0] = x\n"));
  }

  [Test]
  public void Steps_AsStatementsAndAsValues() {
    var data = L("data", IrType.Array(IrType.I64));
    var number = L("d", IrType.F32);
    var module = new IrModule("M", [
      Function("Statements", IrType.Void, [data, _x, number],
        new IrExprStmt(new IrStep(R(_x), true, true, false)),
        new IrExprStmt(new IrStep(R(number), false, false, false)),
        new IrExprStmt(new IrStep(new IrArrayLoad(R(data), R(_x)), true, false, true)),
        new IrExprStmt(new IrStep(new IrArrayLoad(R(data), I(0)), false, false, false)),
        new IrExprStmt(new IrStep(new IrArrayLoad(new IrConditional(Bin(IrBinaryOp.Less, R(_x), I(0)), R(data), R(data)), Bin(IrBinaryOp.Add, R(_x), I(1))), true, false, false)),
        new IrReturn(null)),
      Function("Values", IrType.I32, [data, _x],
        new IrDeclare(_y, Bin(IrBinaryOp.Add, new IrStep(R(_x), true, false, false), new IrStep(R(_x), false, true, true))),
        new IrReturn(Bin(IrBinaryOp.Add, R(_y), new IrConvert(IrType.I32, Bin(IrBinaryOp.Add, new IrStep(new IrArrayLoad(R(data), R(_x)), true, true, false), new IrStep(new IrArrayLoad(R(data), I(1)), true, false, false))))))
    ]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("    x = (((x + 1) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n    d = _ply_f32(d - 1.0)\n"));
    Assert.That(text, Does.Contain("    data[x] = _ply_checked(data[_ply_index(x)] + 1, -9223372036854775808, 9223372036854775807)\n"));
    Assert.That(text, Does.Contain("    data[0] = (((data[0] - 1) & 0xFFFF_FFFF_FFFF_FFFF) ^ 0x8000_0000_0000_0000) - 0x8000_0000_0000_0000\n"));
    Assert.That(text, Does.Contain("    _t1 = data if x < 0 else data\n    _t2 = (((x + 1) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000\n    _t1[_t2] = "));
    Assert.That(text, Does.Contain("(x := (((x + 1) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000) + (x, (x := _ply_checked(x - 1, -2147483648, 2147483647)))[0]"));
    Assert.That(text, Does.Contain("((_t1 := data), (_t2 := x), (_t3 := _t1[_ply_index(_t2)]), (_t4 := (((_t3 + 1) & 0xFFFF_FFFF_FFFF_FFFF) ^ 0x8000_0000_0000_0000) - 0x8000_0000_0000_0000), _t1.__setitem__(_t2, _t4))[2]"));
    Assert.That(text, Does.Contain("_t5.__setitem__(_t6, _t8))[3]"));
  }

  [Test]
  public void ALibraryExceptionThrown_IsTheBuiltInExceptionOfTheTrapTable() {
    IrStmt Throw(IrClassType type, params IrExpr[] arguments) => new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, arguments.Length), arguments));
    var module = new IrModule("M", [Function("f", IrType.Void, [_x],
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(0)), Block(Throw(IrExceptionClass.OverflowException, new IrStrConst("integer overflow"))), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(1)), Block(Throw(IrExceptionClass.ArithmeticException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(2)), Block(Throw(IrExceptionClass.DivideByZeroException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(3)), Block(Throw(IrExceptionClass.IndexOutOfRangeException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(4)), Block(Throw(IrExceptionClass.NullReferenceException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(5)), Block(Throw(IrExceptionClass.InvalidCastException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(6)), Block(Throw(IrExceptionClass.InvalidOperationException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(7)), Block(Throw(IrExceptionClass.KeyNotFoundException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(8)), Block(Throw(IrExceptionClass.ArgumentOutOfRangeException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(10)), Block(Throw(IrExceptionClass.FormatException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(11)), Block(Throw(IrExceptionClass.ArgumentException)), null),
      new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(9)), Block(Throw(IrExceptionClass.Exception)), null),
      new IrReturn(null))]);
    var text = Emit(module);
    foreach (var raised in new[] { "OverflowError(\"integer overflow\")", "ArithmeticError(", "ZeroDivisionError(", "IndexError(", "AttributeError(", "InvalidCastError(", "RuntimeError(", "KeyError(", "ArgumentOutOfRangeError(", "FormatError(", "ValueError(", "Exception(" })
      Assert.That(text, Does.Contain("raise " + raised));

    // The classes of the library that are no built-in exception derive from the one of the nearest meaning.
    Assert.That(text, Does.Contain("class ArgumentOutOfRangeError(ValueError):")
      .And.Contain("class FormatError(ValueError):").And.Contain("class InvalidCastError(TypeError):"));
  }

  [Test]
  public void AFilterThatMustRunBeforeTheFinallyBlocks_IsRefusedByName() {
    var g = Function("g", IrType.Bool, [], new IrReturn(C(IrType.Bool, 1)));
    var clause = new IrCatch(IrExceptionClass.Exception, null, new IrCall("g", IrType.Bool, []), Block(new IrReturn(I(1))));
    var module = new IrModule("M", [g, Function("f", IrType.I32, [_x], new IrTry(Block(new IrReturn(R(_x))), [clause], null), new IrReturn(I(0)))]);
    Assert.That(Problems(module), Has.Some.Contains("the exception filter of a catch of Exception runs before finally blocks; it cannot be expressed in Python profile 'py3.14'"));
  }

  [Test]
  public void Header_NamesTheProfileTheHelpersLicenceAndTheFloatingPointMode() {
    var x = L("x", IrType.F64);
    var module = Returning(IrType.F64, [x], Bin(IrBinaryOp.Divide, R(x), R(x)));
    var text = PythonEmitter.Emit(module, PythonProfile.Parse("py3.11"), FloatMode.Strict, null, TargetPassOptions.None).Files.Single().Content;
    Assert.That(text, Does.StartWith("# M: generated by polypiler. Change the source, not this file.\n# Python profile: py3.11.\n# Helpers added by polypiler: MIT"));
    Assert.That(text, Does.Contain("# Floating point: strict (ADR 0005)."));
    var helpers = PythonEmitter.Emit(module).Single().Helpers;
    Assert.That(helpers.Select(helper => (helper.Symbol, helper.Licence, helper.CallSites)), Is.EqualTo(new[] { ("_ply_fdiv", "MIT", 1) }));
    Assert.That(PythonEmitter.HelperOrigins["_ply_fdiv"], Is.EqualTo(("MIT", "Hawkynt/Polypiler:Polypiler.Core.Backends.Python/Helpers")));
  }

  [Test]
  public void LongSignature_IsWrapped_AndAManyParameterFunctionCompilesToOneDefinition() {
    var parameters = Enumerable.Range(0, 20).Select(index => L("parameter" + index, IrType.I32)).ToArray();
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, parameters, new IrReturn(R(parameters[19])))]));
    Assert.That(text, Does.Contain("def f(\n    parameter0: int,\n").And.Contain("    parameter19: int,\n) -> int:\n    return parameter19\n"));
  }

  [Test]
  public void IllTypedModule_IsReportedByTheVerifier() {
    var module = new IrModule("M", [Function("f", IrType.I32, [_x], new IrReturn(C(IrType.Bool, 1)))]);
    Assert.That(Problems(module), Is.Not.Empty.And.All.Contains("PLY0"));
    Assert.That(() => PythonEmitter.Emit(module), Throws.ArgumentException);
    Assert.That(() => PythonEmitter.Emit(null!), Throws.ArgumentNullException);
    Assert.That(() => PythonEmitter.Check(null!, PythonProfile.Default), Throws.ArgumentNullException);
    Assert.That(() => PythonEmitter.FileName(null!), Throws.ArgumentNullException);
    Assert.That(() => PythonEmitter.FunctionNames(null!), Throws.ArgumentNullException);
    Assert.That(() => PythonEmitter.Writes(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Writes_OnlyTheSquareRootOfTheFloatingPointTable() {
    var x = L("x", IrType.F64);
    Assert.That(PythonEmitter.Writes(new IrIntrinsic(IrIntrinsicOp.Sqrt, IrType.F64, [R(x)])), Is.True);
    Assert.That(PythonEmitter.Writes(new IrIntrinsic(IrIntrinsicOp.Sin, IrType.F64, [R(x)])), Is.False);
    Assert.That(PythonEmitter.Writes(new IrIntrinsic(IrIntrinsicOp.FusedMultiplyAdd, IrType.F64, [R(x), R(x), R(x)])), Is.False);
    Assert.That(PythonEmitter.Writes(new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [R(x)])), Is.True);
  }

  [Test]
  public void UnusedDeclarations_AreRemovedByO0501_AndNothingElse() {
    var helper = PythonSyntaxReader.ReadModule("import math\nimport struct\n\n\ndef _a() -> float:\n    return math.pi\n\n\ndef _b() -> int:\n    return 1\n\n\ndef f() -> int:\n    return _b()\n");
    var marked = helper with { Body = [.. helper.Body.Select(statement => statement is PyFunctionDef { Name: "_a" or "_b" } function ? function with { IsHelper = true } : statement)] };
    var applied = new List<string>();
    var result = new PythonUnusedDeclarations().Run(marked, PythonProfile.Default, applied.Add);
    Assert.That(result.Body.Select(statement => statement is PyFunctionDef function ? function.Name : statement.GetType().Name), Is.EqualTo(new[] { "_b", "f" }));
    Assert.That(applied, Is.EqualTo(new[] { "removed the helper _a, which nothing calls", "removed the import of math, which nothing uses", "removed the import of struct, which nothing uses" }));
    Assert.That(new PythonUnusedDeclarations().Run(result, PythonProfile.Default, applied.Add), Is.SameAs(result));
    Assert.That(PythonTargetPasses.Pipeline.Ids, Is.EqualTo(new[] { "O0502", "O0501" }));
    Assert.That(new PythonUnusedDeclarations().Name, Is.EqualTo("unused declaration removal"));
    Assert.That(() => new PythonUnusedDeclarations().Run(null!, PythonProfile.Default, applied.Add), Throws.ArgumentNullException);
  }

  [Test]
  public void Build_GivesTheTreeThatIsPrinted() {
    var module = Returning(IrType.I32, [_x], R(_x));
    var built = PythonEmitter.Build(module, PythonProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default);
    Assert.That(Polypiler.Core.Backends.Python.Printing.PythonPrinter.Print(built.Tree), Is.EqualTo(Emit(module)));
    Assert.That(PythonEmitter.LegalizeHelpers(module, () => throw new InvalidOperationException("not needed"), PythonProfile.Default), Is.SameAs(module));
  }

}
