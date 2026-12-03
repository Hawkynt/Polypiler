using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.IR.Intrinsics;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR.Interpreter;

/// <summary>The reference interpreter's run (#119): outcomes, budgets, probes, the trace, externals and evaluators, one test per row of the issue's test design.</summary>
[TestFixture]
public sealed class InterpreterTests {

  private const string Interop = "System.Runtime.InteropServices.";

  private static readonly IrModule Module = Snippet(
    "public static uint Pick(bool c, uint a, uint b) { uint r; if (c) r = a; else r = b; return r; }"
    + " public static uint Outer() => Pick(true, 10, 20);"
    + " public static void Spin() { while (true) { } }"
    + " public static int Down(int n) => n == 0 ? 0 : Down(n - 1);"
    + " public static int Div(int a, int b) => a / b;"
    + " public static int Guarded(int a) { try { return Div(a, 0); } catch (System.DivideByZeroException) { return -1; } }"
    + " public static int Thrower() { throw new System.Exception(\"no\"); }"
    + " public static int Swap() { int x = 1, y = 2; int i = 0; while (true) { if (i == 1) return x; int t = x; x = y; y = t; i++; } }"
    + " public static int Switch(byte b) { switch (b) { case 0: return 1; case 255: return 2; default: return 3; } }"
    + " public static void Nothing() { }"
    + " public static int[] Array() => new int[3];"
    + " public static int Length(int[] a) => a.Length;"
    + " public static void Hello() { System.Console.WriteLine(\"hi\"); }"
    + " public static int Abs(int x) => System.Math.Abs(x);"
    + " public static int Lambda() { System.Func<int, int> f = x => x + 1; return f(2); }"
    + " public static void LambdaSpin() { System.Action f = () => { while (true) { } }; f(); }"
    + " public static long Counted(long n) { long s = 0; for (long i = 0; i < n; i++) s += i; return s; }"
    + $" [{Interop}DllImport(\"vic2\")] static extern void poke(ushort a, byte v);"
    + " public static void Poke() { poke(53280, 0); poke(53281, 6); }"
    + $" [{Interop}DllImport(\"m\")] static extern uint mystery();"
    + " public static uint Mystery() => mystery();"
    + $" [{Interop}DllImport(\"c\")] static extern int strlen(string s);"
    + " public static int StrLen() => strlen(\"abc\");"
    + $" public static int LastError() => {Interop}Marshal.GetLastPInvokeError();"
    + $" public static int LastSystemError() => {Interop}Marshal.GetLastWin32Error();");

  private static IrModule Snippet(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  private static IrValue U32(long value) => IrValue.Of(IrType.U32, value);

  private static IrValue I32(long value) => IrValue.Of(IrType.I32, value);

  private static ExecutionResult Run(string function, params IrValue[] arguments) => IrInterpreter.Run(Module, function, [.. arguments]);

  private static ExecutionResult Run(string function, InterpreterOptions options, params IrValue[] arguments) => IrInterpreter.Run(Module, function, [.. arguments], options);

  private static void AssertAborted(ExecutionResult result, string code, string message) {
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Aborted));
    Assert.That(result.Diagnostic!.Code, Is.EqualTo(code));
    Assert.That(result.Diagnostic.Message, Is.EqualTo(message));
    Assert.That(result.Value, Is.Null);
  }

  [TestCase(true, 10)]
  [TestCase(false, 20)]
  public void TheDiamond_ReturnsTheSelectedValue(bool condition, long expected) {
    var result = Run("Pick", IrValue.Of(condition), U32(10), U32(20));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(result.Value, Is.EqualTo(U32(expected)));
    // The call, the declaration, the if, the assignment and the return.
    Assert.That(result.Steps, Is.EqualTo(5));
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(result.At, Is.Null);
    Assert.That(result.Trap, Is.Null);
    Assert.That(result.RecordedValues, Is.Null);
  }

  [Test]
  public void ASwapThroughATemporary_ReadsTheOldValues() => Assert.That(Run("Swap").Value, Is.EqualTo(I32(2)));

  [Test]
  public void AnExternalCall_IsTracedThroughItsModel() {
    var model = new ExternalModel().Emitting("poke", "Device.Write", "vic2");
    var result = Run("Poke", new InterpreterOptions(Externals: model));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(result.Value, Is.Null);
    Assert.That(result.Trace.Select(effect => effect.ToString()), Is.EqualTo(new[] { "Device.Write:vic2 53280 0", "Device.Write:vic2 53281 6" }));
    Assert.That(result.Trace[0], Is.EqualTo(new EffectEvent("vic2", "Device.Write", "53280 0")));
  }

  [Test]
  public void AnEndlessLoop_EndsAtTheStepBudget() {
    var result = Run("Spin", new InterpreterOptions(MaxSteps: 1000));
    AssertAborted(result, "PLY0121", "step budget of 1000 exceeded in '@Spin'");
    Assert.That(result.Steps, Is.EqualTo(1000));
    Assert.That(result.At, Is.EqualTo(new ExecutionPoint("Spin", Module.Functions.Single(function => function.Name == "Spin").Body.Statements[0])));
  }

  [Test]
  public void AnEndlessLoopOfALambda_NamesTheLambda()
    => AssertAborted(Run("LambdaSpin", new InterpreterOptions(MaxSteps: 50)), "PLY0121", "step budget of 50 exceeded in '@<lambda>'");

  [Test]
  public void AnUnmodelledExternal_Aborts() {
    var result = Run("Mystery");
    AssertAborted(result, "PLY0123", "external '@mystery' has no model");
    Assert.That(result.Trace, Is.Empty);
    Assert.That(result.At!.Function, Is.EqualTo("Mystery"));
  }

  [Test]
  public void AModelThatDoesNotCoverTheExternal_Aborts()
    => AssertAborted(Run("Mystery", new InterpreterOptions(Externals: new ExternalModel().Emitting("poke", "Device.Write", "vic2"))), "PLY0123", "external '@mystery' has no model");

  [Test]
  public void AModelledExternal_GivesItsValue() {
    var model = new ExternalModel().On("mystery", call => {
      Assert.That(call.Function.Name, Is.EqualTo("mystery"));
      Assert.That(call.Arguments, Is.Empty);
      return U32(42);
    });
    Assert.That(Run("Mystery", new InterpreterOptions(Externals: model)).Value, Is.EqualTo(U32(42)));
  }

  [TestCase(null, "nothing")]
  [TestCase(7L, "i32 7")]
  public void AModelThatGivesAValueOfAnotherType_Aborts(long? value, string got) {
    var model = new ExternalModel().On("mystery", _ => value is { } number ? I32(number) : null);
    AssertAborted(Run("Mystery", new InterpreterOptions(Externals: model)), "PLY0123", $"the model of external '@mystery' gave {got}, not a value of u32");
  }

  [Test]
  public void AModelThatGivesAVoidExternalAValue_Aborts() {
    var model = new ExternalModel().On("poke", _ => U32(1));
    AssertAborted(Run("Poke", new InterpreterOptions(Externals: model)), "PLY0123", "the model of external '@poke' gave u32 1, not a value of void");
  }

  [Test]
  public void AnExternalOfAStringParameter_HasNoModel() {
    var model = new ExternalModel().On("strlen", _ => I32(3));
    AssertAborted(Run("StrLen", new InterpreterOptions(Externals: model)), "PLY0123", "external '@strlen' has no model");
  }

  [TestCase("LastError", "Marshal.GetLastPInvokeError")]
  [TestCase("LastSystemError", "Marshal.GetLastWin32Error")]
  public void TheLastErrorOfAForeignCall_HasNoModel(string function, string external)
    => AssertAborted(Run(function, new InterpreterOptions(Externals: new ExternalModel())), "PLY0123", $"external '@{external}' has no model");

  [Test]
  public void TheProbes_ReportFrameDepthAndAllocations() {
    var pick = Run("Pick", IrValue.Of(true), U32(10), U32(20));
    var outer = Run("Outer");
    Assert.That((pick.MaxFrameDepth, outer.MaxFrameDepth), Is.EqualTo((1, 2)));
    Assert.That((pick.Allocations, outer.Allocations), Is.EqualTo((0L, 0L)));
    Assert.That(outer.Value, Is.EqualTo(U32(10)));
  }

  [TestCase(0, 1)]
  [TestCase(1, 2)]
  [TestCase(4, 5)]
  public void TheFrameDepth_FollowsTheRecursion(int n, int depth) => Assert.That(Run("Down", I32(n)).MaxFrameDepth, Is.EqualTo(depth));

  [Test]
  public void ALambda_IsAFrameAndAnAllocation() {
    var result = Run("Lambda");
    Assert.That(result.Value, Is.EqualTo(I32(3)));
    Assert.That((result.MaxFrameDepth, result.Allocations), Is.EqualTo((2, 1L)));
  }

  [Test]
  public void AnArrayCreation_IsAnAllocation() {
    var module = Snippet("public static int F() { int[] a = new int[2]; int[] b = { 1, 2 }; var l = new System.Collections.Generic.List<int>(); return a.Length + b.Length + l.Count; }");
    var result = IrInterpreter.Run(module, "F", []);
    Assert.That(result.Value, Is.EqualTo(I32(4)));
    Assert.That(result.Allocations, Is.EqualTo(3));
  }

  [Test]
  public void ObjectsAndExceptions_AreAllocations() {
    var module = Snippet("public sealed class Box { public int V; } public static int F() { var b = new Box(); try { throw new System.Exception(\"x\"); } catch (System.Exception) { } return b.V; }");
    Assert.That(IrInterpreter.Run(module, "F", []).Allocations, Is.EqualTo(2));
  }

  [Test]
  public void TooFewArguments_AreRefused() {
    var result = Run("Pick", IrValue.Of(true), U32(10));
    AssertAborted(result, "PLY0122", "'@Pick' expects (bool, u32, u32), got (bool, u32)");
    Assert.That(result.Steps, Is.Zero);
    Assert.That(result.MaxFrameDepth, Is.Zero);
  }

  [Test]
  public void AnArgumentOfAnotherType_IsRefused()
    => AssertAborted(Run("Pick", IrValue.Of(true), IrValue.Of(IrType.U16, 10), U32(20)), "PLY0122", "'@Pick' expects (bool, u32, u32), got (bool, u16, u32)");

  [Test]
  public void AParameterThatDoesNotCross_IsRefused()
    => AssertAborted(Run("Length", I32(1)), "PLY0122", "'@Length' expects (i32[]), got (i32)");

  [Test]
  public void AResultThatDoesNotCross_IsRefused()
    => AssertAborted(Run("Array"), "PLY0122", "'@Array' returns i32[], which does not cross as a value");

  [Test]
  public void TheStepBudget_HoldsExactly() {
    var steps = Run("Counted", IrValue.Of(IrType.I64, 100)).Steps;
    Assert.That(steps, Is.GreaterThan(100));
    AssertAborted(Run("Counted", new InterpreterOptions(MaxSteps: steps - 1), IrValue.Of(IrType.I64, 100)), "PLY0121", $"step budget of {steps - 1} exceeded in '@Counted'");
    Assert.That(Run("Counted", new InterpreterOptions(MaxSteps: steps), IrValue.Of(IrType.I64, 100)).Value, Is.EqualTo(IrValue.Of(IrType.I64, 4950)));
    Assert.That(Run("Counted", new InterpreterOptions(MaxSteps: steps + 1), IrValue.Of(IrType.I64, 100)).Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(Run("Counted", new InterpreterOptions(MaxSteps: 0), IrValue.Of(IrType.I64, 100)).Steps, Is.Zero);
  }

  [Test]
  public void TheCallDepth_HoldsAtItsDefault() {
    var deepest = Run("Down", I32(InterpreterOptions.DefaultMaxCallDepth - 1));
    Assert.That(deepest.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(deepest.MaxFrameDepth, Is.EqualTo(InterpreterOptions.DefaultMaxCallDepth));
    var beyond = Run("Down", I32(InterpreterOptions.DefaultMaxCallDepth));
    AssertAborted(beyond, "PLY0121", "call depth 10000 exceeded");
    Assert.That(beyond.At!.Function, Is.EqualTo("Down"));
  }

  [TestCase(1, 1)]
  [TestCase(3, 3)]
  public void TheCallDepth_IsConfigurable(int depth, int n) {
    Assert.That(Run("Down", new InterpreterOptions(MaxCallDepth: depth), I32(n - 1)).Outcome, Is.EqualTo(Outcome.Returned));
    AssertAborted(Run("Down", new InterpreterOptions(MaxCallDepth: depth), I32(n)), "PLY0121", $"call depth {depth} exceeded");
  }

  [Test, Category("Slow")]
  public void ARecursionBeyondTheStack_AbortsAtItsEnd() {
    var result = Run("Down", new InterpreterOptions(MaxSteps: long.MaxValue, MaxCallDepth: int.MaxValue), I32(int.MaxValue));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Aborted));
    Assert.That(result.Diagnostic!.Code, Is.EqualTo("PLY0121"));
    Assert.That(result.Diagnostic.Message, Is.EqualTo($"call depth {result.MaxFrameDepth} exceeded"));
    Assert.That(result.MaxFrameDepth, Is.GreaterThan(InterpreterOptions.DefaultMaxCallDepth));
  }

  [TestCase(0, 1)]
  [TestCase(255, 2)]
  [TestCase(1, 3)]
  public void ASwitch_ChoosesTheSectionOfItsSmallestAndLargestLabel(int value, int expected)
    => Assert.That(Run("Switch", IrValue.Of(IrType.U8, value)).Value, Is.EqualTo(I32(expected)));

  [Test]
  public void AVoidFunctionOfNoParameters_ReturnsNoValue() {
    var result = Run("Nothing");
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(result.Value, Is.Null);
    Assert.That(result.Steps, Is.EqualTo(1));
  }

  [Test]
  public void ATrap_EndsTheRunWhereItHappened() {
    var result = Run("Div", I32(1), I32(0));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Trapped));
    Assert.That(result.Trap, Is.EqualTo(IrTrap.DivideByZero));
    Assert.That(result.Thrown, Is.EqualTo(IrExceptionClass.Of(IrTrap.DivideByZero)));
    Assert.That(result.At, Is.EqualTo(new ExecutionPoint("Div", Module.Functions.Single(function => function.Name == "Div").Body.Statements[0])));
    Assert.That(result.Value, Is.Null);
  }

  [Test]
  public void ATrapInACallee_IsHandledInTheCaller() {
    var result = Run("Guarded", I32(1));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(result.Value, Is.EqualTo(I32(-1)));
  }

  [Test]
  public void AThrownObject_IsNoTrap() {
    var result = Run("Thrower");
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Trapped));
    Assert.That(result.Trap, Is.Null);
    Assert.That(result.Thrown!.Name, Does.EndWith("Exception"));
  }

  [Test]
  public void AModuleThatDoesNotVerify_RunsNothing() {
    var module = new IrModule("Bad", [new IrFunction("F", true, IrType.U32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))]))]);
    var result = IrInterpreter.Run(module, "F", []);
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Aborted));
    Assert.That(result.Diagnostic!.Code, Is.EqualTo("PLY0124"));
    Assert.That(result.Diagnostic.Message, Is.EqualTo($"module does not verify: {result.Diagnostics.Length - 1} diagnostics"));
    Assert.That(result.Diagnostics.Skip(1), Is.EqualTo(IrVerifier.Verify(module)));
    Assert.That(result.Steps, Is.Zero);
  }

  [Test]
  public void AVariableReadBeforeItHasAValue_Aborts() {
    var x = new IrLocal("x", IrType.I32);
    var module = new IrModule("Undef", [new IrFunction("F", true, IrType.I32, [], [x], new IrBlock([new IrDeclare(x, null), new IrReturn(new IrLocalRef(x))]))]);
    var result = IrInterpreter.Run(module, "F", []);
    AssertAborted(result, "PLY0120", "'Undef' value '%x' was evaluated");
    Assert.That(result.At!.Statement, Is.InstanceOf<IrReturn>());
  }

  [Test]
  public void TheSameRunTwice_GivesTheSameResult() {
    var options = new InterpreterOptions(Externals: new ExternalModel().Emitting("poke", "Device.Write", "vic2"));
    var first = Run("Poke", options);
    var second = Run("Poke", options);
    Assert.That(second.Trace, Is.EqualTo(first.Trace));
    Assert.That((second.Outcome, second.Steps, second.Allocations, second.MaxFrameDepth), Is.EqualTo((first.Outcome, first.Steps, first.Allocations, first.MaxFrameDepth)));
  }

  [Test]
  public void TheStandardOutput_IsTraced()
    => Assert.That(Run("Hello").Trace, Is.EqualTo(new[] { new EffectEvent(EffectEvent.StandardOutput, EffectEvent.Write, "hi") }));

  [Test]
  public void TheGlobalsAndTheInitializer_RunFirst() {
    var module = Snippet("static int start = Init(); static int Init() { System.Console.WriteLine(\"init\"); return 5; } static int other; public static int G() { System.Console.WriteLine(\"g\"); return start + other; }");
    var result = IrInterpreter.Run(module, "G", []);
    Assert.That(result.Value, Is.EqualTo(I32(5)));
    Assert.That(result.Trace.Select(effect => effect.Payload), Is.EqualTo(new[] { "init", "g" }));
  }

  [Test]
  public void TheModuleInitializer_RunsBeforeTheFunction() {
    var value = new IrGlobal("value", IrType.I32, null);
    var list = new IrGlobal("list", IrType.List(IrType.I32), null);
    var module = new IrModule("Init", [
      new IrFunction("Start", false, IrType.Void, [], [], new IrBlock([new IrGlobalAssign(value, I32Const(3)), new IrWriteLine(new IrStrConst("start"))])),
      new IrFunction("G", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrGlobalRef(value))]))
    ], []) { Globals = [value, list], Initializer = "Start" };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var result = IrInterpreter.Run(module, "G", []);
    Assert.That(result.Value, Is.EqualTo(I32(3)));
    Assert.That(result.Trace.Single().Payload, Is.EqualTo("start"));
    Assert.That(result.MaxFrameDepth, Is.EqualTo(1));
  }

  [Test]
  public void FloatingPointAndBigValues_CrossBothWays() {
    var module = Snippet("public static double D(double x, float y) => x + y; public static float F(float x) => x * 2; public static bool N(bool b) => !b;");
    Assert.That(IrInterpreter.Run(module, "N", [IrValue.Of(true)]).Value, Is.EqualTo(IrValue.Of(false)));
    Assert.That(IrInterpreter.Run(module, "N", [IrValue.Of(false)]).Value, Is.EqualTo(IrValue.Of(true)));
    Assert.That(IrInterpreter.Run(module, "D", [IrValue.Of(0.5), IrValue.Of(0.25f)]).Value, Is.EqualTo(IrValue.Of(0.75)));
    Assert.That(IrInterpreter.Run(module, "F", [IrValue.Of(1.5f)]).Value, Is.EqualTo(IrValue.Of(3f)));
    var x = new IrLocal("x", IrType.BigInt);
    var square = new IrModule("Big", [new IrFunction("B", true, IrType.BigInt, [x], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(x), new IrLocalRef(x)))]))], []);
    var big = System.Numerics.BigInteger.One << 70;
    Assert.That(IrInterpreter.Run(square, "B", [IrValue.Of(big)]).Value, Is.EqualTo(IrValue.Of(big * big)));
  }

  private static IrConst I32Const(long value) => new(IrType.I32, value);

  [Test]
  public void ATrapOfAGlobalsInitializer_HasNoStatement() {
    var module = Snippet("static int zero = 0; static int start = 1 / zero; public static int G() => start;");
    var result = IrInterpreter.Run(module, "G", []);
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Trapped));
    Assert.That(result.At, Is.Null);
  }

  [Test]
  public void RecordedValues_KeepEveryValueOfEachVariable() {
    var result = Run("Counted", new InterpreterOptions(RecordValues: true), IrValue.Of(IrType.I64, 3));
    var function = Module.Functions.Single(candidate => candidate.Name == "Counted");
    var recorded = result.RecordedValues!;
    long[] Of(string name) => [.. recorded[function.Parameters.Concat(function.Locals).Single(local => local.Name == name)].Select(value => (long)value.Number)];
    Assert.That(Of("n"), Is.EqualTo(new long[] { 3 }));
    Assert.That(Of("s"), Is.EqualTo(new long[] { 0, 0, 1, 3 }));
    Assert.That(Of("i"), Is.EqualTo(new long[] { 0, 1, 2, 3 }));
  }

  [Test]
  public void RecordedValues_SkipValuesThatDoNotCross() {
    var module = Snippet("public static int F(int x) { int[] a = new int[x]; System.Func<int, int> f = y => y; return f(a.Length); }");
    var recorded = IrInterpreter.Run(module, "F", [I32(2)], new InterpreterOptions(RecordValues: true)).RecordedValues!;
    Assert.That(recorded.Keys.Select(local => local.Name).Order(), Is.EqualTo(new[] { "x", "y" }));
  }

  [Test]
  public void ARegisteredEvaluator_ReplacesTheOwnMeaning() {
    var evaluator = new Probe(context => {
      context.Emit(new EffectEvent("probe", "Abs", context.Operand(0).ToString()));
      return I32(99);
    });
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), evaluator);
    var result = Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5));
    Assert.That(result.Value, Is.EqualTo(I32(99)));
    Assert.That(result.Trace.Single().ToString(), Is.EqualTo("Abs:probe -5"));
  }

  [Test]
  public void WithoutAnEvaluator_TheOwnMeaningStays() {
    Assert.That(Run("Abs", new InterpreterOptions(Evaluators: new OpcodeEvaluatorRegistry()), I32(-5)).Value, Is.EqualTo(I32(5)));
    Assert.That(Run("Abs", I32(-5)).Value, Is.EqualTo(I32(5)));
  }

  [Test]
  public void AResolver_IsAskedWhenNothingIsRegistered_AndARegisteredEvaluatorWins() {
    var asked = new List<IntrinsicId>();
    var resolved = new Probe(_ => I32(1));
    var registry = new OpcodeEvaluatorRegistry()
      .AddResolver(_ => null)
      .AddResolver(opcode => {
        asked.Add(opcode);
        return resolved;
      });
    Assert.That(Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5)).Value, Is.EqualTo(I32(1)));
    Assert.That(asked, Is.EqualTo(new[] { IntrinsicId.Of(IrIntrinsicOp.Abs) }));
    registry.Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(_ => I32(2)));
    Assert.That(Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5)).Value, Is.EqualTo(I32(2)));
    Assert.That(registry.Resolve(IntrinsicId.Of(IrIntrinsicOp.Abs)), Is.Not.SameAs(resolved));
    Assert.That(new OpcodeEvaluatorRegistry().Resolve(IntrinsicId.Of(IrIntrinsicOp.Abs)), Is.Null);
  }

  [Test]
  public void AnOperationOfValuesThatDoNotCross_KeepsItsOwnMeaning() {
    var module = Snippet("public static int F(string s) => s.Length; public static int G() => F(\"abc\");");
    var asked = new List<IntrinsicId>();
    var registry = new OpcodeEvaluatorRegistry().AddResolver(opcode => {
      asked.Add(opcode);
      return null;
    });
    Assert.That(IrInterpreter.Run(module, "G", [], new InterpreterOptions(Evaluators: registry)).Value, Is.EqualTo(I32(3)));
    Assert.That(asked, Is.Empty);
  }

  [TestCase(null, "nothing")]
  [TestCase(7L, "u32 7")]
  public void AnEvaluatorThatGivesNoValueOfTheType_Aborts(long? value, string got) {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(_ => value is { } number ? U32(number) : null));
    AssertAborted(Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5)), "PLY0120", $"the evaluator of 'Abs' gave {got}, not a value of i32");
  }

  [Test]
  public void TheOptions_ReachTheEvaluatorUnchanged() {
    var memory = new TestMemory();
    var schedule = Schedules.Seeded(7);
    var options = new InterpreterOptions(ByteOrder: ByteOrder.Big, Memory: memory, Schedule: schedule, Bounds: BoundsMode.CheckAll);
    EvaluationContext? seen = null;
    options = options with {
      Evaluators = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
        seen = context;
        return I32(0);
      }))
    };
    Run("Abs", options, I32(-5));
    var context = seen!.Value;
    Assert.That(context.Options, Is.SameAs(options));
    Assert.That((context.ByteOrder, context.Bounds), Is.EqualTo((ByteOrder.Big, BoundsMode.CheckAll)));
    Assert.That(context.Memory, Is.SameAs(memory));
    Assert.That(context.Schedule, Is.SameAs(schedule));
    Assert.That(context.Opcode, Is.EqualTo(IntrinsicId.Of(IrIntrinsicOp.Abs)));
    Assert.That(context.Type, Is.EqualTo(IrType.I32));
    Assert.That(context.Node.Op, Is.EqualTo(IrIntrinsicOp.Abs));
    Assert.That(context.Operands, Is.EqualTo(new[] { I32(-5) }));
  }

  [Test]
  public void TheDefaults_ReachTheEvaluator() {
    EvaluationContext? seen = null;
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
      seen = context;
      return I32(0);
    }));
    Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5));
    Assert.That(seen!.Value.Memory, Is.SameAs(FlatMemoryModel.Instance));
    Assert.That(seen.Value.Schedule, Is.SameAs(Schedules.Ascending));
    Assert.That((seen.Value.ByteOrder, seen.Value.Bounds), Is.EqualTo((ByteOrder.Little, BoundsMode.Contract)));
  }

  [TestCase(BoundsMode.Contract, Outcome.Returned)]
  [TestCase(BoundsMode.CheckAll, Outcome.Aborted)]
  public void AnAccessOutsideItsRegion_AbortsOnlyUnderCheckAll(BoundsMode mode, Outcome outcome) {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
      context.OutOfBounds("byte 8 of a region of 8");
      return I32(0);
    }));
    var result = Run("Abs", new InterpreterOptions(Evaluators: registry, Bounds: mode), I32(-5));
    Assert.That(result.Outcome, Is.EqualTo(outcome));
    if (outcome == Outcome.Aborted)
      AssertAborted(result, "PLY0142", "'Abs' accesses byte 8 of a region of 8, outside its region");
  }

  [Test]
  public void AnEvaluatorThatTraps_TrapsTheRun() {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
      context.Trap(IrTrap.IntegerOverflow);
      return null;
    }));
    var result = Run("Abs", new InterpreterOptions(Evaluators: registry), I32(int.MinValue));
    Assert.That((result.Outcome, result.Trap), Is.EqualTo((Outcome.Trapped, (IrTrap?)IrTrap.IntegerOverflow)));
  }

  [Test]
  public void AViolatedUndefinedContract_EndsTheRunThere() {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
      context.Undefined();
      return null;
    }));
    var result = Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5));
    Assert.That(result.Outcome, Is.EqualTo(Outcome.UndefinedBehaviourReached));
    Assert.That(result.At, Is.EqualTo(new ExecutionPoint("Abs", Module.Functions.Single(function => function.Name == "Abs").Body.Statements[0])));
    Assert.That((result.Value, result.Trap), Is.EqualTo(((IrValue?)null, (IrTrap?)null)));
  }

  [Test]
  public void AnExceptionOfAnEvaluator_ReachesTheCaller() {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(_ => throw new InvalidOperationException("broken")));
    Assert.That(() => Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5)), Throws.InvalidOperationException.With.Message.EqualTo("broken"));
  }

  [Test]
  public void TheArguments_AreChecked() {
    Assert.That(() => IrInterpreter.Run(null!, "F", []), Throws.ArgumentNullException);
    Assert.That(() => IrInterpreter.Run(Module, null!, []), Throws.ArgumentNullException);
    Assert.That(() => IrInterpreter.Run(Module, "Nothing", default), Throws.ArgumentException);
    Assert.That(() => IrInterpreter.Run(Module, "Missing", []), Throws.ArgumentException.With.Message.Contains("'Missing'"));
    Assert.That(() => IrInterpreter.Run(Module, "Nothing", [], new InterpreterOptions(MaxSteps: -1)), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => IrInterpreter.Run(Module, "Nothing", [], new InterpreterOptions(MaxCallDepth: 0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void EvaluatorsAndModels_RefuseBadParts() {
    var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(_ => null));
    Assert.That(() => registry.Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(_ => null)), Throws.ArgumentException);
    Assert.That(() => registry.Register(IntrinsicId.Of(IrIntrinsicOp.Abs), null!), Throws.ArgumentNullException);
    Assert.That(() => registry.AddResolver(null!), Throws.ArgumentNullException);
    var model = new ExternalModel().On("f", _ => null);
    Assert.That(() => model.On("f", _ => null), Throws.ArgumentException);
    Assert.That(() => model.On("", _ => null), Throws.ArgumentException);
    Assert.That(() => model.On("g", null!), Throws.ArgumentNullException);
    Assert.That(() => model.Emitting("h", "", "c"), Throws.ArgumentException);
    Assert.That(() => model.Emitting("h", "k", ""), Throws.ArgumentException);
    Assert.That(() => model.TryCall(null!, out _), Throws.ArgumentNullException);
  }

  [Test]
  public void AnEventWithoutChannelOrKind_IsRefused() {
    void Emit(EffectEvent effect) {
      var registry = new OpcodeEvaluatorRegistry().Register(IntrinsicId.Of(IrIntrinsicOp.Abs), new Probe(context => {
        context.Emit(effect);
        return I32(0);
      }));
      Run("Abs", new InterpreterOptions(Evaluators: registry), I32(-5));
    }

    Assert.That(() => Emit(null!), Throws.ArgumentNullException);
    Assert.That(() => Emit(new EffectEvent("", "k", "")), Throws.ArgumentException);
    Assert.That(() => Emit(new EffectEvent("c", "", "")), Throws.ArgumentException);
    Assert.That(() => Emit(new EffectEvent("c", "k", null!)), Throws.ArgumentNullException);
    var model = new ExternalModel().On("poke", call => {
      call.Emit(null!);
      return null;
    });
    Assert.That(() => Run("Poke", new InterpreterOptions(Externals: model)), Throws.ArgumentNullException);
  }

  [Test]
  public void AnEventWithoutPayload_PrintsKindAndChannel() => Assert.That(new EffectEvent("c", "k", "").ToString(), Is.EqualTo("k:c"));

  [Test]
  public void TheOldCallWithinABudget_EndsAnEmptyLoopToo()
    => Assert.That(() => IrInterpreter.Call(Module, "Spin", [], 100), Throws.InstanceOf<IrBudgetException>());

  [Test]
  public void ATrapInACallStillTrapsOutsideARun_ForAForeignCall()
    => Assert.That(() => IrInterpreter.Call(Module, "Mystery", []), Throws.InstanceOf<IrTrapException>());

  /// <summary>An evaluator given as a function.</summary>
  private sealed class Probe(Func<EvaluationContext, IrValue?> evaluate) : IOpcodeEvaluator {

    public IrValue? Evaluate(in EvaluationContext context) => evaluate(context);

  }

  private sealed class TestMemory : IMemoryModel {

    public System.Numerics.BigInteger Address(long allocation, long offset) => allocation * 100 + offset;

    public (long Allocation, long Offset)? Locate(System.Numerics.BigInteger address) => null;

  }

}
