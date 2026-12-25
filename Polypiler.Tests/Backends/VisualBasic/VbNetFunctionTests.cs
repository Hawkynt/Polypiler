using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Function values and statements inside an expression in Visual Basic .NET (#3293): lambdas,
/// <c>AddressOf</c>, <c>Func</c> and <c>Action</c>, compiled by Roslyn with the options of the project.
/// The C# compiler's build of the C# fixtures and node, for the scripts, are the oracles.
/// </summary>
[TestFixture]
internal sealed class VbNetFunctionTests {

  /// <summary>Closures of loops, statements under a conditional, under <c>&amp;&amp;</c> and in a loop's condition.</summary>
  private const string Script = """
    /** @param {number} n @returns {number} */
    export function captured(n) { const fs = []; for (let i = 0; i < n; i++) fs.push(() => i); let t = 0; for (const f of fs) t = t * 10 + f(); return t; }
    /** @param {number} n @returns {number} */
    export function shared(n) { const fs = []; for (var i = 0; i < n; i++) fs.push(() => i); let t = 0; for (const f of fs) t = t * 10 + f(); return t; }
    /** @param {number} n @returns {number} */
    export function jumps(n) {
      const fs = [];
      for (let i = 0; i < n; i++) {
        if (i === 1) { i++; fs.push(() => i); continue; }
        if (i === 5) break;
        if (i === 7) return -1;
        fs.push(() => i * 2);
        i += 0;
      }
      let t = 0;
      for (const f of fs) t = t * 10 + f();
      return t;
    }
    /** @param {number} n @returns {number} */
    export function skips(n) { const fs = []; for (let i = 0; i < n; i++) { if (i === 1) continue; fs.push(() => i); } let t = 0; for (const f of fs) t = t * 10 + f(); return t; }
    /** @param {number} n @returns {number} */
    export function stepless(n) { const fs = []; for (let i = 0; i < n;) { i++; fs.push(() => i); if (i === 2) continue; i += 0; } let t = 0; for (const f of fs) t = t * 10 + f(); return t; }
    /** @param {number} n @returns {number} */
    export function leaves(n) { const fs = []; for (let i = 0; i < n; i++) { fs.push(() => i); if (i === 2) { i = 8; return fs[2]() * 10 + fs[0](); } } return fs.length; }
    /** @param {number} n @returns {number} */
    export function elements(n) { const xs = [3, 1, 2]; const fs = []; for (const x of xs) fs.push(() => x * n); let t = 0; for (const f of fs) t = t * 10 + f(); return t; }
    /** @param {number} n @returns {number} */
    export function comma(n) { let i = 0; let s = 0; const a = [5, 6, 7, 8]; while (i < n) { s = s * 10 + (n > 2 ? a[i++] : (i++, 0)); } return s * 10 + i; }
    /** @param {number} n @returns {number} */
    export function condition(n) { let k = 0; let s = 0; while (k < 10 && (k++, s += k, s < n)) s++; return s * 100 + k; }
    """;

  /// <summary>The values node 22 gives for <see cref="Script"/>.</summary>
  private static readonly (string Function, double[] Arguments, double[] Values)[] _node = [
    ("captured", [0, 1, 2, 3, 4, 6, 9], [0, 0, 1, 12, 123, 12345, 12345678]),
    ("shared", [0, 1, 2, 3, 4, 6, 9], [0, 1, 22, 333, 4444, 666666, 999999999]),
    ("jumps", [0, 1, 2, 3, 4, 6, 9], [0, 0, 2, 2, 26, 268, 268]),
    ("skips", [0, 1, 2, 3, 4, 6, 9], [0, 0, 0, 2, 23, 2345, 2345678]),
    ("stepless", [0, 1, 2, 3, 4, 6, 9], [0, 1, 12, 123, 1234, 123456, 123456789]),
    ("leaves", [0, 1, 2, 3, 4, 6, 9], [0, 1, 2, 80, 80, 80, 80]),
    ("elements", [0, 1, 2, 3, 4, 6, 9], [0, 312, 624, 936, 1248, 1872, 2808]),
    ("comma", [0, 1, 2, 3, 4], [0, 1, 2, 5673, 56784]),
    ("condition", [0, 1, 2, 3, 4, 6, 9], [101, 101, 402, 402, 402, 803, 1304])
  ];

  private static readonly IrType _intToInt = IrType.Function(IrType.I32, IrType.I32);

  private static VisualBasicProfile Profile(bool removeIntegerChecks) => VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    return result.Module ?? throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
  }

  private static string Source(IrModule module, VisualBasicProfile? profile = null) {
    var translation = VbNetFixtures.Translate(module, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  /// <summary>A module as it stands, without the optimizer, which would inline what is tested.</summary>
  private static string Emitted(IrModule module, VisualBasicProfile? profile = null) {
    profile ??= VisualBasicProfile.VbNetLatest;
    Assert.That(VisualBasicEmitter.Check(module, profile), Is.Empty);
    return VisualBasicEmitter.Emit(module, profile)[0].Content;
  }

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrFunction F(string name, IrLocal[] parameters, IrLocal[] locals, IrType result, params IrStmt[] body) => new(name, true, result, [.. parameters], [.. locals], new IrBlock(body));

  /// <summary><c>x => x + by</c>, whose body only returns.</summary>
  private static IrLambda Adder(IrExpr by) {
    var x = new IrLocal("x", IrType.I32);
    return IrLambda.Of([x], IrType.I32, [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, R(x), by))]));
  }

  /// <summary>#3293, test design 1: the fixtures of functions compute what .NET computes, optimized and as they stand.</summary>
  [Test]
  public void TheFixtures_ComputeWhatDotNetComputes([Values] bool removeIntegerChecks, [Values("Closures", "Sort", "Accumulate")] string file, [Values] bool isOptimized) {
    var module = FunctionsFixtures.Imported(file);
    var source = isOptimized ? Source(module, Profile(removeIntegerChecks)) : Emitted(module, Profile(removeIntegerChecks));
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var (_, className, call) in FunctionsFixtures.Calls().Where(entry => entry.File == file))
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InvokedOutcome(FunctionsFixtures.Compiled(className, call.Method), call)), $"{call}\n{source}");
    });
  }

  /// <summary>#3293, test design 2 and 3: closures of loops and statements inside an expression give what node gives.</summary>
  [Test]
  public void AScript_ComputesWhatNodeComputes([Values] bool removeIntegerChecks, [Values("vbnet/vb10", "vbnet/vb16.9")] string profile) {
    var target = VisualBasicProfile.Parse(profile) with { RemoveIntegerChecks = removeIntegerChecks };
    var source = Source(Imported(Script), target);
    var assembly = VbNetFixtures.Load(source, target, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var (function, arguments, values) in _node)
        Assert.That(arguments.Select(argument => VbNetFixtures.Procedure(assembly, function).Invoke(null, [argument])), Is.EqualTo(values), $"{function}\n{source}");
    });
  }

  /// <summary>#3293, test design 3: the variable of a pass is a copy, written back in a <c>Finally</c> only where the body writes it.</summary>
  [Test]
  public void AVariableOfEveryPass_IsACopy() {
    var source = Source(Imported(Script));
    string Text(string name) => source[source.IndexOf($"Function {name}(", StringComparison.Ordinal)..].Split("End Function\n\n")[0];
    Assert.Multiple(() => {
      Assert.That(Text("captured"), Does.Contain("Dim i2 As Double = i\n").And.Contain("fs.Add(Function() i2)").And.Not.Contain("Finally"));
      Assert.That(Text("[shared]"), Does.Contain("fs.Add(Function() i)"));
      Assert.That(Text("jumps"), Does.Contain("Finally\n").And.Contain("i = i2\n"));
      Assert.That(Text("condition"), Does.Contain("(Function() As Boolean\n").And.Contain("End Function)()"));
    });
  }

  /// <summary>The parameters and the result of a function type: how many it takes, and whether it gives one.</summary>
  private static IrModule OfArity(int count, bool isAction) {
    var type = IrType.Function(new IrFunctionType([.. Enumerable.Repeat(IrType.I32, count)], isAction ? IrType.Void : IrType.I32));
    var f = new IrLocal("f", type);
    return new("M", [F("Empty", [f], [], IrType.Bool, new IrReturn(new IrIsNull(R(f))))]);
  }

  /// <summary>#3293, test design 4: <c>Func</c> and <c>Action</c> by arity and framework.</summary>
  [TestCase("net2.0", 0, false, null)]
  [TestCase("net2.0", 0, true, null)]
  [TestCase("net2.0", 1, true, "System.Action(Of Integer)")]
  [TestCase("net2.0", 1, false, null)]
  [TestCase("net2.0", 2, true, null)]
  [TestCase("net3.5", 0, true, "System.Action")]
  [TestCase("net3.5", 0, false, "System.Func(Of Integer)")]
  [TestCase("net3.5", 4, false, "System.Func(Of Integer, Integer, Integer, Integer, Integer)")]
  [TestCase("net3.5", 4, true, "System.Action(Of Integer, Integer, Integer, Integer)")]
  [TestCase("net3.5", 5, false, null)]
  [TestCase("net4.6", 5, true, "System.Action(Of Integer, Integer, Integer, Integer, Integer)")]
  [TestCase("net4.6", 16, true, "System.Action(Of Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer, Integer)")]
  [TestCase("net4.6", 17, true, null)]
  [TestCase("net10.0", 17, false, null)]
  public void AFunctionType_IsWrittenAsTheFrameworkHasIt(string framework, int count, bool isAction, string? written) {
    var profile = VisualBasicProfile.Parse("vbnet/vb16.9/" + framework);
    var module = OfArity(count, isAction);
    if (written is null) {
      Assert.That(VisualBasicEmitter.Check(module, profile).Select(problem => problem.ToString()), Is.Not.Empty.And.All.Contains("PLY2656: type 'fn("));
      return;
    }

    var source = Emitted(module, profile);
    Assert.That(source, Does.Contain($"ByVal f As {written})"));
    Assert.That(VbNetFixtures.Complaints(source, profile, ReferenceAssemblies.Of(framework)), Is.Empty, source);
  }

  /// <summary>#3293, test design 5: the arguments of a call of nothing are evaluated before it traps.</summary>
  [Test]
  public void ACallOfNothing_TrapsAfterTheArguments() {
    var seen = new IrGlobal("Seen", IrType.I32, I(0));
    var f = new IrLocal("f", _intToInt);
    var module = new IrModule("M", [
      new("Mark", false, IrType.I32, [], [], new IrBlock([new IrGlobalAssign(seen, I(7)), new IrReturn(I(1))])),
      F("Call", [f], [], IrType.I32, new IrReturn(new IrInvoke(IrType.I32, R(f), [new IrCall("Mark", IrType.I32, [])]))),
      F("Last", [], [], IrType.I32, new IrReturn(new IrGlobalRef(seen)))
    ]) { Globals = [seen] };
    var assembly = VbNetFixtures.Load(Emitted(module));
    Assert.That(() => VbNetFixtures.Procedure(assembly, "Call").Invoke(null, [null]), Throws.InstanceOf<TargetInvocationException>().With.InnerException.InstanceOf<NullReferenceException>());
    Assert.That(VbNetFixtures.Procedure(assembly, "Last").Invoke(null, []), Is.EqualTo(7));
  }

  /// <summary>#3293, test design 6: a lambda and a function where a type is given to them and where none is.</summary>
  [Test]
  public void AFunctionValue_TakesItsTypeWhereNothingGivesIt() {
    IrLocal a = new("a", IrType.I32), f = new("f", _intToInt), fs = new("fs", IrType.Array(_intToInt)), v = new("v", IrType.I32);
    var twice = new IrFunctionRef(_intToInt, "Twice");
    IrInvoke Call(IrExpr callee, IrExpr argument) => new(IrType.I32, callee, [argument]);
    var stored = new IrGlobal("Stored", _intToInt, null);
    var module = new IrModule("M", [
      new("Twice", false, IrType.I32, [v], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Multiply, R(v), I(2)))])),
      new("Apply", false, IrType.I32, [f, a], [], new IrBlock([new IrReturn(Call(R(f), R(a)))])),
      F("Branch", [a], [], IrType.I32, new IrReturn(Call(new IrConditional(new IrBinary(IrBinaryOp.Greater, R(a), I(1)), twice, Adder(R(a))), R(a)))),
      F("AtOnce", [a], [], IrType.I32, new IrReturn(Call(Adder(I(5)), Call(twice, R(a))))),
      F("Passed", [a], [], IrType.I32, new IrReturn(new IrBinary(IrBinaryOp.Add, new IrCall("Apply", IrType.I32, [Adder(I(1)), R(a)]), new IrCall("Apply", IrType.I32, [twice, R(a)])))),
      F("Element", [a], [fs], IrType.I32, new IrDeclare(fs, new IrNewArray(fs.Type, I(2))), new IrStore(R(fs), I(0), twice), new IrStore(R(fs), I(1), Adder(I(3))), new IrReturn(Call(new IrArrayLoad(R(fs), I(1)), Call(new IrArrayLoad(R(fs), I(0)), R(a))))),
      F("Kept", [a], [], IrType.I32, new IrGlobalAssign(stored, Adder(R(a))), new IrExprStmt(Call(new IrGlobalRef(stored), I(1))), new IrReturn(Call(new IrGlobalRef(stored), I(1)))),
      F("Same", [], [], IrType.Bool, new IrReturn(new IrReferenceEquals(twice, twice))),
      F("None", [], [], IrType.Bool, new IrReturn(new IrIsNull(Adder(I(1)))))
    ]) { Globals = [stored] };
    var source = Emitted(module);
    var assembly = VbNetFixtures.Load(source);
    object? Value(string name, params object[] arguments) => VbNetFixtures.Procedure(assembly, name).Invoke(null, arguments);
    Assert.Multiple(() => {
      Assert.That(new[] { Value("Branch", 4), Value("Branch", 1), Value("AtOnce", 4), Value("Passed", 4), Value("Element", 4), Value("Kept", 4) }, Is.EqualTo(new object[] { 8, 2, 13, 13, 11, 5 }), source);
      Assert.That(new[] { Value("Same"), Value("None") }, Is.EqualTo(new object[] { true, false }), source);
      Assert.That(source, Does.Contain("Apply(Function(x As Integer) x + 1, a) + Apply(AddressOf Twice, a)"));
      Assert.That(source, Does.Contain("If(a > 1, New System.Func(Of Integer, Integer)(AddressOf Twice), New System.Func(Of Integer, Integer)(Function(x As Integer) x + a)).Invoke(a)"));
    });
  }

  /// <summary>#3293, test design 6: methods of an object, of a class and of an interface as values, and a function value in a field and a property.</summary>
  [Test]
  public void AMethod_IsBoundToItsObject([Values] bool removeIntegerChecks) {
    var module = PrototypeFixture.Import("S.cs", """
      #nullable disable
      using System;
      public interface IScale { int Apply(int v); }
      public class Scale : IScale { private readonly int _by; public Scale(int by) { this._by = by; } public virtual int Apply(int v) => v * this._by; public static int Half(int v) => v / 2; public Func<int, int> Own() => this.Apply; public Func<int, int> Later(int more) => v => this._by * v + more; }
      public class Shifted : Scale { public Shifted(int by) : base(by) { } public override int Apply(int v) => base.Apply(v) + 1; }
      public class Holder { public Func<int, int> F; public Func<int, int> P { get; set; } public Action<int> A; public int Last; public Holder(Func<int, int> f) { this.F = f; this.P = f; this.A = v => this.Last = v; } }
      public static class S {
        public static int Direct(int v) { Func<int, int> f = new Scale(3).Apply; return f(v); }
        public static int Virtual(int v) { Scale s = new Shifted(3); Func<int, int> f = s.Apply; s = null; return f(v); }
        public static int Contract(int v) { IScale s = new Shifted(4); Func<int, int> f = s.Apply; return f(v); }
        public static int Shared(int v) { Func<int, int> f = Scale.Half; return f(v); }
        public static int Me(int v) => new Shifted(2).Own()(v) * 100 + new Scale(5).Later(1)(v);
        public static int Fields(int v) { var h = new Holder(x => x + 1); h.P = x => x * h.F(x); h.A(v); return h.P(v) * 100 + h.Last; }
      }
      """);
    var source = Source(module, Profile(removeIntegerChecks));
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    Assert.That(new[] { "Direct", "Virtual", "Contract", "Shared", "Me", "Fields" }.Select(name => VbNetFixtures.Procedure(assembly, name).Invoke(null, [6])),
      Is.EqualTo(new object[] { 18, 19, 25, 3, 1331, 4206 }), source);
  }

  /// <summary>#3293, test design 6: a jump inside a lambda leaves the loops of the lambda alone, and its variables have names of their own.</summary>
  [Test]
  public void ALambda_HasLoopsAndNamesOfItsOwn([Values] bool removeIntegerChecks) {
    var module = PrototypeFixture.Import("Snippet.cs", "#nullable disable\nusing System;\n" + PrototypeFixture.Wrap("""
      public static int F(int n) {
        var total = 0;
        for (var i = 0; i < n; i++) {
          if (i == 1) continue;
          Func<int, int> sum = limit => { var s = 0; for (var j = 0; j < 9; j++) { if (j == 2) continue; if (j == limit) break; s += j; } return s; };
          Action<int> add = v => { if (v == 0) return; total += v; };
          add(sum(i));
          add(1);
        }
        return total;
      }
      """));
    foreach (var source in new[] { Source(module, Profile(removeIntegerChecks)), Emitted(module, Profile(removeIntegerChecks)) })
      Assert.That(new[] { 0, 1, 2, 5 }.Select(n => VbNetFixtures.Procedure(VbNetFixtures.Load(source, null, removeIntegerChecks), "F").Invoke(null, [n])), Is.EqualTo(new[] { 0, 1, 1, 43 }), source);
  }

  /// <summary>#3293: the element of a checked loop over a list is a variable of its pass, for a language version that shares it by a copy; a list a closure may replace is read once.</summary>
  [Test]
  public void TheElementOfALoop_IsAVariableOfItsPass([Values("vbnet/vb10", "vbnet/vb11")] string name) {
    var profile = VisualBasicProfile.Parse(name);
    var module = PrototypeFixture.Import("Snippet.cs", "#nullable disable\nusing System;\nusing System.Collections.Generic;\n" + PrototypeFixture.Wrap("""
      public static int F(int n) { var xs = new List<int>(); for (var i = 0; i < n; i++) xs.Add(i + 1); var fs = new List<Func<int>>(); foreach (var x in xs) fs.Add(() => x); var t = 0; foreach (var f in fs) t = t * 10 + f(); return t; }
      """));
    var source = Emitted(module, profile);
    Assert.That(source, name == "vbnet/vb10" ? Does.Contain("Dim x As Integer = item\n") : Does.Not.Contain("item"));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile), "F").Invoke(null, [3]), Is.EqualTo(123), source);
  }

  /// <summary>A live loop over a list a closure replaces goes on over the list it began with.</summary>
  [Test]
  public void ALiveLoop_KeepsTheListItBeganWith() {
    var module = Imported("""
      /** @param {number} n @returns {number} */
      export function f(n) { let xs = [1, 2, 3]; xs.push(n); const swap = () => { xs = [9]; xs.push(9); }; let t = 0; for (const x of xs) { t = t * 10 + x; swap(); } return t * 10 + xs.length; }
      """);
    foreach (var source in new[] { Source(module), Emitted(module) })
      Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source), "f").Invoke(null, [4.0]), Is.EqualTo(12342.0), source);
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3293, test design 7 and 8: every profile compiles the fixtures without a warning, or refuses by name what it lacks.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_WritesOrRefusesByName(string name) {
    var profile = VisualBasicProfile.Parse(name);
    foreach (var module in FunctionsFixtures.CSharp.Select(fixture => FunctionsFixtures.Imported(fixture.File)).Append(Imported(Script)))
      foreach (var checks in new[] { true, false }) {
        var checkedProfile = profile with { RemoveIntegerChecks = checks };
        var translation = VbNetFixtures.Translate(module, checkedProfile);
        if (translation.Problems.Count > 0) {
          Assert.That(name, Is.EqualTo("vbnet/vb9").Or.EqualTo("vbnet/vb16.9/net2.0"), string.Join("\n", translation.Problems));
          Assert.That(translation.Problems, Is.All.Contains(name == "vbnet/vb9" ? "PLY2657" : "PLY2656: type 'fn("));
          continue;
        }

        Assert.That(VbNetFixtures.Complaints(translation.Source!, checkedProfile, ReferenceAssemblies.Of(profile.Framework!.Name), checks), Is.Empty, translation.Source);
      }
  }

  /// <summary>#3293, test design 8: Visual Basic 9 has a lambda of one value, and no lambda of statements.</summary>
  [Test]
  public void VisualBasic9_HasLambdasOfOneValueAlone() {
    var profile = VisualBasicProfile.Parse("vbnet/vb9");
    IrLocal a = new("a", IrType.I32);
    var atOnce = new IrModule("M", [F("AtOnce", [a], [], IrType.I32, new IrReturn(new IrInvoke(IrType.I32, Adder(I(5)), [R(a)])))]);
    var source = Emitted(atOnce, profile);
    Assert.That(source, Does.Contain("Return New System.Func(Of Integer, Integer)(Function(x As Integer) x + 5).Invoke(a)"));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile), "AtOnce").Invoke(null, [4]), Is.EqualTo(9));

    var action = IrLambda.Of([], IrType.Void, [], new IrBlock([]));
    var nothing = new IrModule("M", [F("Run", [], [], IrType.Void, new IrExprStmt(new IrInvoke(IrType.Void, action, [])))]);
    Assert.That(VisualBasicEmitter.Check(nothing, profile).Select(problem => problem.ToString()), Has.One.Contains("PLY2657: 'Lambda of statements'"));
    Assert.That(Emitted(nothing), Does.Contain("Call (Sub()\n").And.Contain("End Sub)()\n"));
    Assert.That(VbNetFixtures.Complaints(Emitted(nothing), VisualBasicProfile.VbNetLatest), Is.Empty);

    IrModule Legalized(VisualBasicProfile target) => VisualBasicEmitter.Legalize(Imported(Script), () => throw new InvalidOperationException(), target, FloatMode.Accurate);
    Assert.That(IrBlockValues.Refusals(Legalized(profile), "visualbasic").Select(refusal => refusal.Code), Is.EqualTo(new[] { "PLY0102", "PLY0102" }));
    Assert.That(IrBlockValues.Refusals(Legalized(VisualBasicProfile.Vba7), "visualbasic"), Has.Count.EqualTo(2), "classic Visual Basic has no lambda");
    Assert.That(IrBlockValues.Refusals(Legalized(VisualBasicProfile.VbNetLatest), "visualbasic"), Is.Empty);
  }

}
