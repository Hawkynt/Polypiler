using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Tests.DataFlow;

/// <summary>The DIR interpreter of #2207: control flow, traps, the step budget and the boundary.</summary>
[TestFixture]
public sealed class DirInterpreterTests {

  private static DirModule Module(params string[] texts) => new("m", Array.ConvertAll(texts, DirText.Parse));

  private static object? Run(string text, params object[] arguments)
    => Run(text, DirInterpreterOptions.Default, arguments);

  private static object? Run(string text, DirInterpreterOptions options, params object[] arguments) {
    var function = DirText.Parse(text);
    return DirInterpreter.Run(new DirModule("m", [function]), function.Name, arguments, options);
  }

  private const string Divide = "fn f(a: i32, b: i32) -> i32 {\nentry:\n  r = div.i32 a, b\n  return r\n}";

  private const string Endless = "fn f() {\nentry: jump loop()\nloop(): jump loop()\n}";

  /// <summary>Rows 1 and 4: the loop, also with no iteration.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 0)]
  [TestCase(10, 45)]
  public void TheSumLoop_ReturnsTheSum(int n, int expected)
    => Assert.That(Run(DirTextTests.Sum, n), Is.EqualTo(expected));

  /// <summary>Row 2: a division by zero traps as in the tree.</summary>
  [Test]
  public void ADivisionByZero_Traps()
    => Assert.That(() => Run(Divide, 7, 0), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.DivideByZero));

  /// <summary>Row 5: the one quotient an <c>i32</c> cannot hold traps as in the tree.</summary>
  [Test]
  public void MinValueByMinusOne_TrapsWithAnOverflow()
    => Assert.That(() => Run(Divide, int.MinValue, -1), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));

  /// <summary>Row 3: an endless loop ends at the budget with PLY4105.</summary>
  [Test]
  public void AnEndlessLoop_ExhaustsTheBudget() {
    var exception = Assert.Throws<DirException>(() => Run(Endless, new DirInterpreterOptions { MaxSteps = 1000 }));
    Assert.Multiple(() => {
      Assert.That(exception!.Diagnostic.Code, Is.EqualTo("PLY4105"));
      Assert.That(exception.Diagnostic.Message, Is.EqualTo("DIR interpreter step budget of 1000 exhausted in 'f'"));
    });
  }

  /// <summary>Each instruction and each terminator is one step: the loop with no pass takes four.</summary>
  [TestCase(4, false)]
  [TestCase(3, true)]
  [TestCase(0, true)]
  public void EveryInstructionAndTerminator_IsOneStep(long budget, bool exhausted) {
    var options = new DirInterpreterOptions { MaxSteps = budget };
    if (exhausted)
      Assert.That(() => Run(DirTextTests.Sum, options, 0), Throws.TypeOf<DirException>());
    else
      Assert.That(Run(DirTextTests.Sum, options, 0), Is.EqualTo(0));
  }

  /// <summary>The budget counts the steps of the callees, and names the function that runs when it is exhausted.</summary>
  [Test]
  public void TheBudget_CoversCalls() {
    var module = Module("fn f() {\nentry:\n  call @g()\n  return\n}", Endless.Replace("fn f(", "fn g(", StringComparison.Ordinal));
    var exception = Assert.Throws<DirException>(() => DirInterpreter.Run(module, "f", [], new DirInterpreterOptions { MaxSteps = 50 }));
    Assert.That(exception!.Diagnostic.Message, Does.EndWith("in 'g'"));
  }

  [Test]
  public void ANegativeBudget_IsRefused()
    => Assert.That(() => new DirInterpreterOptions { MaxSteps = -1 }, Throws.TypeOf<ArgumentOutOfRangeException>());

  [Test]
  public void TheDefaultBudget_IsTheTreeInterpreters()
    => Assert.That(DirInterpreterOptions.Default.MaxSteps, Is.EqualTo(Polypiler.Core.IR.Interpreter.InterpreterOptions.DefaultMaxSteps));

  [Test]
  public void ATrapTerminator_TrapsWithAnInvalidOperation()
    => Assert.That(() => Run("fn f() -> i32 {\nentry: trap\n}"), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.InvalidOperation));

  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> [a()]\na(): return\n}", TestName = "Resolved")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> unresolved\n}", TestName = "Unresolved")]
  public void AnIndirectJump_IsRefused(string text)
    => Assert.That(() => Run(text, 0UL), Throws.InvalidOperationException.With.Message.Contains("machine address"));

  [Test]
  public void ABlockWithoutATerminator_IsRefused() {
    var function = new DirFunction("f", IrType.Void);
    function.SetTerminator(function.Entry, new DirJump(new DirEdge(function.AddBlock("open"), [])));
    Assert.That(() => DirInterpreter.Run(new DirModule("m", [function]), "f", []), Throws.InvalidOperationException.With.Message.Contains("open of 'f' has no terminator"));
  }

  /// <summary>A recursion deeper than the stack of the thread is refused, not a crash of the process.</summary>
  [Test]
  public void ARecursionDeeperThanTheStack_IsRefused() {
    const string Down = "fn f(n: i64) -> i64 {\nentry:\n  c = le.i64 n, 0\n  branch c, done(), more()\ndone(): return 0\nmore():\n  m = sub.i64 n, 1\n  r = call.i64 @f(m)\n  return r\n}";
    Assert.That(() => Run(Down, new DirInterpreterOptions { MaxSteps = long.MaxValue }, 100_000_000L), Throws.TypeOf<InsufficientExecutionStackException>());
  }

  /// <summary>A new array has the length asked for, and its elements are zero until stored.</summary>
  [Test]
  public void ANewArray_HasItsLength() {
    const string Text = "fn f(n: i32) -> i32 {\nentry:\n  a = new_array.i64[] n\n  store_element a, 0, 7:i64\n  x = load_element.i64 a, 0\n  l = array_length.i32 a\n  y = convert_wrap.i32 x\n  r = add.i32 l, y\n  return r\n}";
    Assert.Multiple(() => {
      Assert.That(Run(Text, 3), Is.EqualTo(10));
      Assert.That(() => Run(Text, -1), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
    });
  }

  [Test]
  public void AFunctionOfNoValue_ReturnsNull()
    => Assert.That(Run("fn f() {\nentry: return\n}"), Is.Null);

  [Test]
  public void ACallOfAFunctionTheModuleDoesNotHave_IsRefused()
    => Assert.That(() => Run("fn f() {\nentry:\n  call @g()\n  return\n}"), Throws.InvalidOperationException.With.Message.Contains("'g'"));

  [Test]
  public void ACall_PassesItsArgumentsAndReturnsTheResult() {
    var module = Module("fn f(a: i32) -> i32 {\nentry:\n  x = call.i32 @g(a, 3:i32)\n  return x\n}", "fn g(a: i32, b: i32) -> i32 {\nentry:\n  r = sub.i32 a, b\n  return r\n}");
    Assert.That(DirInterpreter.Run(module, "f", [10]), Is.EqualTo(7));
  }

  /// <summary>A switch takes the edge of the label equal to the value, and passes the edge's arguments.</summary>
  [TestCase(1, 10)]
  [TestCase(-2, -2)]
  [TestCase(5, 0)]
  public void ASwitch_TakesTheEdgeOfItsLabel(int value, int expected)
    => Assert.That(Run("fn f(v: i32) -> i32 {\nentry: switch v, 1: one(), -2: two(v), default: other()\none(): return 10\ntwo(x: i32): return x\nother(): return 0\n}", value), Is.EqualTo(expected));

  /// <summary>A replaced use reads the replacement.</summary>
  [Test]
  public void AReplacedUse_ReadsTheReplacement() {
    var function = DirText.Parse("fn f(a: i32, b: i32) -> i32 {\nentry:\n  r = sub.i32 a, b\n  return r\n}");
    function.ReplaceUses(function.Parameters[1], function.Constant(IrType.I32, 1));
    Assert.That(DirInterpreter.Run(new DirModule("m", [function]), "f", [10, 4]), Is.EqualTo(9));
  }

  [Test]
  public void AnUnknownFunction_IsRefused()
    => Assert.That(() => DirInterpreter.Run(Module(Divide), "g", []), Throws.ArgumentException.With.Message.Contains("no function 'g'"));

  [Test]
  public void TheWrongNumberOfArguments_IsRefused()
    => Assert.That(() => DirInterpreter.Run(Module(Divide), "f", [1]), Throws.ArgumentException.With.Message.Contains("takes 2 arguments, not 1"));

  [Test]
  public void AnArgumentOfTheWrongType_IsRefused()
    => Assert.That(() => DirInterpreter.Run(Module(Divide), "f", [1L, 2]), Throws.ArgumentException);

  [Test]
  public void TheOperands_AreChecked() {
    Assert.Multiple(() => {
      Assert.That(() => DirInterpreter.Run(null!, "f", []), Throws.ArgumentNullException);
      Assert.That(() => DirInterpreter.Run(Module(Divide), null!, []), Throws.ArgumentNullException);
      Assert.That(() => DirInterpreter.Run(Module(Divide), "f", null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void AModule_FindsItsFunctionsByName() {
    var module = Module(Divide);
    Assert.Multiple(() => {
      Assert.That(module.Name, Is.EqualTo("m"));
      Assert.That(module.Functions, Has.Count.EqualTo(1));
      Assert.That(module.Find("f"), Is.SameAs(module.Functions[0]));
      Assert.That(module.Find("g"), Is.Null);
    });
  }

  [Test]
  public void AModuleWithTwoFunctionsOfOneName_IsRefused()
    => Assert.That(() => Module(Divide, Divide), Throws.ArgumentException.With.Message.Contains("two functions named 'f'"));

  [Test]
  public void AModuleOfNoName_IsRefused()
    => Assert.That(() => new DirModule("", []), Throws.ArgumentException);

  /// <summary>The shared semantics: one operation of the tree over variables.</summary>
  [Test]
  public void TheSharedSemantics_EvaluateOneTreeOperation() {
    var a = new IrLocal("a", IrType.I32);
    var b = new IrLocal("b", IrType.I32);
    var semantics = new IrInterpreter.Semantics();
    var sum = new IrBinary(IrBinaryOp.Add, new IrLocalRef(a), new IrLocalRef(b));
    Assert.Multiple(() => {
      Assert.That(semantics.Evaluate(sum, [a, b], [int.MaxValue + 0L, 1L]), Is.EqualTo((long)int.MinValue));
      Assert.That(() => semantics.Evaluate(sum, [a, b], [1L]), Throws.ArgumentException.With.Message.Contains("not 1"));
      Assert.That(IrInterpreter.Semantics.Constant(IrType.F64, BitConverter.DoubleToInt64Bits(1.5)), Is.EqualTo(1.5));
      Assert.That(IrInterpreter.Semantics.Accept(IrType.I32, 5), Is.EqualTo(5L));
      Assert.That(IrInterpreter.Semantics.Return(IrType.I32, 5L), Is.EqualTo(5));
      Assert.That(() => IrInterpreter.Semantics.Accept(IrType.I32, "5"), Throws.ArgumentException);
    });
  }

  [Test]
  public void TheSharedSemantics_ExecuteOneTreeStatement() {
    var array = new IrLocal("a", IrType.Array(IrType.I32));
    var cells = new int[] { 1, 2 };
    var accepted = IrInterpreter.Semantics.Accept(array.Type, cells);
    new IrInterpreter.Semantics().Execute(new IrStore(new IrLocalRef(array), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 9)), [array], [accepted]);
    Assert.That(cells, Is.EqualTo(new[] { 1, 9 }));
  }

}
