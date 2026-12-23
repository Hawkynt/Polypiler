using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Prototype.Testing;
using Polypiler.Backends.Testing;
using Polypiler.Tests.Backends.CSharp;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// The first producer of volatile accesses (#146): C++'s <c>volatile</c> on a pointer makes a volatile view,
/// every load and store through it stays where and as often as the source has it after the optimizer, and C#
/// writes each as <c>Volatile.Read</c> or <c>Volatile.Write</c> (<c>Thread.VolatileRead</c> before .NET 4.5).
/// g++ 16.2 at <c>-O2</c> keeps the same accesses of the two scenarios: one load per iteration of the loop and
/// two stores of 4 (its <c>-S</c> output, read by hand; the rule is ISO C++ [intro.execution]).
/// </summary>
[TestFixture]
public sealed class CppVolatileTests {

  private const string Source = """
    int poll(volatile int* status) { int n = 0; while ((*status & 1) == 0) { n++; } return n; }
    void send(volatile unsigned char* reg) { *reg = 4; *reg = 4; }
    int peek(const volatile int* status, int i) { return status[i]; }
    int first(const volatile int* status) { return status[0]; }
    void put(int* plain) { *plain = 7; }
    """;

  private static IrModule Imported(string source) {
    var result = CppFrontend.Import("volatile.cpp", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrModule Optimized(IrModule module)
    => IrPassPipeline.Default.Run(module, new OptimizerOptions { Disabled = new HashSet<string>(), Verify = true }).Module;

  private static IEnumerable<IrStmt> Statements(IrStmt statement)
    => [statement, .. (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(Statements)];

  private static IrFunction Function(IrModule module, string name) => module.Functions.Single(function => function.Name == name);

  [Test]
  public void AVolatilePointer_IsAVolatileView() {
    var module = Imported(Source);
    Assert.That(Function(module, "poll").Parameters[0].Type, Is.EqualTo(IrType.Span(IrType.I32).Volatile()));
    Assert.That(Function(module, "send").Parameters[0].Type, Is.EqualTo(IrType.Span(IrType.U8).Volatile()));
    Assert.That(Function(module, "peek").Parameters[0].Type, Is.EqualTo(IrType.ReadOnlySpan(IrType.I32).Volatile()));
    Assert.That(Function(module, "put").Parameters[0].Type, Is.EqualTo(IrType.Span(IrType.I32)));
  }

  /// <summary>The qualifier stands before or after the name of the type, beside a <c>const</c> or alone.</summary>
  [TestCase("int f(volatile int* p) { return *p; }", "volatile span<i32>")]
  [TestCase("int f(int volatile* p) { return *p; }", "volatile span<i32>")]
  [TestCase("int f(volatile const int* p) { return *p; }", "volatile readonly span<i32>")]
  [TestCase("int f(const volatile int* p) { return *p; }", "volatile readonly span<i32>")]
  [TestCase("int f(int const volatile* p) { return *p; }", "volatile readonly span<i32>")]
  [TestCase("int f(int* p) { volatile int* q = p; return q[1]; }", "volatile span<i32>")]
  [TestCase("int f(int* p) { int const volatile* q = p; return q[1]; }", "volatile readonly span<i32>")]
  [TestCase("using reg = volatile unsigned short*; int f(reg p) { return p[0]; }", "volatile span<u16>")]
  public void TheQualifier_StandsWhereCPlusPlusAllowsIt(string source, string type) {
    var function = Function(Imported(source), "f");
    Assert.That(function.Parameters.Concat(function.Locals).Select(local => local.Type.ToString()), Does.Contain(type));
  }

  /// <summary>A cast to a volatile pointer, C's or C++'s, makes the access through it volatile.</summary>
  [TestCase("int f(int* p) { return ((volatile int*)p)[0]; }")]
  [TestCase("int f(int* p) { return static_cast<volatile int*>(p)[0]; }")]
  public void ACastToAVolatilePointer_MakesAVolatileAccess(string source)
    => Assert.That(IrTree.Nodes(Statements(Function(Imported(source), "f").Body).OfType<IrReturn>().Single().Value!).OfType<IrArrayLoad>().Single().Array.Type.IsVolatile, Is.True);

  /// <summary>A volatile object that is no pointer to a number has no form in the IR.</summary>
  [TestCase("int f() { volatile int x = 1; return x; }", "PLY1402", "volatile int")]
  [TestCase("struct S { int a; }; int f(volatile S* s) { return 0; }", "PLY1402", "volatile S*")]
  public void WhatTheIrCannotSay_IsRefused(string source, string code, string message) {
    var result = CppFrontend.Import("volatile.cpp", source);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(problem => problem.Code == code && problem.Message.Contains(message)),
      () => string.Join("\n", result.Diagnostics));
  }

  /// <summary>A store through a pointer, <c>*p = v</c>, stores its first element; a compound one reads it first.</summary>
  [Test]
  public void AStoreThroughAPointer_StoresItsFirstElement() {
    var module = Imported("void put(int* p) { *p = 7; *p += 2; }");
    var array = new[] { 1, 2 };
    IrInterpreter.Call(module, "put", [array]);
    Assert.That(array, Is.EqualTo(new[] { 9, 2 }));
  }

  /// <summary>A step through a volatile pointer on its own is one volatile read, the add and one volatile write, as C performs it.</summary>
  [Test]
  public void AStepThroughAVolatilePointer_IsAReadAndAWrite() {
    var module = Imported("int table[2] = {1, 2}; void bump(volatile int* p, int i) { (*p)++; --p[i]; p[1]++; } void plain(int* p, int i) { (*p)++; p[i]++; i++; table[0]++; (*table)++; }");
    var bump = Function(module, "bump");
    Assert.That(Statements(bump.Body).OfType<IrStore>().Select(store => store.Array.Type.IsVolatile && IrTree.Nodes(store.Value).OfType<IrArrayLoad>().Count(load => load.Array.Type.IsVolatile) == 1),
      Is.EqualTo(new[] { true, true, true }));
    Assert.That(IrTree.Nodes(Function(module, "plain").Body).OfType<IrStep>().Count(), Is.EqualTo(5));
    var array = new[] { 1, 5 };
    IrInterpreter.Call(module, "bump", [array, 1]);
    Assert.That(array, Is.EqualTo(new[] { 2, 5 }));
  }

  private static (int Loads, int Stores) VolatileAccesses(IrFunction function)
    => (IrTree.Nodes(function.Body).OfType<IrArrayLoad>().Count(load => load.Array.Type.IsVolatile),
        Statements(function.Body).Concat(IrTree.Nodes(function.Body).OfType<IrBlockValue>().SelectMany(value => Statements(value.Body)))
          .OfType<IrStore>().Distinct().Count(store => store.Array.Type.IsVolatile));

  /// <summary>
  /// A step through a volatile pointer whose value is used (#2047) is a block value: one volatile load into a
  /// temporary, one volatile store of the stepped value, and the old value (postfix) or the new one (prefix),
  /// as ISO C++ [expr.post.incr] and [expr.pre.incr] define it and g++ -O2 performs it (one load, one store).
  /// Test design rows 1 to 3; the index of row 4 is evaluated once.
  /// </summary>
  [TestCase("int f(volatile int* p) { return (*p)++; }", new[] { 4 }, 4, new[] { 5 })]
  [TestCase("int f(volatile int* p) { return ++p[0]; }", new[] { 4 }, 5, new[] { 5 })]
  [TestCase("int f(volatile int* p) { int a = p[1]--; return a; }", new[] { 4, 9 }, 9, new[] { 4, 8 })]
  [TestCase("int f(volatile int* p) { return --(*p); }", new[] { 0 }, -1, new[] { -1 })]
  [TestCase("int f(volatile int* p) { return (*p)++; }", new[] { int.MaxValue }, int.MaxValue, new[] { int.MinValue })]
  public void AStepWhoseValueIsUsed_IsOneVolatileLoadAndOneStore(string source, int[] array, int result, int[] after) {
    var module = Imported(source);
    var function = Function(module, "f");
    Assert.That(IrTree.Nodes(function.Body).OfType<IrBlockValue>(), Is.Not.Empty);
    Assert.That(IrTree.Nodes(function.Body).OfType<IrStep>(), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "f", [array]), Is.EqualTo(result));
    Assert.That(array, Is.EqualTo(after));
  }

  /// <summary>The scenario: one volatile load and one volatile store, in that order, also after the optimizer.</summary>
  [Test]
  public void TheOldValue_IsReturnedAfterOneLoadAndOneStore() {
    var module = Imported("int f(volatile int* p) { return (*p)++; }");
    var function = Function(module, "f");
    Assert.That(VolatileAccesses(function), Is.EqualTo((1, 1)));
    var block = IrTree.Nodes(function.Body).OfType<IrBlockValue>().Single();
    Assert.That(block.Body.Statements.Select(statement => statement.GetType().Name), Is.EqualTo(new[] { "IrDeclare", "IrDeclare", "IrStore" }));
    Assert.That(((IrDeclare)block.Body.Statements[0]).Initializer, Is.InstanceOf<IrArrayLoad>());
    var optimized = Function(Optimized(module), "f");
    Assert.That(VolatileAccesses(optimized), Is.EqualTo((1, 1)));
    var array = new[] { 4 };
    Assert.That(IrInterpreter.Call(Optimized(module), "f", [array]), Is.EqualTo(4));
    Assert.That(array, Is.EqualTo(new[] { 5 }));
  }

  /// <summary>Test design row 4: an index with an effect is evaluated once, so <c>i</c> is stepped once.</summary>
  [Test]
  public void AnIndexWithAnEffect_IsEvaluatedOnce() {
    var module = Imported("int f(volatile int* p, int i) { int a = p[i++]++; return a * 10 + i; }");
    var array = new[] { 3, 7 };
    Assert.That(IrInterpreter.Call(module, "f", [array, 0]), Is.EqualTo(31));
    Assert.That(array, Is.EqualTo(new[] { 4, 7 }));
    Assert.That(VolatileAccesses(Function(module, "f")), Is.EqualTo((1, 1)));
  }

  /// <summary>An element narrower than int steps in its own width, and a cast to a volatile pointer is held once.</summary>
  [Test]
  public void ANarrowElementAndACastPointer_StepInTheirOwnWidth() {
    var module = Imported("int f(volatile unsigned char* r) { return (r[0])++; } int g(int* p) { return ++((volatile int*)p)[1]; }");
    var bytes = new byte[] { 255 };
    Assert.That(IrInterpreter.Call(module, "f", [bytes]), Is.EqualTo(255));
    Assert.That(bytes, Is.EqualTo(new byte[] { 0 }));
    var ints = new[] { 0, 41 };
    Assert.That(IrInterpreter.Call(module, "g", [ints]), Is.EqualTo(42));
    Assert.That(ints, Is.EqualTo(new[] { 0, 42 }));
  }

  /// <summary>Test design row 5: a step on its own as a statement keeps its lowering, the compound assignment.</summary>
  [Test]
  public void AStepAsAStatement_KeepsItsLowering()
    => Assert.That(IrTree.Nodes(Function(Imported("void f(volatile int* p) { (*p)++; }"), "f").Body).OfType<IrBlockValue>(), Is.Empty);

  /// <summary>Test design 2 and the scenario "A polling loop on a volatile pointer is not hoisted".</summary>
  [Test]
  public void APollingLoop_KeepsItsLoadInsideTheLoop() {
    var poll = Function(Optimized(Imported(Source)), "poll");
    var loop = Statements(poll.Body).OfType<IrWhile>().Single();
    var loads = IrTree.Nodes(poll.Body).OfType<IrArrayLoad>().ToList();
    Assert.That(loads, Has.Count.EqualTo(1));
    Assert.That(IrTree.Nodes(loop.Condition).OfType<IrArrayLoad>().Single(), Is.SameAs(loads[0]));
    Assert.That(loads[0].Array.Type.IsVolatile, Is.True);
    Assert.That(VolatileContract.MayReorder(IrEffectQuery.Of(new IrModule("M", [poll]), "poll"), IrEffectQuery.Of(new IrModule("M", [poll]), "poll")), Is.False);
  }

  /// <summary>Test design 1 and the scenario "Two equal stores through a volatile pointer both stay".</summary>
  [Test]
  public void TwoEqualStores_BothStayInOrder() {
    var send = Function(Optimized(Imported(Source)), "send");
    var stores = Statements(send.Body).OfType<IrStore>().ToList();
    Assert.That(stores.Select(store => (store.Array.Type.IsVolatile, store.Value is IrConst { Value: 4 })), Is.EqualTo(new[] { (true, true), (true, true) }));
  }

  private static IEnumerable<TestCaseData> Profiles() => CSharpProfile.All.Select(profile => new TestCaseData(profile.Name).SetArgDisplayNames(profile.Name));

  /// <summary>Every profile writes the accesses with the volatile API it has, and the file compiles against its reference assemblies.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void CSharp_WritesEveryVolatileAccessWithTheApiOfTheProfile(string name) {
    var profile = CSharpProfile.Parse(name);
    var text = LegalizedCSharp.Emit(Optimized(Imported(Source)), profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
    var api = CSharpProfile.All.ToList().IndexOf(profile) < CSharpProfile.All.ToList().IndexOf(CSharpProfile.Net46) ? "global::System.Threading.Thread.Volatile" : "global::System.Threading.Volatile.";
    var body = EmittedCSharp.WithStatementBodies(text);
    Assert.That(body.Split(api).Length - 1, Is.EqualTo(5), text);
  }

  /// <summary>A load and a store through a volatile pointer are Volatile.Read and Volatile.Write of the place it points to, in every profile.</summary>
  [TestCase("net2.0", "global::System.Threading.Thread.VolatileRead(ref *p)")]
  [TestCase("net10.0", "global::System.Threading.Volatile.Read(ref *p)")]
  [Category("Slow")]
  public void CSharp_WritesAnAccessThroughAVolatilePointer(string name, string read) {
    var pointer = IrType.Pointer(IrType.I32).Volatile();
    var p = new IrLocal("p", pointer);
    var x = new IrLocal("x", IrType.I32);
    var module = new IrModule("Registers", [new IrFunction("F", true, IrType.I32, [x], [p], new IrBlock([
      new IrDeclare(p, new IrIntrinsic(IrIntrinsicOp.StackAlloc, pointer, [new IrConst(IrType.I32, 2)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [new IrLocalRef(p), new IrLocalRef(x)])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.PointerLoad, IrType.I32, [new IrLocalRef(p)]))
    ]))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var profile = CSharpProfile.Parse(name);
    var text = LegalizedCSharp.Emit(module, profile).Single().Content;
    Assert.That(text, Does.Contain(read).And.Contain("Write(ref *p, x)"));
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
    // The running .NET marks Thread.VolatileRead obsolete: only the file of a profile with Volatile is run here.
    if (profile == CSharpProfile.Net100)
      Assert.That(GeneratedCSharp.Compile(text, false).Method("F").Invoke(null, [5]), Is.EqualTo(5));
  }

  /// <summary>The accesses compute what plain ones would: the C# of .NET Framework 4.8, run on segments of arrays.</summary>
  [Test, Category("Slow")]
  public void CSharp_VolatileAccessesComputeWhatThePlainOnesWould() {
    var text = LegalizedCSharp.Emit(Imported(Source), CSharpProfile.Net48).Single().Content;
    var build = GeneratedCSharp.Compile(text, true);
    var status = new ArraySegment<int>([0, 0, 5, 1], 2, 2);
    Assert.That(build.Method("poll").Invoke(null, [status]), Is.EqualTo(0));
    Assert.That(build.Method("peek").Invoke(null, [status, 1]), Is.EqualTo(1));
    var register = new ArraySegment<byte>([9, 9], 1, 1);
    build.Method("send").Invoke(null, [register]);
    Assert.That(register.Array, Is.EqualTo(new byte[] { 9, 4 }));
  }

}
