using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Cursors in Go (#4454), the iterators <c>next</c> steps, and the exception classes that record a built-in (#4455).
/// <c>be-go-cursors.feature</c> compares what the packages compute with CPython.
/// </summary>
[TestFixture]
public sealed class CursorTests {

  private static readonly IrType Numbers = IrType.Sequence(IrType.I32, false);

  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _c = L("c", IrType.Cursor(IrType.I32));
  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrFunction _up = Function("up", Numbers, [_n], new IrYield(R(_n)), new IrYield(I(2))) with { IsPublic = false };

  private static IrCall Up() => new("up", Numbers, [R(_n)]);

  private static IrCursor Step(IrCursorOp op, IrExpr subject) => IrCursors.Of(op, subject);

  private static IrModule Python(string source) {
    var imported = PythonFrontend.Import("source.py", source, new PythonImportOptions { Modules = _ => null });
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    return imported.Module!;
  }

  // Rows 3 and 6: an array needs no coroutine, in any profile.
  [Test]
  public void AnArray_IsSteppedByAnIndex([Values("go1.18", "go1.27")] string profile) {
    var text = Emit(new("M", [Function("f", IrType.I32, [_a],
      new IrDeclare(_c, Step(IrCursorOp.Open, new IrArraySequence(R(_a)))),
      new IrExprStmt(Step(IrCursorOp.MoveNext, R(_c))),
      new IrReturn(Step(IrCursorOp.Current, R(_c))))]), profile);
    Assert.That(text, Does.Contain("\tc := plyOpenSlice(a)\n\tc.moveNext()\n\treturn c.current\n").And.Not.Contain("iter"));
  }

  [Test]
  public void ACursorSetLater_IsDeclaredByItsType()
    => Assert.That(Emit(new("M", [Function("f", IrType.Bool, [_a, _n],
      new IrDeclare(_c, null),
      new IrIf(Bin(IrBinaryOp.Greater, R(_n), I(1)), Block(new IrAssign(_c, Step(IrCursorOp.Open, new IrArraySequence(R(_a))))), Block(new IrAssign(_c, Step(IrCursorOp.Open, Up())))),
      new IrReturn(Step(IrCursorOp.MoveNext, R(_c)))), _up])), Does.Contain("\tvar c *plyCursor[int32]\n").And.Contain("c = plyOpenSlice(a)").And.Contain("c = plyOpenCursor(up(n))").And.Contain("return c.moveNext()"));

  // Row 6: a generator is a coroutine, which Go has from 1.23 on.
  [TestCase("go1.18", false)]
  [TestCase("go1.22", false)]
  [TestCase("go1.23", true)]
  public void AGenerator_IsACoroutine(string profile, bool has) {
    var module = new IrModule("M", [Function("f", IrType.Bool, [_n], new IrDeclare(_c, Step(IrCursorOp.Open, Up())), new IrReturn(Step(IrCursorOp.MoveNext, R(_c)))), _up]);
    var problems = GoEmitter.Check(module, GoProfile.Parse(profile)).Select(problem => problem.ToString()).ToList();
    if (!has) {
      Assert.That(problems, Has.One.Items.And.All.Contain("PLY2151").And.All.Contain("a stateful iterator of a sequence that is no array"));
      return;
    }

    Assert.That(problems, Is.Empty);
    Assert.That(Emit(module, profile), Does.Contain("\tc := plyOpenCursor(up(n))\n").And.Contain("iter.Pull(s)").And.Not.Contain("plySinglePass"));
  }

  // Row 5: a generator object that is stepped and looped over is its cursor.
  [Test]
  public void AGeneratorObjectThatIsStepped_IsHeldAsItsCursor() {
    var g = L("g", Numbers);
    var text = Emit(new("M", [Function("f", IrType.I32, [_n],
      new IrDeclare(g, Up()),
      new IrExprStmt(Step(IrCursorOp.MoveNext, Step(IrCursorOp.Open, R(g)))),
      new IrForEachSequence(_x, R(g), Block(new IrAssign(_n, R(_x)))),
      new IrReturn(R(_n))), _up]));
    Assert.That(text, Does.Contain("\tg := plyOpenCursor(up(n))\n\tg.moveNext()\n\tfor x := range plyRemaining(g) {\n").And.Contain("\t\tdefer c.stop()\n").And.Not.Contain("plySinglePass"));
  }

  [Test]
  public void AChoiceOfGeneratorObjects_OpensEach() {
    var g = L("g", Numbers);
    var text = Emit(new("M", [Function("f", IrType.Bool, [_n],
      new IrDeclare(g, null),
      new IrAssign(g, new IrConditional(Bin(IrBinaryOp.Greater, R(_n), I(1)), Up(), new IrCall("up", Numbers, [I(7)]))),
      new IrReturn(Step(IrCursorOp.MoveNext, Step(IrCursorOp.Open, R(g))))), _up]));
    Assert.That(text, Does.Contain("var g *plyCursor[int32]").And.Contain("g = plyOpenCursor(up(n))").And.Contain("g = plyOpenCursor(up(7))").And.Contain("return g.moveNext()"));
  }

  [Test]
  public void AGeneratorObjectOfACaller_StaysASequence() {
    var g = L("g", Numbers);
    Assert.That(Emit(new("M", [Function("f", IrType.Bool, [g], new IrReturn(Step(IrCursorOp.MoveNext, Step(IrCursorOp.Open, R(g)))))])),
      Does.Contain("func F(g iter.Seq[int32]) bool {\n\treturn plyOpenCursor(g).moveNext()\n"));
  }

  // Row 4: any code runs while a cursor stays open.
  [TestCase("a.append(n)", "i < int32(len(*list))", TestName = "Go cursor: a list that grows beside it")]
  [TestCase("grow(a)", "i < int32(len(*list))", TestName = "Go cursor: a list a function grows beside it")]
  [TestCase("pass", "range *list", TestName = "Go cursor: a list nothing changes")]
  public void AListUnderACursor_IsReadAsItIs(string between, string loop) {
    var grow = between == "grow(a)" ? "def grow(a: list[int]) -> None:\n    a.append(1)\n" : "";
    var text = Emit(Python($"{grow}def f(n: int) -> int:\n    a = [1, n]\n    it = iter(a)\n    s = next(it)\n    {between}\n    return s + next(it) + next(it, 5)\n"));
    Assert.That(text.Split("func pyListIterator")[1].Split("\n}\n")[0], Does.Contain(loop));
  }

  // #4455: a class that records a built-in is a class of the package.
  [TestCase("def f(n: int) -> int:\n    if n > 1:\n        raise StopIteration('over')\n    return n\n", "StopIteration")]
  [TestCase("import struct\ndef f(n: int) -> int:\n    return struct.unpack('<I', bytes([n, 1, 2, 3]))[0]\n", "StructError")]
  public void AnExceptionThatRecordsABuiltIn_IsAClass(string source, string name)
    => Assert.That(Emit(Python(source)), Does.Contain($"type {name} struct {{\n").And.Contain($") Error() string {{").And.Contain($"panic(New{name}("));

  [Test]
  public void AnExceptionOfTheLibrary_IsNone()
    => Assert.That(Emit(Python("def f(n: int) -> int:\n    raise ValueError('x')\n")), Does.Not.Contain("struct {"));

}
