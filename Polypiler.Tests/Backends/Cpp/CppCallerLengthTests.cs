using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Elements of the arrays, lists and views a function is given by calls of the module alone (#4927): the shortest one of all calls
/// tells which index is inside. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-decided-sizes.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppCallerLengthTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrType _list = IrType.List(IrType.I32);
  private static readonly IrType _view = IrType.ReadOnlySpan(IrType.I32);

  private static IrExpr New(long length) => new IrNewArray(_ints, I(length));

  private static IrExpr ListOf(int count) => new IrCollection(IrCollectionOp.ListOf, _list, [.. Enumerable.Range(1, count).Select(value => I(value))]);

  private static IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, IrType.I32, arguments);

  private static IrExpr At(IrExpr container, IrExpr index) => container.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, IrType.I32, [container, index]) : new IrArrayLoad(container, index);

  private static IrFunction Hidden(IrFunction function) => function with { IsPublic = false };

  /// <summary>A function <c>g</c> that gives the element at an index of its parameter, behind the statements given, and a public one that returns the value given.</summary>
  private static (IrModule Module, IrExpr Element) Module(IrType type, long index, IrExpr value, IReadOnlyList<IrStmt>? first = null, IReadOnlyList<IrStmt>? before = null, params IrFunction[] others) {
    var element = At(R(L("s", type)), I(index));
    return (new("M", [Function("f", IrType.I32, [L("n", IrType.I32)], [.. before ?? [], new IrReturn(value)]), .. others, Hidden(Function("g", IrType.I32, [L("s", type)], [.. first ?? [], new IrReturn(element)]))]), element);
  }

  private static bool IsInside(IrModule module, IrExpr element) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var operands = IrTree.Operands(element).ToList();
    return CppListStores.Known(module).IsInside(operands[0], operands[1], new CppProvenRanges(module));
  }

  private static TestCaseData Row(string name, IrType type, long index, IrExpr value) => new TestCaseData(type, index, value).SetArgDisplayNames(name);

  private static IrExpr Both(IrExpr one, IrExpr other) => Bin(IrBinaryOp.Add, one, other);

  private static IrExpr View(params IrExpr[] arguments) => new IrIntrinsic(IrIntrinsicOp.ViewOf, _view, arguments);

  private static IEnumerable<TestCaseData> Long() {
    yield return Row("the last element", _ints, 3, Call("g", New(4)));
    yield return Row("the shorter of two arrays", _ints, 3, Both(Call("g", New(6)), Call("g", New(4))));
    yield return Row("a literal", _ints, 1, Call("g", new IrIntrinsic(IrIntrinsicOp.ArrayOf, _ints, [I(5), I(6)])));
    yield return Row("a list", _list, 2, Call("g", ListOf(3)));
    yield return Row("a view of a whole array", _view, 3, Call("g", View(New(4))));
    yield return Row("a part with a length", _view, 1, Call("g", View(New(4), I(2), I(2))));
    yield return Row("a part of a view with a length", _view, 1, Call("g", new IrIntrinsic(IrIntrinsicOp.Slice, _view, [View(New(4)), I(2), I(2)])));
  }

  [TestCaseSource(nameof(Long))]
  public void AnElementEveryCallerHas_IsInside(IrType type, long index, IrExpr value) {
    var (module, element) = Module(type, index, value);
    Assert.That(IsInside(module, element), Is.True);
  }

  private static IEnumerable<TestCaseData> Short() {
    yield return Row("the element behind the last one", _ints, 4, Call("g", New(4)));
    yield return Row("an index below zero", _ints, -1, Call("g", New(4)));
    yield return Row("one shorter array", _ints, 3, Both(Call("g", New(6)), Call("g", New(3))));
    yield return Row("an unknown length", _ints, 0, Call("g", new IrNewArray(_ints, R(L("n", IrType.I32)))));
    yield return Row("no array", _ints, 0, Both(Call("g", New(4)), Call("g", new IrNull(_ints))));
    yield return Row("a list that is too short", _list, 3, Call("g", ListOf(3)));
    yield return Row("the rest of an array", _view, 0, Call("g", View(New(4), I(2))));
    yield return Row("a part of an unknown length", _view, 0, Call("g", View(New(4), I(0), R(L("n", IrType.I32)))));
  }

  [TestCaseSource(nameof(Short))]
  public void AnElementOneCallerMayLack_IsNotKnown(IrType type, long index, IrExpr value) {
    var (module, element) = Module(type, index, value);
    Assert.That(IsInside(module, element), Is.False);
  }

  [TestCase(IrGlobalMutability.ReadOnly, 3, true)]
  [TestCase(IrGlobalMutability.ReadOnly, 4, false)]
  [TestCase(IrGlobalMutability.Mutable, 3, false)]
  public void AnArrayInAGlobal_CountsWhereTheSourceNeverWritesItAgain(IrGlobalMutability mutability, int index, bool isInside) {
    var global = new IrGlobal("G", _ints, New(4)) { Mutability = mutability };
    var (module, element) = Module(_ints, index, Call("g", new IrGlobalRef(global)));
    Assert.That(IsInside(module with { Globals = [global] }, element), Is.EqualTo(isInside));
  }

  [Test]
  public void WhatACallerWasGiven_GoesOnToTheFunctionItCalls_WhereverTheyStand([Values] bool isReversed) {
    var (module, element) = Module(_ints, 3, Call("h", New(4)), others: Hidden(Function("h", IrType.I32, [L("x", _ints)], new IrReturn(Call("g", R(L("x", _ints)))))));
    Assert.That(IsInside(isReversed ? module with { Functions = [.. module.Functions.Reverse()] } : module, element), Is.True);
  }

  /// <summary>A function others may call is given any array; so is one that is a value.</summary>
  [TestCase("public")]
  [TestCase("a value")]
  [TestCase("a default")]
  [TestCase("calls itself through another one")]
  [TestCase("nobody calls it")]
  public void AFunctionWhoseCallsAreNotAllKnown_KeepsItsTests(string kind) {
    var (s, two) = (R(L("s", _ints)), IrType.Function(IrType.I32, [_ints]));
    var (module, element) = Module(_ints, 3, kind == "nobody calls it" ? I(1) : Call("g", New(4)),
      kind switch {
        "calls itself through another one" => [new IrExprStmt(Call("h", s))],
        _ => []
      },
      kind == "a value" ? [new IrDeclare(L("v", two), new IrFunctionRef(two, "g"))] : [],
      kind == "calls itself through another one" ? [Hidden(Function("h", IrType.I32, [L("x", _ints)], new IrReturn(Call("g", R(L("x", _ints))))))] : []);
    var function = module.Functions[^1];
    if (kind is "public" or "a default")
      module = module with { Functions = [.. module.Functions.SkipLast(1), kind == "public" ? function with { IsPublic = true } : function with { Defaults = [new IrNull(_ints)] }] };
    Assert.That(IsInside(module, element), Is.False);
  }

  /// <summary>A function that calls itself has what every call passes, its own with them: three arrays that move on by one are all unknown after three calls where the last one is.</summary>
  [TestCase("s0 s1 s2", 4, 6, 5)]
  [TestCase("s1 s2 s0", 4, 4, 4)]
  [TestCase("s0 s2 s1", 4, 5, 5)]
  [TestCase("s0 s1 2", 4, 6, 2)]
  [TestCase("s1 s2 2", 2, 2, 2)]
  [TestCase("s1 s2 ?", 0, 0, 0)]
  [TestCase("s0 s1 ?", 4, 6, 0)]
  public void AFunctionThatCallsItself_HasWhatAllCallsPass(string passed, int first, int second, int third) {
    var (n, lengths) = (L("n", IrType.I32), new[] { 4, 6, 5 });
    var parameters = Enumerable.Range(0, 3).Select(index => L($"s{index}", _ints)).ToArray();
    var elements = parameters.Select(parameter => Enumerable.Range(0, 7).Select(index => At(R(parameter), I(index))).ToList()).ToList();
    var own = passed.Split(' ').Select(name => name switch { "?" => new IrNewArray(_ints, R(n)), "2" => New(2), _ => (IrExpr)R(parameters[name[1] - '0']) });
    var module = new IrModule("M", [
      Function("f", IrType.I32, [n], new IrReturn(Call("g", [.. lengths.Select(length => New(length)), R(n)]))),
      Hidden(Function("g", IrType.I32, [.. parameters, n], new IrIf(Bin(IrBinaryOp.Less, I(0), R(n)), Block(new IrReturn(Call("g", [.. own, Bin(IrBinaryOp.Subtract, R(n), I(1))]))), null), new IrReturn(elements.SelectMany(element => element).Aggregate(Both))))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var (known, ranges) = (CppListStores.Known(module), new CppProvenRanges(module));
    Assert.That(elements.Select(row => row.Count(element => IrTree.Operands(element).ToList() is var at && known.IsInside(at[0], at[1], ranges))), Is.EqualTo(new[] { first, second, third }));
  }

  /// <summary>What a function gives back by calling itself is as long as what another return gives; a method tells as much as a function.</summary>
  [TestCase("private static int[] Made(int n, int m) { if (n > m) return Made(m, n); var r = new int[4]; r[n & 3] = m; return r; }", false)]
  [TestCase("private static int[] Made(int n, int m) { if (n > m) return Made(m, n); var r = new int[3]; r[n & 1] = m; return r; }", true)]
  [TestCase("private static int[] Made(int n, int m) { if (n == m) n++; return Made(m, n); }", true)]
  public void AnArrayAFunctionGivesBack_IsAsLongAsTheOnesItMakes(string made, bool isTested)
    => Assert.That(Text($"public static class C {{ {made} public static int F(int n) {{ var a = Made(n, 3); var s = 0; for (var i = 0; i < 4; ++i) s += a[i] * i; return s; }} }}").Contains("ply_at(", StringComparison.Ordinal), Is.EqualTo(isTested));

  /// <summary>A function that gives back a new array on one path and a parameter on another gives the shorter of them, also where it calls itself with the parameters in another order.</summary>
  [TestCase("if (n > m) return a; return new int[5];", 4)]
  [TestCase("if (n > m) return a; if (n == m) return b; return new int[5];", 3)]
  [TestCase("if (n > m) return a; if (n == m) return b; return new int[2];", 2)]
  [TestCase("return n > m ? new int[6] : new int[2];", 2)]
  [TestCase("return n > m ? a : b;", 3)]
  [TestCase("if (n > m) return G(b, a, m, n); if (n == m) return a; return b;", 3)]
  [TestCase("if (n > m) return G(b, a, m, n); return new int[5];", 5)]
  [TestCase("if (n > m) return G(b, a, m, n); return a;", 0, Description = "the other parameter may be shorter")]
  [TestCase("if (n > m) return G(new int[1], b, m, n); return a;", 0)]
  [TestCase("if (n > m) return a; return new int[m];", 0)]
  [TestCase("a = new int[m]; if (n > m) return a; return new int[5];", 0)]
  [TestCase("if (n > m) return new int[Math.Min(n, m)]; return new int[5];", 0)]
  public void AResultOfSeveralPaths_IsAsLongAsTheShortest(string body, int least) {
    var module = ImportCSharp($"using System; public static class C {{ static int[] G(int[] a, int[] b, int n, int m) {{ {body} }} public static int F(int n) {{ var r = G(new int[4], new int[3], n, n); return {string.Join(" + ", Enumerable.Range(0, 7).Select(index => $"r[{index}]"))}; }} }}");
    var (known, ranges) = (CppListStores.Known(module), new CppProvenRanges(module));
    // An element that was read shows those in front of it to be there, so each is asked for by itself.
    var loads = IrTree.Nodes(module.Functions.Single(function => function.Name.EndsWith('F')).Body).OfType<IrArrayLoad>().ToList();
    Assert.That(loads.Count, Is.EqualTo(7));
    Assert.That(loads.Count(load => known.IsInside(load.Array, load.Index, ranges)), Is.EqualTo(least));
  }

  /// <summary>The array that was passed is not the one a later argument leaves in the variable.</summary>
  [TestCase(false, 9)]
  [TestCase(true, 0)]
  public void AResultWhoseArgumentWritesAVariable_IsNotKnown(bool writes, int least) {
    var (a, r, x, y) = (L("a", _ints), L("r", _ints), L("x", _ints), L("y", _ints));
    var elements = Enumerable.Range(0, 10).Select(index => At(R(r), I(index))).ToList();
    var module = new IrModule("M", [
      Function("f", IrType.I32, [], new IrDeclare(a, New(writes ? 4 : 9)), new IrDeclare(r, new IrCall("g", _ints, [R(a), writes ? new IrBind(a, New(9)) : New(9)])), new IrReturn(elements.Aggregate(Both))),
      Hidden(Function("g", _ints, [x, y], new IrReturn(R(x))))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var (known, ranges) = (CppListStores.Known(module), new CppProvenRanges(module));
    Assert.That(elements.Count(element => IrTree.Operands(element).ToList() is var at && known.IsInside(at[0], at[1], ranges)), Is.EqualTo(least));
  }

  /// <summary>Legalization may still call a function of a library with another array.</summary>
  [Test]
  public void AFunctionOfALibrary_KeepsItsTestsUntilTheModuleIsComplete([Values] bool isComplete) {
    var (module, element) = Module(_ints, 3, Call("g", New(4)));
    module = module with { Implementations = [("g", "Ply.Lib.g")] };
    var at = IrTree.Operands(element).ToList();
    Assert.That(CppListStores.Known(module, isComplete).IsInside(at[0], at[1], new CppProvenRanges(module)), Is.EqualTo(isComplete));
  }

  /// <summary>A variable that is given what a function made from its array is as long as the function says.</summary>
  [TestCase("a = Same(a, n);", false)]
  [TestCase("a = Same(a, n); a = Same(a, 3);", false)]
  [TestCase("a = n > 3 ? Same(a, n) : new int[7];", false)]
  [TestCase("a = n > 3 ? Same(a, n) : new int[n];", true)]
  public void AVariableGivenWhatWasMadeFromIt_KeepsItsLength(string body, bool isTested)
    => Assert.That(Text($"public static class C {{ {Step} public static int F(int n) {{ var a = new int[4]; {body} return a[3]; }} }}").Replace("*", "", StringComparison.Ordinal).Contains("ply_at(a, 3)", StringComparison.Ordinal), Is.EqualTo(isTested));

  [TestCase(4, false)]
  [TestCase(3, true)]
  public void AnArrayAMethodGivesBack_IsAsLongAsTheOneItMakes(int length, bool isTested)
    => Assert.That(Text($"public sealed class C {{ private int _k = 3; private int[] Made(int n) {{ var r = new int[{length}]; r[n & 1] = this._k++; return r; }} public int F(int n) {{ var a = this.Made(n); var s = 0; for (var i = 0; i < 4; ++i) s += a[i] * i; return s; }} }}").Contains("ply_at(", StringComparison.Ordinal), Is.EqualTo(isTested));

  private const string Step = "private static int[] Step(int[] s, int n) { var r = new int[4]; for (var i = 0; i < 4; ++i) r[i] = s[i] * n; return r; } private static int[] Same(int[] s, int n) { s[0] += n; return s; } private static int[] Short(int n) { var r = new int[3]; r[n & 1] = n; return r; }";

  /// <summary>A variable a loop gives other arrays keeps the length of the first one where each of the others has it, also where that depends on the variable itself or on another one.</summary>
  [TestCase("a = Step(a, i);", false)]
  [TestCase("a = Same(a, i);", false)]
  [TestCase("a = new int[5]; a[i & 3] = n;", false)]
  [TestCase("if (i == 2) a = Step(b, i); else b = Same(a, n);", false)]
  [TestCase("for (var j = 0; j < n; ++j) a = Same(Step(a, j), i);", false)]
  [TestCase("a = Short(i);", true)]
  [TestCase("a = b; b = Short(i);", true)]
  [TestCase("if (i == 2) a = new int[n];", true)]
  [TestCase("foreach (var x in rows) a = x;", true)]
  public void AVariableALoopGivesArrays_KeepsTheLengthTheyAllHave(string body, bool isTested) {
    var text = Text($"public static class C {{ {Step} public static int F(int n, int[][] rows) {{ var a = new int[4]; var b = new int[4]; b[1] = n; for (var i = 0; i < n; ++i) {{ {body} }} return a[3] * 10 + b[0]; }} }}");
    Assert.That(text, isTested ? Does.Match(@"ply_at\([ab], 3\)") : Does.Not.Match(@"ply_at\([ab], 3\)"));
  }

  /// <summary>A list may get shorter in the loop, and a variable an expression writes is not followed.</summary>
  [TestCase(true, "", true)]
  [TestCase(true, "shorter", false)]
  [TestCase(false, "", true)]
  [TestCase(false, "shorter", true)]
  [TestCase(false, "bound", false)]
  public void AListALoopGivesAVariable_KeepsItsLengthWhereNoneGetsShorter(bool isList, string what, bool isInside) {
    var (a, k, i) = (L("a", isList ? _list : _ints), L("k", _list), L("i", IrType.I32));
    IrExpr Made() => isList ? ListOf(3) : New(3);
    var element = At(R(a), I(2));
    List<IrStmt> body = [new IrAssign(a, Made()), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1)))];
    if (what == "shorter")
      body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), [R(k)])));
    else if (what == "bound")
      body.Add(new IrExprStmt(new IrArrayLength(new IrBind(a, Made()))));
    var module = new IrModule("M", [Function("f", IrType.I32, [], new IrDeclare(k, ListOf(3)), new IrDeclare(a, Made()), new IrDeclare(i, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(i), I(5)), Block([.. body])), new IrReturn(element))]);
    Assert.That(IsInside(module, element), Is.EqualTo(isInside));
  }

  [Test]
  public void AParameterThatIsWritten_IsAnotherArray() {
    var (module, element) = Module(_ints, 3, Call("g", New(4)), [new IrAssign(L("s", _ints), New(2))]);
    Assert.That(IsInside(module, element), Is.False);
  }

  /// <summary>An array keeps its length whatever is evaluated behind it; a list may get shorter, before the function runs or in it.</summary>
  [TestCase(false, "nothing", true)]
  [TestCase(true, "nothing", true)]
  [TestCase(true, "a later argument", false)]
  [TestCase(true, "the function", false)]
  [TestCase(false, "a later argument", true)]
  public void AListThatMayGetShorter_IsNotKnown(bool isList, string what, bool isInside) {
    var (type, k) = (isList ? _list : _ints, L("k", _list));
    var (s, n) = (L("s", type), L("m", IrType.I32));
    IrExpr Last(IrLocal list) => new IrCoalesce(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), [R(list)]), I(0));
    var element = At(R(s), I(2));
    var module = new IrModule("M", [
      Function("f", IrType.I32, [], new IrDeclare(k, ListOf(3)), new IrDeclare(L("a", type), isList ? R(k) : New(3)), new IrReturn(Call("g", R(L("a", type)), what == "a later argument" ? Last(k) : I(1)))),
      Hidden(Function("g", IrType.I32, [s, n], [.. what == "the function" ? new IrStmt[] { new IrExprStmt(Last(s)) } : [], new IrReturn(Both(element, R(n)))]))
    ]);
    Assert.That(IsInside(module, element), Is.EqualTo(isInside));
  }

  // ---- the C++ ----

  private static string Text(string members) {
    var text = CppEmitter.Emit(Legalize(ImportCSharp($"using System; using System.Collections.Generic; {members}"), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");
    return text[int.Max(0, text.LastIndexOf("} // namespace\n", StringComparison.Ordinal))..];
  }

  private const string Turn = "static void Turn(int[] s, int k) { var t = s[0]; for (var i = 0; i < 3; ++i) s[i] = s[i + 1] ^ k; s[3] = t; }";

  [Test]
  public void ARoundFunction_IsWrittenWithoutTests()
    => Assert.That(Text($"public static class C {{ {Turn} public static int F(int n) {{ var a = new int[4]; a[0] = n; var b = new int[6]; for (var r = 0; r < 5; ++r) {{ Turn(a, r); Turn(b, n); }} return a[0] + b[3]; }} }}"),
      Does.Not.Contain("ply_at(").And.Contain("s[3] = t;"));

  [Test]
  public void AMethodOnlyItsClassCalls_IsWrittenWithoutTests()
    => Assert.That(Text("public sealed class C { private int _k = 3; private int Mix(int[] s, int n) { for (var i = 0; i < 4; ++i) this._k += s[i] * n; return this._k; } public int F(int n) => this.Mix(new int[4], n) + this.Mix(new int[5], 2); }"),
      Does.Not.Contain("ply_at(").And.Contain("s[i]"));

  /// <summary>A bound method may be called with any array.</summary>
  [Test]
  public void AMethodThatIsAValue_KeepsItsTests()
    => Assert.That(Text("public sealed class C { private int _k = 3; private int Mix(int[] s) { for (var i = 0; i < 4; ++i) this._k += s[i]; return this._k; } public Func<int[], int> F() { this.Mix(new int[4]); return this.Mix; } }"), Does.Contain("ply_at("));

  /// <summary>The list a sequence reads may be shorter by the time it is asked for an element.</summary>
  [Test]
  public void ASequence_KeepsItsTests() {
    var s = L("s", _list);
    var element = At(R(s), I(2));
    var sequence = IrType.Sequence(IrType.I32, true);
    var module = new IrModule("M", [
      Function("f", IrType.I32, [], new IrDeclare(L("q", sequence), new IrCall("g", sequence, [ListOf(3)])), new IrReturn(I(1))),
      Hidden(Function("g", sequence, [s], new IrYield(element)))
    ]);
    Assert.That(IsInside(module, element), Is.False);
  }

  /// <summary>A test of the index goes where every caller answers it, and the values stay.</summary>
  [TestCase(4, 2)]
  [TestCase(3, 3)]
  public void ATestEveryCallerAnswers_IsLeftOut(int length, int tests) {
    var s = L("s", _ints);
    IrExpr Tested(int index) => new IrConditional(Bin(IrBinaryOp.Less, I(index), new IrArrayLength(R(s))), At(R(s), I(index)), I(-7));
    var module = new IrModule("M", [
      Function("f", IrType.I32, [L("n", IrType.I32)], new IrReturn(Both(Call("g", New(5)), Call("g", New(length))))),
      Hidden(Function("g", IrType.I32, [s], new IrReturn(Both(Both(Tested(3), Tested(4)), Tested(9)))))
    ]);
    var changed = CppDecidedSizes.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(changed.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Count(node => node is IrArrayLength), Is.EqualTo(tests));
    Assert.That(IrInterpreter.Run(changed, "f", [IrValue.Of(IrType.I32, 1)]).Value, Is.EqualTo(IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, 1)]).Value));
  }

  /// <summary>An index that counts down from the last element of an array every call passes (#4878): a loop that replaces the array by a shorter one keeps the test, though the shorter one is as long as every caller's.</summary>
  [TestCase("", false)]
  [TestCase(" s = new int[6];", true)]
  [TestCase(" s = new int[4];", true)]
  public void AnIndexThatCountsDown_IsTestedWhereTheArrayIsReplaced(string replaced, bool isTested) {
    var source = CppFrameArrayTests.Source(ImportCSharp($"public static class C {{ static int Sum(int[] s) {{ var t = 1; for (var i = s.Length - 1; i >= 0; --i) {{ t = t * 3 + s[i];{replaced} }} return t; }} public static int F(int n) => Sum(new int[4]) + Sum(new int[6]) + n; }}"), CppProfile.Cpp20);
    Assert.That(source, isTested ? Does.Contain("ply_at(s, i)") : Does.Contain("s[static_cast<std::size_t>(i)]").Or.Contain("s[i]"));
  }
}
