using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A place that is given its own value is no statement of the C++ (#4870). The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-compound-assignments.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppIdleAssignmentTests {

  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.I32);
  private static readonly IrAssign _idle = new(_x, R(_x));
  private static readonly IrAssign _step = new(_x, Bin(IrBinaryOp.Xor, R(_x), I(5)));

  private static IrModule Module(params IrStmt[] body) => new("M", [Function("f", IrType.I32, [_x, _y], [.. body, new IrReturn(R(_x))])]);

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static string Ran(IrModule module, int x, int y) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, x), IrValue.Of(IrType.I32, y)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module without such assignments, which gives the same values.</summary>
  private static IrModule Checked(IrModule module) {
    var changed = CppIdleAssignments.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(changed)), Is.Empty);
    foreach (var (x, y) in new[] { (0, 0), (1, 2), (7, -1) })
      Assert.That(Ran(changed, x, y), Is.EqualTo(Ran(module, x, y)), $"f({x}, {y})");
    return changed;
  }

  private static IrExpr Less => Bin(IrBinaryOp.Less, R(_x), R(_y));

  [Test]
  public void AVariableGivenItself_IsNoStatement() {
    var module = Module(_step, _idle, _step);
    Assert.That(Checked(module).Functions[0].Body.Statements, Has.Count.EqualTo(3));
    Assert.That(Emitted(module), Does.Not.Contain("x = x;").And.Contain("  x ^= 5;\n  x ^= 5;\n"));
  }

  [Test]
  public void AModuleWithoutOne_StaysAsItIs() {
    var module = Module(_step, new IrAssign(_x, R(_y)));
    Assert.That(CppIdleAssignments.Run(module), Is.SameAs(module));
    Assert.That(Emitted(module), Does.Contain("  x = y;\n"));
  }

  [Test]
  public void OnlyTheFunctionWithOne_IsRebuilt() {
    var other = Function("g", IrType.I32, [_x], new IrReturn(R(_x)));
    var module = Module(_idle) with { Functions = [Module(_idle).Functions[0], other] };
    Assert.That(CppIdleAssignments.Run(module).Functions[1], Is.SameAs(other));
  }

  [Test]
  public void AChoiceOfNothingElse_GoesWithIt() {
    Assert.That(Checked(Module(new IrIf(Less, Block(_idle), null))).Functions[0].Body.Statements, Has.Count.EqualTo(1));
    Assert.That(Checked(Module(new IrIf(Less, Block(_idle), Block(_idle)))).Functions[0].Body.Statements, Has.Count.EqualTo(1));
  }

  [Test]
  public void AChoiceWithSomethingLeft_Stays() {
    Assert.That(Emitted(Checked(Module(new IrIf(Less, Block(_idle), Block(_step))))), Does.Contain("if (!(x < y)) {\n    x ^= 5;\n  }\n"), "the other branch alone");
    Assert.That(Emitted(Checked(Module(new IrIf(Less, Block(_step), Block(_idle))))), Does.Contain("if (x < y) {\n    x ^= 5;\n  }\n"));
    Assert.That(Emitted(Checked(Module(new IrIf(Less, Block(_idle, _step), null)))), Does.Contain("if (x < y) {\n    x ^= 5;\n  }\n"));
  }

  /// <summary>x / y traps for 0, so the test stays; a choice that was empty before is not looked at.</summary>
  [Test]
  public void AConditionThatMayTrap_IsStillEvaluated() {
    var divided = Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, R(_x), R(_y)), I(1));
    Assert.That(Checked(Module(new IrIf(divided, Block(_idle), null))).Functions[0].Body.Statements[0], Is.InstanceOf<IrIf>());
    Assert.That(Checked(Module(_idle, new IrIf(Less, Block(), null))).Functions[0].Body.Statements[0], Is.InstanceOf<IrIf>());
  }

  [Test]
  public void OneInALoop_IsLeftOut()
    => Assert.That(Emitted(Checked(Module(new IrWhile(Bin(IrBinaryOp.Less, R(_x), I(3)), Block(_idle, new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), I(1)))))))), Does.Not.Contain("x = x;"));

  /// <summary>A closure takes with it only what it still names.</summary>
  [Test]
  public void OneInAClosure_IsLeftOut() {
    var (held, made) = (L("h", IrType.I32), L("g", IrType.Function(new IrFunctionType([], IrType.I32))));
    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrAssign(held, R(held)), new IrReturn(I(4))));
    var module = Module(new IrDeclare(held, R(_y)), new IrDeclare(made, lambda));
    Assert.That(lambda.Captures, Is.EqualTo(new[] { held }));
    var changed = Checked(module);
    Assert.That(IrTree.Nodes(changed.Functions[0].Body).OfType<IrLambda>().Single().Captures, Is.Empty);
  }

  [TestCase(false)]
  [TestCase(true)]
  public void AVariableOfTheModule_IsLeftOutUnlessItIsVolatile(bool isVolatile) {
    var (global, other) = (new IrGlobal("state", IrType.I32, I(1)) { IsVolatile = isVolatile }, new IrGlobal("other", IrType.I32, I(2)));
    var module = Module(new IrGlobalAssign(global, new IrGlobalRef(global)), new IrGlobalAssign(global, new IrGlobalRef(other))) with { Globals = [global, other] };
    Assert.That(Checked(module).Functions[0].Body.Statements, Has.Count.EqualTo(isVolatile ? 3 : 2));
  }

  [Test]
  public void AReferenceGivenItsOwnValue_IsLeftOut() {
    var module = Checked(ImportCSharp("public static class C { static void G(ref int r, ref int s) { r = r; r = s; } public static int f(int x, int y) { G(ref x, ref y); return x; } }"));
    Assert.That(Emitted(module), Does.Not.Contain("r = r;").And.Contain("r = s;"));
  }

  /// <summary>The object of a method is there; another one may not be, so that its store may trap.</summary>
  [Test]
  public void AField_IsLeftOutOfTheObjectOfTheMethodAlone() {
    var text = Emitted(Checked(ImportCSharp("public class Cell { int v; public Cell(int v) { this.v = v; this.v = this.v; } public int Mix(Cell other) { this.v = this.v; other.v = other.v; this.v = other.v; return this.v; } } public static class C { public static int f(int x, int y) => new Cell(x).Mix(new Cell(y)); }")));
    Assert.That(text, Does.Not.Match(@"this->v = this->v;"));
    Assert.That(text, Does.Match(@"this->v = .*other.*v;"));
    Assert.That(text, Does.Match(@"other\S*v = .*other.*v;"));
  }

  /// <summary>A store to a volatile field releases, so it is made whatever it stores.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AFieldOfTheObject_IsLeftOutUnlessItIsVolatile(bool isVolatile) {
    var field = new IrField("w", IrType.I32, false) { IsVolatile = isVolatile };
    var cell = new IrClassType("Cell");
    cell.Define([field]);
    var self = L("self", IrType.Object(cell));
    var keep = Function("keep", IrType.Void, [self], new IrFieldStore(R(self), field, new IrFieldLoad(R(self), field)));
    cell.DefineMembers([new IrConstructor("make")], [new IrMethod("keep", "keep", false)], [], []);
    var module = Module(_step);
    module = module with { Types = [cell], Functions = [.. module.Functions, Function("make", IrType.Void, [self]), keep] };
    Assert.That(Checked(module).Functions.Single(function => function.Name == "keep").Body.Statements, Has.Count.EqualTo(isVolatile ? 1 : 0));
  }

  [Test]
  public void AnElement_KeepsItsStore() {
    var module = Checked(ImportCSharp("public static class C { public static int f(int x, int y) { var a = new int[2]; a[x] = a[x]; return a[1]; } }"));
    Assert.That(Ran(module, 7, 0), Does.Contain("Trap"));
    Assert.That(IrBodies.Statements(module.Functions.Single(function => function.Name.EndsWith('f')).Body).OfType<IrStore>(), Is.Not.Empty);
  }

}
