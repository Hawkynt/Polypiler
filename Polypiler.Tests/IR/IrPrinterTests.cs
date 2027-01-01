using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// <see cref="IrPrinter"/> writes the lowered IR as stable text (#3429): every node kind has a form of its own,
/// the same module gives the same bytes on every run, a change of one function changes only its lines, and a
/// node of a kind the printer does not know is an <see cref="UnreachableException"/>.
/// </summary>
[TestFixture]
public sealed class IrPrinterTests {

  private static readonly IrType _i32 = IrType.I32;

  private static IrConst I(long value) => new(_i32, value);

  private static IrModule Holding(IrStmt statement, params IrLocal[] locals)
    => new("M", [new IrFunction("f", true, IrType.Void, [], locals, new IrBlock([statement]))]);

  /// <summary>One node of every kind the IR has, each in a statement of its own.</summary>
  private static IReadOnlyList<(Type Kind, IrStmt Statement)> Samples() {
    var x = new IrLocal("x", _i32);
    var reference = new IrLocal("r", _i32) { Mode = IrLocalMode.Ref };
    var field = new IrField("X", _i32, false);
    var point = new IrStructType("Point", [field]);
    var pointType = IrType.Struct(point);
    var box = new IrClassType("Box");
    box.Define([]);
    var boxType = IrType.Object(box);
    var constructor = new IrConstructor("Box..ctor");
    var method = new IrMethod("Get", "Box.Get", false);
    var constant = new IrModuleConst("Table", IrType.Array(IrType.U8), [1, 2]);
    var global = new IrGlobal("count", _i32, I(0));
    var (_, dispose, _) = IrDisposable.Declare();
    var list = IrType.List(_i32);
    var optional = IrType.Optional(_i32);
    var union = IrType.Union(_i32, IrType.String);
    var sequence = IrType.Sequence(_i32, true);
    var array = new IrLocalRef(new IrLocal("a", IrType.Array(_i32)));
    var body = new IrBlock([new IrBreak()]);
    IrStmt E(IrExpr expression) => new IrExprStmt(expression);
    return [
      (typeof(IrConst), E(I(5))),
      (typeof(IrBigConst), E(new IrBigConst(BigInteger.Pow(2, 70)))),
      (typeof(IrStrConst), E(new IrStrConst("a\"b\n\u00e9"))),
      (typeof(IrConstRef), E(new IrConstRef(constant))),
      (typeof(IrLocalRef), E(new IrLocalRef(x))),
      (typeof(IrGlobalRef), E(new IrGlobalRef(global))),
      (typeof(IrUnary), E(new IrUnary(IrUnaryOp.Negate, I(1)))),
      (typeof(IrBinary), E(new IrBinary(IrBinaryOp.Add, I(1), I(2)))),
      (typeof(IrConvert), E(new IrConvert(IrType.F64, I(1), IrConversion.Saturate))),
      (typeof(IrConditional), E(new IrConditional(new IrConst(IrType.Bool, 1), I(1), I(2)))),
      (typeof(IrArrayLoad), E(new IrArrayLoad(array, I(0)))),
      (typeof(IrArrayLength), E(new IrArrayLength(array))),
      (typeof(IrNewArray), E(new IrNewArray(IrType.Array(_i32), I(3)))),
      (typeof(IrCall), E(new IrCall("g", _i32, [I(1)]))),
      (typeof(IrStep), E(new IrStep(new IrLocalRef(x), true, true, true))),
      (typeof(IrStructNew), E(new IrStructNew(pointType, [I(1)]))),
      (typeof(IrStructDefault), E(new IrStructDefault(pointType))),
      (typeof(IrFieldLoad), E(new IrFieldLoad(new IrStructDefault(pointType), field))),
      (typeof(IrStructEquals), E(new IrStructEquals(new IrStructDefault(pointType), new IrStructDefault(pointType)))),
      (typeof(IrIntrinsic), E(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [array, I(0)]))),
      (typeof(IrNew), E(new IrNew(boxType, constructor, []))),
      (typeof(IrNull), E(new IrNull(boxType))),
      (typeof(IrMethodCall), E(new IrMethodCall(_i32, method, new IrNull(boxType), [I(1)]) { Kind = IrMethodCallKind.Virtual })),
      (typeof(IrReferenceEquals), E(new IrReferenceEquals(new IrNull(boxType), new IrNull(boxType)))),
      (typeof(IrTypeTest), E(new IrTypeTest(new IrNull(boxType), boxType))),
      (typeof(IrCast), E(new IrCast(boxType, new IrNull(boxType)))),
      (typeof(IrAsCast), E(new IrAsCast(boxType, new IrNull(boxType)))),
      (typeof(IrGenericEquals), E(new IrGenericEquals(I(1), I(2)))),
      (typeof(IrGenericCompare), E(new IrGenericCompare(I(1), I(2)))),
      (typeof(IrNone), E(new IrNone(optional))),
      (typeof(IrSome), E(new IrSome(I(1)))),
      (typeof(IrIsNone), E(new IrIsNone(new IrNone(optional)))),
      (typeof(IrUnwrap), E(new IrUnwrap(new IrNone(optional)) { IsTested = true })),
      (typeof(IrCoalesce), E(new IrCoalesce(new IrNone(optional), I(0)))),
      (typeof(IrIsNull), E(new IrIsNull(new IrNull(boxType)))),
      (typeof(IrBind), E(new IrBind(x, new IrUnwrap(new IrNone(optional))))),
      (typeof(IrThrowExpression), E(new IrThrowExpression(_i32, new IrNull(boxType)))),
      (typeof(IrCollection), E(new IrCollection(IrCollectionOp.ListNew, list, []))),
      (typeof(IrLambda), E(IrLambda.Of([x], _i32, [], new IrBlock([new IrReturn(new IrLocalRef(x))])))),
      (typeof(IrFunctionRef), E(new IrFunctionRef(IrType.Function(_i32), "g"))),
      (typeof(IrBoundMethod), E(new IrBoundMethod(IrType.Function(_i32), null, method))),
      (typeof(IrInvoke), E(new IrInvoke(_i32, new IrFunctionRef(IrType.Function(_i32), "g"), []))),
      (typeof(IrArraySequence), E(new IrArraySequence(array))),
      (typeof(IrSequence), E(new IrSequence(IrSequenceOp.Range, sequence, [I(0), I(3)]))),
      (typeof(IrCursor), E(new IrCursor(IrCursorOp.Open, IrType.Cursor(_i32), [new IrArraySequence(array)]))),
      (typeof(IrAwait), E(new IrAwait(new IrAsync(IrAsyncOp.FromResult, IrType.Async(_i32), [I(1)])))),
      (typeof(IrAsync), E(new IrAsync(IrAsyncOp.Completed, IrType.Async(IrType.Void), []))),
      (typeof(IrHost), E(new IrHost(IrHostOp.WriteOutput, IrType.Void, [new IrStrConst("hi")]))),
      (typeof(IrForeignCall), E(new IrForeignCall("puts", _i32, [new IrStrConst("hi")]))),
      (typeof(IrLastError), E(new IrLastError(true))),
      (typeof(IrVariantOf), E(new IrVariantOf(IrVariantTag.Null, null))),
      (typeof(IrVariantTagOf), E(new IrVariantTagOf(new IrVariantOf(IrVariantTag.Empty, null)))),
      (typeof(IrVariantValue), E(new IrVariantValue(new IrVariantOf(IrVariantTag.I16, new IrConst(IrType.I16, 1)), IrVariantTag.I16) { IsTested = true })),
      (typeof(IrUnionOf), E(new IrUnionOf(union, 0, I(1)))),
      (typeof(IrUnionTagOf), E(new IrUnionTagOf(new IrUnionOf(union, 0, I(1))))),
      (typeof(IrUnionValue), E(new IrUnionValue(new IrUnionOf(union, 0, I(1)), 0))),
      (typeof(IrBlockValue), E(new IrBlockValue(new IrBlock([new IrAssign(x, I(2))]), new IrLocalRef(x)))),
      (typeof(IrRef), E(new IrRef(new IrLocalRef(x)))),
      (typeof(IrRefLoad), E(new IrRefLoad(reference))),
      (typeof(IrAlternative), E(new IrAlternative(I(1), I(2)))),
      (typeof(IrBlock), new IrBlock([new IrBreak()])),
      (typeof(IrDeclare), new IrDeclare(x, I(1))),
      (typeof(IrAssign), new IrAssign(x, I(1))),
      (typeof(IrStore), new IrStore(array, I(0), I(1))),
      (typeof(IrFieldStore), new IrFieldStore(new IrStructDefault(pointType), field, I(1))),
      (typeof(IrExprStmt), E(I(7))),
      (typeof(IrWriteLine), new IrWriteLine(I(1))),
      (typeof(IrIf), new IrIf(new IrConst(IrType.Bool, 1), body, new IrBlock([new IrContinue()]))),
      (typeof(IrWhile), new IrWhile(new IrConst(IrType.Bool, 1), body)),
      (typeof(IrDoWhile), new IrDoWhile(body, new IrConst(IrType.Bool, 0))),
      (typeof(IrFor), new IrFor(new IrConst(IrType.Bool, 1), body, new IrBlock([])) { PerIteration = [x] }),
      (typeof(IrSwitch), new IrSwitch(I(1), [new IrSwitchSection([1, 2], false, body), new IrSwitchSection([], true, new IrBlock([]))])),
      (typeof(IrBreak), new IrBreak()),
      (typeof(IrContinue), new IrContinue()),
      (typeof(IrReturn), new IrReturn(I(1))),
      (typeof(IrGlobalAssign), new IrGlobalAssign(global, I(1))),
      (typeof(IrThrow), new IrThrow(new IrNull(boxType))),
      (typeof(IrRethrow), new IrRethrow()),
      (typeof(IrTry), new IrTry(body, [new IrCatch(IrExceptionClass.Exception, new IrLocal("e", IrExceptionClass.Reference), new IrConst(IrType.Bool, 1), new IrBlock([new IrRethrow()]))], new IrBlock([]))),
      (typeof(IrUsing), new IrUsing(new IrLocal("q", boxType), new IrNull(boxType), dispose, body) { IsDeclaration = true }),
      (typeof(IrMonitor), new IrMonitor(new IrNull(boxType), body)),
      (typeof(IrForEachCollection), new IrForEachCollection(new IrCollection(IrCollectionOp.ListNew, list, []), EnumerationMode.Checked, x, null, body)),
      (typeof(IrYield), new IrYield(I(1))),
      (typeof(IrYieldBreak), new IrYieldBreak()),
      (typeof(IrYieldFrom), new IrYieldFrom(new IrArraySequence(array))),
      (typeof(IrForEachSequence), new IrForEachSequence(x, new IrArraySequence(array), body)),
      (typeof(IrRefStore), new IrRefStore(reference, I(1))),
      (typeof(IrAlternativeStmt), new IrAlternativeStmt(body, new IrBlock([new IrContinue()])))
    ];
  }

  /// <summary>Equivalence (test design 8): the samples hold one node of every kind the IR assembly defines, so a new kind fails here until it has a form.</summary>
  [Test]
  public void TheSamples_HoldEveryNodeKind() {
    var kinds = typeof(IrExpr).Assembly.GetTypes()
      .Where(type => type is { IsAbstract: false, IsClass: true } && (type.IsSubclassOf(typeof(IrExpr)) || type.IsSubclassOf(typeof(IrStmt))))
      .Select(type => type.Name);
    Assert.That(Samples().Select(sample => sample.Kind.Name), Is.EquivalentTo(kinds));
  }

  /// <summary>Equivalence (test design 8): every kind prints, and no two kinds print alike.</summary>
  [Test]
  public void EveryNodeKind_HasItsOwnForm() {
    var texts = Samples().Select(sample => (sample.Kind, Text: IrPrinter.Print(Holding(sample.Statement)))).ToList();
    Assert.That(texts.Select(entry => entry.Text), Is.Unique);
    // The round trip writes what the format keeps; the printer writes the same text of the module read back.
    foreach (var (kind, text) in texts)
      Assert.That(text, Does.StartWith("module M\n"), kind.Name);
  }

  /// <summary>Happy path (test design 1): a whole module, every function of it, the unions spelled as the IR spells them.</summary>
  [Test]
  public void AWholeModule_PrintsEveryFunction() {
    var module = UnionCases.Module();
    var text = IrPrinter.Print(module);
    foreach (var function in module.Functions)
      Assert.That(text, Does.Contain($"\nfunction {function.Name}("), function.Name);

    Assert.That(text, Does.Contain(UnionCases.NumberOrText.ToString()));
    Assert.That(text, Does.Not.Contain("\r"));
    Assert.That(text, Does.Not.Contain("Polypiler."), "no type name of a record's ToString");
  }

  /// <summary>Equivalence: a module read back from the module format prints as the module written.</summary>
  [Test]
  public void AModuleReadBack_PrintsAlike() {
    foreach (var module in new[] { UnionCases.Module(), ShapeCases.Module() })
      Assert.That(IrPrinter.Print(IrModuleFormat.Read(IrModuleFormat.Write(module))), Is.EqualTo(IrPrinter.Print(module)), module.Name);
  }

  /// <summary>A volatile field and a volatile global print the mark (#2362); plain ones print as before.</summary>
  [Test]
  public void VolatileMarks_Print() {
    var box = new IrClassType("Box");
    box.Define([new IrField("flag", IrType.Bool, false) { IsVolatile = true }, new IrField("n", _i32, false)]);
    var text = IrPrinter.Print(new IrModule("M", []) {
      Types = [box],
      Globals = [new IrGlobal("count", _i32, I(0)) { IsVolatile = true }, new IrGlobal("plain", _i32, I(0))]
    });
    Assert.That(text, Does.Contain("field flag: bool Public volatile\n"));
    Assert.That(text, Does.Contain("field n: i32 Public\n"));
    Assert.That(text, Does.Contain("global @count: i32 Mutable Public volatile = Const[i32 0]\n"));
    Assert.That(text, Does.Contain("global @plain: i32 Mutable Public = Const[i32 0]\n"));
  }

  /// <summary>Exception (test design 3): a node of a kind the printer has no form for names its kind.</summary>
  [Test]
  public void AnUnknownExpression_IsUnreachable() {
    var thrown = Assert.Throws<UnreachableException>(() => IrPrinter.Print(Holding(new IrExprStmt(new Stranger()))));
    Assert.That(thrown!.Message, Does.Contain(nameof(Stranger)));
  }

  /// <summary>Exception: a statement of a kind the printer has no form for names its kind.</summary>
  [Test]
  public void AnUnknownStatement_IsUnreachable() {
    var thrown = Assert.Throws<UnreachableException>(() => IrPrinter.Print(Holding(new StrangeStatement())));
    Assert.That(thrown!.Message, Does.Contain(nameof(StrangeStatement)));
  }

  /// <summary>Exception: a module of no module is refused.</summary>
  [Test]
  public void NoModule_IsRefused() => Assert.Throws<ArgumentNullException>(() => IrPrinter.Print(null!));

  /// <summary>Boundary (test design 5): an empty module is its header only.</summary>
  [Test]
  public void AnEmptyModule_IsItsHeader() => Assert.That(IrPrinter.Print(new IrModule("Empty", [])), Is.EqualTo("module Empty\naliasing Bytes\n"));

  /// <summary>Boundary (test design 6): NaN, -0, +Infinity and 2^53 + 1 as a double each print their own bits.</summary>
  [Test]
  public void Doubles_PrintTheirBits() {
    var values = new[] { double.NaN, -0.0, 0.0, double.PositiveInfinity, 9007199254740993.0, 1.5 };
    var texts = values.Select(value => IrPrinter.Print(Holding(new IrExprStmt(new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)))))).ToList();
    Assert.That(texts, Is.Unique);
    Assert.That(texts[1], Does.Contain("Const[f64 -0 0x8000000000000000]"));
    Assert.That(texts[5], Does.Contain("Const[f64 1.5 0x3FF8000000000000]"));
    var single = IrPrinter.Print(Holding(new IrExprStmt(new IrConst(IrType.F32, BitConverter.SingleToInt32Bits(-2.5f)))));
    Assert.That(single, Does.Contain("Const[f32 -2.5 0xC0200000]"));
  }

  /// <summary>Boundary: the integers at the ends of their range, a u64 unsigned, and the truth values.</summary>
  [TestCase("i64", long.MinValue, "Const[i64 -9223372036854775808]")]
  [TestCase("u64", -1L, "Const[u64 18446744073709551615]")]
  [TestCase("bool", 1L, "Const[bool true]")]
  [TestCase("bool", 0L, "Const[bool false]")]
  public void Integers_PrintExactly(string type, long value, string expected) {
    var irType = type switch { "i64" => IrType.I64, "u64" => IrType.U64, _ => IrType.Bool };
    Assert.That(IrPrinter.Print(Holding(new IrExprStmt(new IrConst(irType, value)))), Does.Contain(expected));
  }

  /// <summary>Boundary (test design 7): 200 nested blocks print without a stack overflow, each two spaces further in.</summary>
  [Test]
  public void DeepNesting_IsIndentedExactly() {
    IrStmt nested = new IrBreak();
    for (var depth = 0; depth < 200; ++depth)
      nested = new IrBlock([nested]);

    var lines = IrPrinter.Print(Holding(nested)).Split('\n');
    var first = Array.IndexOf(lines, "  block");
    for (var depth = 0; depth < 200; ++depth)
      Assert.That(lines[first + depth], Is.EqualTo(new string(' ', 2 + depth * 2) + "block"));

    Assert.That(lines[first + 200], Is.EqualTo(new string(' ', 2 + 200 * 2) + "break"));
  }

  /// <summary>Equivalence (test design 9): the text is the same on every thread.</summary>
  [Test]
  public void TheText_IsTheSameOnEveryThread() {
    var expected = IrPrinter.Print(UnionCases.Module());
    var texts = new string[8];
    Parallel.For(0, texts.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index => texts[index] = IrPrinter.Print(UnionCases.Module()));
    Assert.That(texts, Is.All.EqualTo(expected));
  }

  /// <summary>Equivalence (test design 10): a constant changed in one function changes only that function's lines.</summary>
  [Test]
  public void AChangeOfOneFunction_ChangesOnlyItsLines() {
    IrModule Module(long value) => new("M", [
      new IrFunction("Before", true, _i32, [], [], new IrBlock([new IrReturn(I(1))])),
      new IrFunction("Make", true, _i32, [], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, I(value), I(2)))])),
      new IrFunction("After", true, _i32, [], [], new IrBlock([new IrReturn(new IrCall("Make", _i32, []))]))
    ]);
    var before = IrPrinter.Print(Module(5)).Split('\n');
    var after = IrPrinter.Print(Module(6)).Split('\n');
    Assert.That(after, Has.Length.EqualTo(before.Length));
    var changed = Enumerable.Range(0, before.Length).Where(line => before[line] != after[line]).ToList();
    Assert.That(changed, Has.Count.EqualTo(1));
    Assert.That(before[changed[0]], Is.EqualTo("  return Binary[Add i32](Const[i32 5], Const[i32 2])"));
    Assert.That(before[changed[0] - 1], Is.EqualTo("function Make() -> i32 public"));
  }

  /// <summary>Happy path: the declarations, constants, globals and foreign functions of a module, each in the module's order.</summary>
  [Test]
  public void TheDeclarations_PrintInTheModulesOrder() {
    var color = new IrEnumType("Color", IrType.U8, [new IrEnumMember("Red", 1), new IrEnumMember("Blue", 2)]);
    var shape = new IrInterfaceType("IShape");
    var area = new IrMethod("Area", "IShape.Area", false) { Dispatch = IrDispatch.Abstract };
    shape.DefineMembers([area], [new IrProperty("Area", IrType.F64) { Getter = area }], []);
    var square = new IrClassType("Square") { IsSealed = true };
    square.Define([new IrField("side", IrType.F64, true)]);
    square.Inherit(null, [shape]);
    var count = new IrGlobal("count", _i32, I(0)) { Mutability = IrGlobalMutability.Mutable };
    square.DefineMembers([new IrConstructor("Square..ctor")], [new IrMethod("Area", "Square.Area", false) { Implements = [area] }], [], [count]);
    var table = new IrModuleConst("Table", IrType.Array(IrType.U8), [1, 255]);
    var foreign = new IrForeignFunction("puts", true, "libc", _i32, [new IrForeignParameter("s", IrType.String, IrMarshal.Blittable)]);
    var module = new IrModule("M", [new IrFunction("Main", true, IrType.Void, [], [], new IrBlock([]))], [table]) {
      Types = [color, shape, square], Globals = [count], ForeignFunctions = [foreign], Caveats = ["careful"], Initializer = "Main", DynamicSemantics = "javascript"
    };
    var text = IrPrinter.Print(module);
    string[] order = ["module M", "caveat \"careful\"", "semantics javascript", "initializer Main", "enum Color: u8", "  member Red = 1", "interface IShape Public",
      "  method Area = IShape.Area Public Method Abstract", "  property Area: f64 Public get IShape.Area", "class Square Public sealed", "  implements IShape",
      "  field side: f64 Public readonly", "  constructor Square..ctor Public", "  static @count", "const #Table: u8[]", "  values [1, 255]",
      "global @count: i32 Mutable Public = Const[i32 0]", "foreign puts(s: str", "function Main() -> void public"];
    var at = 0;
    foreach (var expected in order) {
      var found = text.IndexOf(expected, at, StringComparison.Ordinal);
      Assert.That(found, Is.GreaterThanOrEqualTo(0), $"'{expected}' after position {at} in\n{text}");
      at = found + expected.Length;
    }
  }

  /// <summary>Happy path: an instantiation names its template, and the template is written once after the functions.</summary>
  [Test]
  public void ATemplate_IsWrittenOnce() {
    var given = new IrLocal("a", _i32);
    var template = new IrGenericTemplate(new IrFunction("Id", true, _i32, [given], [], new IrBlock([new IrReturn(new IrLocalRef(given))])), [_i32]) {
      Calls = new Dictionary<string, IrGenericCall> { ["Z"] = new("Z", []), ["A"] = new("A", [_i32]) }
    };
    IrFunction Instance(string name) => new(name, false, _i32, [given], [], new IrBlock([new IrReturn(new IrLocalRef(given))])) {
      Origin = new IrGenericOrigin("Id", ["T"], [_i32], [new IrGenericConstraint("T", IrGenericConstraintKind.Struct)]) { Template = template }
    };
    var text = IrPrinter.Print(new IrModule("M", [Instance("Id<i32>"), Instance("Id<u8>")]));
    Assert.That(text.Split("\ntemplate Id [i32]\n").Length, Is.EqualTo(2));
    Assert.That(text, Does.Contain("  origin Id<T> = <i32>\n    constraint T Struct\n    template Id\n"));
    Assert.That(text.IndexOf("calls A = A<i32>", StringComparison.Ordinal), Is.LessThan(text.IndexOf("calls Z = Z<>", StringComparison.Ordinal)));
  }

  /// <summary>A kind of expression the printer has no form for.</summary>
  private sealed record Stranger() : IrExpr(IrType.I32);

  /// <summary>A kind of statement the printer has no form for.</summary>
  private sealed record StrangeStatement : IrStmt;

}
