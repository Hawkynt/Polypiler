using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Bounded pointers in Go (#3696): slices and positions, variables whose address is taken, and what is refused.
/// <c>be-go-pointers.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class PointerTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrType _pointer = IrType.Pointer(IrType.I32);
  private static readonly IrLocal _a = L("a", _ints);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _p = L("p", _pointer);
  private static readonly IrLocal _q = L("q", _pointer);

  private static readonly Lazy<string> _kernels = new(() => Go(PrototypeFixture.Import("Kernels.cs", GoPointerCases.Source)));

  private static string Go(IrModule module) {
    var translation = GoFixtures.Translate(module);
    Assert.That(translation.Problems, Is.Empty);
    return string.Join("\n", translation.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Select(file => file.Content));
  }

  private static IReadOnlyList<string> Refusals(IrModule module) => GoFixtures.Translate(module).Problems;

  private static string FunctionOf(string text, string name) => text.Split($"func {name}(")[1].Split("\n}\n")[0];

  private static string Method(string members) => FunctionOf(Go(PrototypeFixture.Import("S.cs", $"using System; public static unsafe class S {{ {members} }}")), "F");

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Pin(IrLocal array) => Op(IrIntrinsicOp.Pin, _pointer, R(array));

  private static IrIntrinsic Load(IrExpr pointer) => Op(IrIntrinsicOp.PointerLoad, IrType.I32, pointer);

  private static IrIntrinsic Step(IrExpr pointer, IrExpr by) => Op(IrIntrinsicOp.PointerAdd, _pointer, pointer, by);

  private static IrIntrinsic Address(IrLocal local) => Op(IrIntrinsicOp.AddressOf, _pointer, R(local));

  /// <summary>The module as the backend writes it, in front of the optimizer's second run.</summary>
  private static IrModule Lowered(IrModule module) => GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate);

  [Test]
  public void AModuleThatIsRefused_KeepsItsPointers()
    => Assert.That(Lowered(GoPointerCases.ForeignCall()).Functions[0].Locals.Any(local => local.Type.IsPointer));

  // Rows 1, 4 and 5: a pointer that is never moved is the array, one that is moved a position in it.
  [TestCase("public static int F(int[] a, int n) { int t = 0; fixed (int* p = a) { for (int i = 0; i < n; i++) t += p[i]; } return t; }", "t += a[i]", TestName = "Go pointer: an index is one of the array")]
  [TestCase("public static int F(int[] a, int n) { fixed (int* p = &a[n]) { return *p; } }", "a[n]", TestName = "Go pointer: an element")]
  [TestCase("public static int F(int n) { int* p = stackalloc int[4]; p[n] = 1; return p[2]; }", "p := make([]int32, 4)", TestName = "Go pointer: memory of a stackalloc")]
  [TestCase("public static int F(int[] a) { fixed (int* p = a) { return p == null ? 1 : 0; } }", "len(a) == 0", TestName = "Go pointer: a test for null")]
  [TestCase("public static uint F(float n) { return *(uint*)&n; }", "math.Float32bits(n)", TestName = "Go pointer: the bits of a variable")]
  [TestCase("public static uint F(byte[] a, int n) { fixed (byte* p = a) { return *(uint*)(p + n); } }", "binary.LittleEndian.Uint32(a[n:])", TestName = "Go pointer: a word in bytes")]
  [TestCase("public static void F(byte[] a, ushort n) { fixed (byte* p = a) { *(ushort*)(p + 2) = n; } }", "binary.LittleEndian.PutUint16(a[2:], n)", TestName = "Go pointer: a word written into bytes")]
  public void APointer_IsAnArrayAndAPosition(string source, string form) => Assert.That(Method(source), Does.Contain(form));

  // Row 6: a parameter has a position only where some call passes one.
  [TestCase("Sum", "func total(p []int16, n int32) int32 {")]
  [TestCase("Residues", "func residue(a, x []int16, xAt int32, y []int16, m, n int32) {")]
  [TestCase("ReadView", "func bytes(p []uint8, pAt int32, n int32) int32 {")]
  public void AParameter_HasAPositionWhereACallGivesOne(string caller, string signature) {
    Assert.That(_kernels.Value, Does.Contain($"func {caller}("));
    Assert.That(_kernels.Value.Replace("pAt, n int32", "pAt int32, n int32", StringComparison.Ordinal), Does.Contain(signature));
  }

  [Test]
  public void AVariableWhoseAddressGoesNowhere_StaysAVariable() => Assert.Multiple(() => {
    Assert.That(FunctionOf(_kernels.Value, "Addressed"), Does.Not.Contain("[]int32"));
    Assert.That(FunctionOf(_kernels.Value, "PassedParameter"), Does.Contain("xCell := []int32{x}"));
    Assert.That(_kernels.Value, Does.Not.Contain("unsafe"));
  });

  [Test]
  public void ADeclarationOfANameThatIsTaken_HasAnother()
    => Assert.That(FunctionOf(_kernels.Value, "Blocks"), Does.Contain("m := make([]int32, 2)").And.Contain("m2 := make([]int32, 3)"));

  // Row 8: every refusal, with the function it is in.
  private static IEnumerable<TestCaseData> Sources() => GoPointerCases.Refused.Select((refused, index) => new TestCaseData(refused.Source, refused.Problem).SetName($"Go pointer: refused {index + 1}, {refused.Problem}"));

  [TestCaseSource(nameof(Sources))]
  public void WhatHasNoFormInGo_IsRefused(string source, string problem)
    => Assert.That(Refusals(PrototypeFixture.Import("S.cs", $"using System; public static class S {{ {source} }}")), Has.Some.Contains("PLY2151").And.Some.Contains($"'{problem}' cannot be expressed in Go profile"));

  /// <summary>A class <c>C</c> whose method <c>m</c> and constructor take a pointer, and a function that passes them pointers.</summary>
  private static IrModule WithClass(IrDispatch dispatch, Func<IrMethod, IrLocal, IrStmt>? more = null) {
    var method = new IrMethod("m", "C.m", false) { Dispatch = dispatch };
    var type = new IrClassType("C") { IsSealed = dispatch != IrDispatch.Virtual };
    var sum = new IrField("Sum", IrType.I32, false);
    type.Define([sum]);
    type.Inherit(null, []);
    type.DefineMembers([new IrConstructor("C.ctor")], [method], [], []);
    var self = L("self", IrType.Object(type));
    var o = L("o", IrType.Object(type));
    var call = new IrMethodCall(IrType.I32, method, R(o), [Step(R(_p), I(1))]) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    IrStmt[] body = [new IrDeclare(_p, Pin(_a)), new IrDeclare(o, new IrNew(o.Type, type.Constructors[0], [R(_p)])), .. more is null ? Array.Empty<IrStmt>() : [more(method, o)], new IrReturn(call)];
    return new("M", [
      Function("f", IrType.I32, [_a], body),
      Function("C.m", IrType.I32, [self, _q], new IrReturn(Bin(IrBinaryOp.Add, Load(R(_q)), new IrFieldLoad(R(self), sum)))) with { IsPublic = false },
      Function("C.ctor", IrType.Void, [self, _q], new IrFieldStore(R(self), sum, Load(R(_q)))) with { IsPublic = false }
    ]) { Types = [type] };
  }

  /// <summary>An index that changes while a pointer stands at its element is kept in a variable.</summary>
  [TestCase("n = 0;", TestName = "Go pointer: an index that is assigned")]
  [TestCase("int* q = &n; *q = 0;", TestName = "Go pointer: an index that is written through a pointer")]
  public void AnIndexThatChanges_IsKept(string change)
    => Assert.That(Method($"public static int F(int[] a, int n) {{ fixed (int* p = &a[n]) {{ {change} return *p + n; }} }}"), Does.Contain("p := n\n").And.Contain("a[p]"));

  [Test]
  public void AMethodAndAConstructor_TakeSlices() {
    var module = WithClass(IrDispatch.Instance);
    var text = Go(module);
    Assert.That(text, Does.Contain("q []int32, qAt int32) int32 {").And.Contain("(a, 1)").And.Contain("NewC(q []int32) *C"));
  }

  [Test]
  public void AStaticMethod_TakesASlice() {
    var method = new IrMethod("m", "C.m", true);
    var type = new IrClassType("C") { IsSealed = true };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([new IrConstructor("C.ctor")], [method], [], []);
    var module = new IrModule("M", [
      Function("f", IrType.I32, [_a], new IrDeclare(_p, Pin(_a)), new IrReturn(new IrMethodCall(IrType.I32, method, null, [R(_p)]))),
      Function("C.m", IrType.I32, [_q], new IrReturn(Load(R(_q)))) with { IsPublic = false },
      Function("C.ctor", IrType.Void, [L("self", IrType.Object(type))]) with { IsPublic = false }
    ]) { Types = [type] };
    Assert.That(Go(module), Does.Contain("(q []int32) int32 {"));
  }

  /// <summary>What is read and written through the null pointer itself panics as an element of an array that is absent.</summary>
  [Test]
  public void TheNullPointer_IsTheArrayThatIsAbsent() {
    var none = Step(new IrNull(_pointer), I(1));
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], new IrExprStmt(Op(IrIntrinsicOp.PointerStore, IrType.Void, none, R(_n))), new IrReturn(Load(none)))]);
    var accesses = IrTree.Nodes(Lowered(module).Functions.Single(function => function.Name == "f").Body).ToList();
    Assert.That(accesses.Any(node => node.Type.IsPointer), Is.False);
    Assert.That(accesses.OfType<IrArrayLoad>().Any(load => load.Array is IrNull));
  }

  [Test]
  public void AVirtualMethod_IsRefused() => Assert.That(Refusals(WithClass(IrDispatch.Virtual)), Has.Some.Contains("'a pointer parameter of a virtual method'"));

  [Test]
  public void AMethodUsedAsAValue_IsRefused() {
    var type = IrType.Function(IrType.I32, _pointer);
    var kept = L("kept", type);
    Assert.That(Refusals(WithClass(IrDispatch.Instance, (method, o) => new IrDeclare(kept, new IrBoundMethod(type, R(o), method)))), Has.Some.Contains("'a function value that takes a pointer'"));
  }

  [Test]
  public void AFunctionUsedAsAValue_IsRefused() {
    var type = IrType.Function(IrType.I32, _pointer);
    var module = new IrModule("M", [
      Function("f", IrType.Void, [], new IrDeclare(L("kept", type), new IrFunctionRef(type, "g"))),
      Function("g", IrType.I32, [_p], new IrReturn(Load(R(_p)))) with { IsPublic = false }
    ]);
    Assert.That(Problems(module), Has.Some.Contains("'a function value that takes a pointer' cannot be expressed"));
  }

  [Test]
  public void AForeignFunction_IsRefused()
    => Assert.That(Problems(GoPointerCases.ForeignCall()), Has.Some.Contains("'a pointer passed to a foreign function' cannot be expressed"));

  [Test]
  public void APointerAssignedInAnExpression_IsRefused() {
    var module = new IrModule("M", [Function("f", IrType.I32, [_a], new IrDeclare(_p, Pin(_a)), new IrReturn(Load(new IrBind(_p, Step(R(_p), I(1))))))]);
    Assert.That(Problems(module), Has.Some.Contains("'a pointer assigned inside an expression' cannot be expressed"));
  }

  [Test]
  public void MemoryThatIsVolatile_IsRefused() {
    var memory = L("v", IrType.Span(IrType.I32).Volatile());
    var pointer = L("p", _pointer.Volatile());
    var module = new IrModule("M", [Function("f", IrType.I32, [memory], new IrDeclare(pointer, Op(IrIntrinsicOp.Pin, pointer.Type, R(memory))), new IrReturn(Load(R(pointer))))]);
    Assert.That(Problems(module), Has.Some.Contains("'a pointer into volatile memory' cannot be expressed"));
  }

  /// <summary>The variable of a loop over a sequence is Go's own: an array in its place could not be ranged into.</summary>
  [Test]
  public void TheVariableOfALoopWhoseAddressIsPassed_IsRefused() {
    var (each, sequence) = (L("v", IrType.I32), L("s", IrType.Sequence(IrType.I32, true)));
    var module = new IrModule("M", [
      Function("f", IrType.Void, [sequence], new IrForEachSequence(each, R(sequence), Block(new IrExprStmt(new IrCall("g", IrType.I32, [Address(each)]))))),
      Function("g", IrType.I32, [_p], new IrReturn(Load(R(_p)))) with { IsPublic = false }
    ]);
    Assert.That(Problems(module), Has.Some.Contains("'the address of a variable of a loop' cannot be expressed"));
  }

  /// <summary>A pointer parameter of an exported function has a position: its callers are not known.</summary>
  [Test]
  public void APointerOfAnExportedFunction_IsASliceAndAPosition()
    => Assert.That(Go(GoPointerCases.Exported()), Does.Contain("func F(p []int32, pAt int32) int32 {\n\treturn p[pAt]\n}"));

  /// <summary>Row 9: only a clause that asks for one of the two exceptions makes a null array of an empty one.</summary>
  [TestCase("IndexOutOfRangeException", false)]
  [TestCase("NullReferenceException", false)]
  [TestCase("Exception", true)]
  [TestCase("Exception e) when (e is IndexOutOfRangeException", false)]
  [TestCase("Exception e) when (e is OverflowException", true)]
  public void AClause_TellsTheNullPointerWhereItAsks(string caught, bool isPlain) {
    var module = PrototypeFixture.Import("S.cs", $"using System; public static class S {{ public static unsafe int F(int[] a) {{ try {{ fixed (int* p = a) {{ return p[0]; }} }} catch ({caught}) {{ return -1; }} }} }}");
    var written = Lowered(module);
    Assert.That(written.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrConditional { WhenTrue: IrNull }), Is.EqualTo(!isPlain));
  }

  [Test]
  public void ABlockValueAndALambda_AreRewrittenWithin() {
    var k = L("k", IrType.I32);
    var module = new IrModule("M", [Function("f", IrType.I32, [_a], new IrDeclare(_p, Pin(_a)), new IrDeclare(k, null), new IrReturn(new IrBlockValue(Block(new IrAssign(k, Load(R(_p)))), Bin(IrBinaryOp.Add, R(k), Load(Step(R(_p), I(1)))))))]);
    var text = Go(module);
    Assert.That(text, Does.Contain("a[0]").And.Contain("a[1]"));
  }

}
