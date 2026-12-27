using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The initializer of a module in Go (#2888): <c>func init()</c>, whatever the IR calls it, in every
/// profile; a name nothing else of the package has. The package is built and run in
/// <c>tests/features/lang/go/be-go-module-init.feature</c>.
/// </summary>
[TestFixture]
public sealed class ModuleInitializerTests {

  private static readonly IrGlobal _counter = new("Counter", IrType.I32, I(5));

  private static IrFunction Private(IrFunction function) => function with { IsPublic = false };

  private static IrModule Starting(string name, params IrStmt[] body)
    => new("M", [Private(Function(name, IrType.Void, [], body)), Function("Get", IrType.I32, [], new IrReturn(new IrGlobalRef(_counter)))]) { Globals = [_counter], Initializer = name };

  [TestCase("initialize", "go1.18")]
  [TestCase("initialize", "go1.27")]
  [TestCase("init", "go1.27")]
  [TestCase("<top>", "go1.27")]
  public void Initializer_IsFuncInit(string name, string profile) {
    var module = Starting(name, new IrGlobalAssign(_counter, Bin(IrBinaryOp.Multiply, new IrGlobalRef(_counter), I(3))));
    Assert.That(Problems(module, profile), Is.Empty);
    Assert.That(Emit(module, profile), Does.Contain("var counter int32 = 5\n").And.Contain("func init() {\n\tcounter = counter * 3\n}\n"));
  }

  [Test]
  public void Initializer_WithoutAStatement_IsAnEmptyInit()
    => Assert.That(Emit(Starting("initialize")), Does.Match(@"func init\(\) \{\n?\}\n"));

  /// <summary>Go runs every <c>func init</c> and lets nothing else have the name.</summary>
  [Test]
  public void AnythingElseNamedInit_TakesAnotherName() {
    var a = L("a", IrType.I32);
    var called = Private(Function("init", IrType.I32, [a], new IrReturn(R(a))));
    var calling = Function("F", IrType.I32, [a], new IrReturn(new IrCall("init", IrType.I32, [R(a)])));
    Assert.That(Emit(new IrModule("M", [called, calling])), Does.Contain("func init2(a int32) int32 {").And.Contain("return init2(a)").And.Not.Contain("func init("));

    var global = new IrGlobal("init", IrType.I32, I(1));
    var constant = new IrModuleConst("init_", IrType.U32, [2]);
    var both = new IrModule("M", [Function("F", IrType.I32, [], new IrReturn(new IrGlobalRef(global))), Function("Init", IrType.U32, [], new IrReturn(new IrConstRef(constant)))], [constant]) { Globals = [global] };
    Assert.That(Emit(both), Does.Contain("const init2 uint32 = 2").And.Contain("var init3 int32 = 1").And.Contain("func Init() uint32 {").And.Not.Contain("func init("));
  }

  /// <summary>What Go has no form for is refused in the initializer as in any function, by its own reason.</summary>
  [Test]
  public void AConstructOutsideTheSubset_IsStillRefused() {
    var type = IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion);
    var problems = Problems(Starting("initialize", new IrDeclare(L("same", IrType.Bool), new IrReferenceEquals(new IrCollection(IrCollectionOp.MapNew, type, []), new IrCollection(IrCollectionOp.MapNew, type, [])))));
    Assert.That(problems, Is.Not.Empty);
    Assert.That(problems.Any(problem => problem.Contains("PLY2170")), Is.False, string.Join("\n", problems));
  }

  private static readonly IrType _table = IrType.Array(IrType.I32);

  private static IrModule Global(IrType type, IrExpr value, params IrGlobal[] before) {
    var global = new IrGlobal("Table", type, value);
    return new("M", [Function("Get", type, [], new IrReturn(new IrGlobalRef(global)))]) { Globals = [.. before, global] };
  }

  /// <summary>The value of a choice that Go computes with an <c>if</c>: the statements stand in a function literal called where the variable is declared (#3095).</summary>
  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void AGlobal_WhoseValueNeedsStatements_IsTheResultOfAFunctionLiteral(string profile) {
    var module = Global(IrType.I32, new IrConditional(Bin(IrBinaryOp.Greater, new IrGlobalRef(_counter), I(3)), I(7), I(8)), _counter);
    Assert.That(Problems(module, profile), Is.Empty);
    Assert.That(Emit(module, profile), Does.Match(@"var counter int32 = 5\n\nvar table int32 = func\(\) int32 \{\n(\t.*\n)+\treturn \w+\n\}\(\)\n"));
  }

  /// <summary>A name inside the literal is none of the package's, so that it hides none (#3095).</summary>
  [Test]
  public void ANameInsideTheLiteral_IsNoneOfThePackage() {
    var taken = new IrGlobal("t", IrType.I32, I(4));
    var text = Emit(Global(IrType.I32, new IrConditional(Bin(IrBinaryOp.Greater, new IrGlobalRef(taken), I(3)), I(7), I(8)), taken));
    Assert.That(text, Does.Contain("var t int32 = 4").And.Not.Match(@"\n\t(var t |t := )"));
  }

  [Test]
  public void AGlobal_WhoseValueIsAnExpression_HasNoLiteral()
    => Assert.That(Emit(Global(_table, new IrNewArray(_table, I(4)))), Does.Contain("var table []int32 = make([]int32, 4)\n").And.Not.Contain("func()"));

  /// <summary>A global whose value Go has no form for is refused by the reason of the construct (#3095).</summary>
  [Test]
  public void AGlobal_WhoseValueGoHasNoFormFor_IsRefusedByItsOwnReason() {
    var half = Global(IrType.String, new IrConditional(Bin(IrBinaryOp.Greater, new IrGlobalRef(_counter), I(3)), new IrStrConst("\uD800"), new IrStrConst("b")), _counter);
    Assert.That(Problems(half), Has.Some.Contains("PLY2151").And.Some.Contains("lone surrogate").And.None.Contains("needs statements"));
  }

}
