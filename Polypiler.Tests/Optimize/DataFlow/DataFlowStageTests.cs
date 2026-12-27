using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.DataFlow;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize.DataFlow;

/// <summary>The DataFlow stage of the optimizer (#2212) and its first pass, O0603.</summary>
[TestFixture]
public sealed class DataFlowStageTests {

  /// <summary>A loop that carries <c>s</c>, which nothing reads after its update.</summary>
  private const string Dead = """
    public static class Snippet {
      public static int Count(int n) {
        int s = 0;
        int i = 0;
        while (i < n) {
          s = s + i;
          i = i + 1;
        }
        return i;
      }
      public static int Sum(int n) {
        int s = 0;
        for (int i = 0; i < n; i++) s = s + i;
        return s;
      }
      public static int Halve(int n) {
        int s = 1000;
        int i = 0;
        while (i < n) {
          s = s / (i + 1);
          i = i + 1;
        }
        return i;
      }
      public static int Plain(int a, int b) => a * b + 1;
    }
    """;

  private static IrModule Module() => PrototypeFixture.Import("Snippet.cs", Dead);

  private static IrFunction Function(IrModule module, string name) => module.Functions.Single(function => function.Name.EndsWith(name, StringComparison.Ordinal));

  private static OptimizationResult Optimize(IrModule module, Func<OptimizerOptions, OptimizerOptions>? change = null) {
    var options = new OptimizerOptions { Verify = true, Rules = new RuleTable([]), KeepAlternatives = true };
    return Optimizer.Run(module, change is null ? options : change(options));
  }

  /// <summary>The bytes of a function alone in a module: equal exactly when the trees are.</summary>
  private static byte[] Bytes(IrFunction function) => IrModuleFormat.Write(new IrModule("m", [function]));

  private static object? Call(IrModule module, string name, int argument) => IrInterpreter.Call(module, Function(module, name).Name, [argument]);

  [Test]
  public void ADeadBlockParameter_IsRemoved() {
    var module = Module();
    var result = Optimize(module);
    var count = Function(module, "Count").Name;
    Assert.That(result.Applications.Where(application => application.Id == O0603DeadBlockParameterRemoval.Id).Select(application => application.Function), Is.EqualTo(new[] { count }));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Single().Detail, Does.StartWith("parameter s"));
    Assert.That(Bytes(Function(result.Module, "Count")), Is.Not.EqualTo(Bytes(Function(module, "Count"))));
    foreach (var argument in new[] { -1, 0, 1, 7, 100 })
      Assert.That(Call(result.Module, "Count", argument), Is.EqualTo(Call(module, "Count", argument)), $"Count({argument})");
  }

  [Test]
  public void AFunctionNoPassChanged_KeepsItsTree() {
    var module = Module();
    var result = Optimize(module);
    foreach (var name in new[] { "Sum", "Halve", "Plain" })
      Assert.That(Bytes(Function(result.Module, name)), Is.EqualTo(Bytes(Function(module, name))), name);
  }

  [Test]
  public void OnlyTheFunctionsAPassWants_AreConverted() {
    var module = Module();
    Assert.That(Optimize(module).Converted, Is.EqualTo(new[] { "Count", "Sum", "Halve" }.Select(name => Function(module, name).Name)));
  }

  /// <summary>A trapping division reads <c>s</c>, so <c>s</c> is needed and stays.</summary>
  [Test]
  public void AParameterATrappingInstructionReads_Stays()
    => Assert.That(Optimize(Module()).Applications.Select(application => application.Function), Has.None.EndsWith("Halve"));

  [Test]
  public void TheSwitch_TurnsTheStageOff() {
    var module = Module();
    var result = Optimize(module, options => options with { Disabled = new HashSet<string> { O0603DeadBlockParameterRemoval.Id } });
    Assert.That(result.Converted, Is.Empty);
    Assert.That(result.Module.Functions.Select(Bytes), Is.EqualTo(module.Functions.Select(Bytes)));
  }

  [Test]
  public void AtOptNone_TheStageDoesNotRun() {
    var module = Module();
    var result = Optimize(module, options => options with { Level = OptimizationLevel.None });
    Assert.That((result.Converted, result.Applications), Is.EqualTo((Array.Empty<string>(), Array.Empty<RuleApplication>())));
    Assert.That(result.Module, Is.SameAs(module));
  }

  /// <summary>Row 4: a pass costs at least the size of the DIR; one unit less than that leaves the function as it is.</summary>
  [Test]
  public void AFunctionOverItsBudget_IsLeftAsItIsWithAStop() {
    var module = Module();
    var count = Function(module, "Count");
    var dir = TreeToDir.Convert(module, count, [])!;
    var floor = dir.ValueCount + dir.Blocks.Count;
    var over = Optimize(module, options => options with { Budget = new OptimizationBudget(0, floor - 1) });
    Assert.That(Bytes(Function(over.Module, "Count")), Is.EqualTo(Bytes(count)));
    Assert.That(over.Stops, Does.Contain(OptimizationStop.Budget(OptimizationStop.DataFlowStage, count.Name)));
    Assert.That(over.Stops.Single(stop => stop.Function == count.Name).ToString(), Does.Contain("stage 'dataflow'"));
    var at = Optimize(module, options => options with { Budget = new OptimizationBudget(0, floor) });
    Assert.That(at.Applications.Select(application => application.Function), Does.Contain(count.Name));
  }

  /// <summary>Row 3: a pass that leaves a use without a definition is PLY0353, named by the pass.</summary>
  [Test]
  public void APassThatBreaksDir_IsPly0353() {
    var exception = Assert.Throws<PassVerificationException>(() => Optimize(Module(), options => options with { DirPasses = [new Breaking()] }))!;
    Assert.That((exception.Pass, exception.Function), Is.EqualTo(("O0999", Function(Module(), "Count").Name)));
    Assert.That(exception.Problems, Has.Some.Contains("is not dominated by its definition"));
    Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0353"));
  }

  /// <summary>A pass that reports no change in detail is remarked by its name; one that changes nothing leaves the tree.</summary>
  [Test]
  public void APassWithoutDetail_IsRemarkedByItsName() {
    var module = Module();
    var result = Optimize(module, options => options with { DirPasses = [new Idle(), new Quiet()] });
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => (remark.Rule, remark.Detail)).Distinct(), Is.EqualTo(new[] { ("O0998", "quiet") }));
    Assert.That(result.Applications.Select(application => application.ToString()), Has.All.StartWith("O0998 quiet: '"));
  }

  [Test]
  public void AFunctionWithAnAlternative_IsLeftAlone() {
    var module = Module();
    var count = Function(module, "Count");
    var returned = (IrReturn)count.Body.Statements[^1];
    var marked = count with { Body = new IrBlock([.. count.Body.Statements.SkipLast(1), new IrReturn(new IrAlternative(returned.Value!, returned.Value!))]) };
    var changed = module with { Functions = [.. module.Functions.Select(function => function == count ? marked : function)] };
    var result = Optimize(changed, options => options with { KeepAlternatives = true });
    Assert.That(result.Converted, Has.None.EqualTo(count.Name));
  }

  [Test]
  public void TheRegistry_HasO0603InTheDataFlowStage() {
    Assert.That(PassRegistry.Core.Find(O0603DeadBlockParameterRemoval.Id), Is.EqualTo(new PassEntry(O0603DeadBlockParameterRemoval.Id, O0603DeadBlockParameterRemoval.Name, PassStage.DataFlow, PassKind.Optional)));
    Assert.That(PassStage.DataFlow, Is.GreaterThan(PassStage.Rules).And.LessThan(PassStage.ModulePasses));
  }

  [Test]
  public void TheContext_ChecksWhatItIsTold() {
    var module = Module();
    var context = new DirPassContext(module, "f");
    Assert.That(context.Module, Is.SameAs(module));
    Assert.Throws<ArgumentOutOfRangeException>(() => context.Spend(-1));
    Assert.Throws<ArgumentException>(() => context.Apply(""));
    Assert.Throws<ArgumentNullException>(() => _ = new DirPassContext(null!, "f"));
    Assert.Throws<ArgumentException>(() => _ = new DirPassContext(Module(), ""));
    context.Spend(3);
    context.Apply("x");
    Assert.That((context.Units, context.Applied, context.Function), Is.EqualTo((3L, new[] { "x" }, "f")));
  }

  /// <summary>O0603 on DIR text: the parameters of a loop nothing needs go, with the additions that only fed them; the entry's stay.</summary>
  [Test]
  public void O0603_RemovesTheUnneededParametersAndTheirComputations() {
    var function = DirText.Parse("""
      fn f(n: i32, unused: i32) -> i32 {
      entry: jump loop(0, 0, 0)
      loop(i: i32, s: i32, t: i32):
        c = lt.i32 i, n
        branch c, body(), exit()
      body():
        s2 = add.i32 s, t
        t2 = mul.i32 t, 3
        i2 = add.i32 i, 1
        jump loop(i2, s2, t2)
      exit(): return i
      }
      """);
    var context = new DirPassContext(Module(), "f");
    Assert.That(new O0603DeadBlockParameterRemoval().Run(function, context), Is.True);
    Assert.That(DirText.Print(function), Is.EqualTo("""
      fn f(n: i32, unused: i32) -> i32 {
      entry: jump loop(0)
      loop(i: i32):
        c = lt.i32 i, n
        branch c, body(), exit()
      body():
        i2 = add.i32 i, 1
        jump loop(i2)
      exit(): return i
      }
      """.ReplaceLineEndings("\n")));
    Assert.That(context.Applied, Is.EqualTo(new[] { "parameter t of block loop", "parameter s of block loop" }));
    Assert.That(context.Units, Is.GreaterThan(0));
    Assert.That(new O0603DeadBlockParameterRemoval().Run(function, context), Is.False, "nothing is left to remove");
  }

  /// <summary>What a pass may not drop: a checked operation, a trapping conversion, an operation of a non-scalar type, a call.</summary>
  [TestCase("x = add_checked.i32 s, 1", true)]
  [TestCase("x = div.i32 s, 2", true)]
  [TestCase("x = neg_checked.i32 s", true)]
  [TestCase("x = convert_trap.i64 s", true)]
  [TestCase("x = call.i32 @g(s)", true)]
  [TestCase("x = sub.i32 s, 1", false)]
  [TestCase("x = convert_wrap.i64 s", false)]
  public void O0603_KeepsWhatAnEffectReads(string instruction, bool stays) {
    var function = DirText.Parse($"fn f(n: i32) -> i32 {{\nentry: jump loop(0, 0)\nloop(i: i32, s: i32):\n  c = lt.i32 i, n\n  branch c, body(), exit()\nbody():\n  {instruction}\n  i2 = add.i32 i, 1\n  jump loop(i2, i2)\nexit(): return i\n}}");
    var removed = new O0603DeadBlockParameterRemoval().Run(function, new DirPassContext(Module(), "f"));
    Assert.That(removed, Is.Not.EqualTo(stays));
  }

  /// <summary>A function a pass wants but DIR cannot hold (a try, PLY4107) is not converted and keeps its tree.</summary>
  [Test]
  public void AFunctionDirCannotHold_KeepsItsTree() {
    var module = PrototypeFixture.Import("Snippet.cs", """
      public static class Snippet {
        public static int Guarded(int n) {
          int s = 0;
          int i = 0;
          while (i < n) { s = s + i; i = i + 1; }
          try { return 10 / n; } catch (System.DivideByZeroException) { return i; }
        }
      }
      """);
    var guarded = Function(module, "Guarded");
    Assert.That(new O0603DeadBlockParameterRemoval().Wants(guarded), Is.True);
    var result = Optimize(module);
    Assert.That(result.Converted, Is.Empty);
    Assert.That(Bytes(Function(result.Module, "Guarded")), Is.EqualTo(Bytes(guarded)));
  }

  /// <summary>
  /// O0603 on an arena the API built: a block without a terminator is skipped, an operation that makes or reads a
  /// string is not dropped, and an unnamed parameter and block are named by their handles.
  /// </summary>
  [Test]
  public void O0603_KeepsNonScalarOperations_AndNamesUnnamedValuesByTheirHandles() {
    var function = new DirFunction("f", IrType.I32, "entry");
    var loop = function.AddBlock();
    var kept = function.AddParameter(loop, IrType.I32);
    var dead = function.AddParameter(loop, IrType.I32);
    function.AddBlock("unfinished");
    var text = function.Append(loop, new DirConvert(IrConversion.Wrap), IrType.String, [kept]);
    var back = function.Append(loop, new DirConvert(IrConversion.Wrap), IrType.I32, [text]);
    var zero = function.Constant(IrType.I32, 0);
    function.SetTerminator(function.Entry, new DirJump(new DirEdge(loop, [zero, zero])));
    function.SetTerminator(loop, new DirReturn(zero));
    var context = new DirPassContext(Module(), "f");
    Assert.That(new O0603DeadBlockParameterRemoval().Run(function, context), Is.True);
    Assert.That(context.Applied, Is.EqualTo(new[] { $"parameter {dead} of block {loop}" }));
    Assert.That(function.ParametersOf(loop), Is.EqualTo(new[] { kept }));
    Assert.That(function.InstructionsOf(loop), Is.EqualTo(new[] { text, back }));
  }

  /// <summary>A pass that leaves a use of a parameter it took out of its block.</summary>
  private sealed class Breaking : IDirPass {

    public string Id => "O0999";

    public string Name => "breaking";

    public bool Wants(IrFunction function) => function.Name.EndsWith("Count", StringComparison.Ordinal);

    public bool Run(DirFunction function, DirPassContext context) {
      var block = function.Blocks.First(candidate => candidate != function.Entry && function.ParametersOf(candidate).Count > 0);
      function.RemoveParameter(block, 0);
      return true;
    }

  }

  /// <summary>A pass that wants every function and changes none.</summary>
  private sealed class Idle : IDirPass {

    public string Id => "O0997";

    public string Name => "idle";

    public bool Wants(IrFunction function) => true;

    public bool Run(DirFunction function, DirPassContext context) => false;

  }

  /// <summary>A pass that says it changed the function and reports nothing more.</summary>
  private sealed class Quiet : IDirPass {

    public string Id => "O0998";

    public string Name => "quiet";

    public bool Wants(IrFunction function) => function.Name.EndsWith("Plain", StringComparison.Ordinal);

    public bool Run(DirFunction function, DirPassContext context) => true;

  }

}
