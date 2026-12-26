using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// A conditional that is the whole value of its statement and has a statement in a branch is an
/// <c>If … Else</c> in Visual Basic (#3300), compiled by Roslyn with the options of the project. Node is
/// the oracle of the scripts, the IR interpreter that of the modules no script gives.
/// </summary>
[TestFixture]
internal sealed class VbNetSplitConditionalTests {

  /// <summary>A getter and a setter that copy, and conditionals of every place, with the statement in either branch and nested.</summary>
  private const string Script = """
    let total = 0;
    class Cipher {
      constructor() { this._key = null; this._size = 0; }
      get key() { return this._key ? [...this._key] : null; }
      set key(bytes) { this._key = bytes ? [...bytes] : null; this._size = bytes ? bytes.length : 0; }
    }
    /** @param {number} n @returns {number} */
    export function copies(n) { const c = new Cipher(); const none = c.key === null ? 1 : 0; const a = [n, 2, 3]; c.key = a; a[0] = 9; const k = c.key; k[1] = 8; const again = c.key; c.key = null; return none * 1000 + again[0] * 100 + again[1] * 10 + (c.key === null ? 1 : 0); }
    /** @param {number} n @returns {number} */
    export function declared(n) { let k = 0; const v = n > 2 ? (k += 1, k * 2) : (k += 10, k * 3); return v * 100 + k; }
    /** @param {number} n @returns {number} */
    export function first(n) { let k = 0; const v = n > 2 ? (k += 1, k * 2) : 7; return v * 100 + k; }
    /** @param {number} n @returns {number} */
    export function second(n) { let k = 0; let v = 0; v = n > 2 ? 7 : (k += 10, k * 3); return v * 100 + k; }
    /** @param {number} n @returns {number} */
    export function global(n) { let k = 0; total = n > 2 ? (k += 1, k * 2) : (k += 10, k * 3); return total * 100 + k; }
    /** @param {number} n @returns {number} */
    export function nested(n) { let k = 0; for (let i = 0; i < n; i++) { const v = i > 1 ? (k += i, i > 2 ? (k += 100, k) : k * 2) : (k += 5, i > 0 ? k : (k += 3, i === 0 ? (k += 1, k) : 0)); k += v; } return k; }

    """;

  /// <summary>A conditional with a statement in either branch in a lambda, which Visual Basic 9 has no lambda of statements for once it is split.</summary>
  private const string Closed = """
    /** @param {number} n @returns {number} */
    export function closed(n) { let k = 0; const f = x => x > 2 ? (k += x, k * 2) : (k -= x, k); return f(n) * 1000 + f(1) * 10 + f(5); }
    """;

  private static readonly double[] _arguments = [0, 1, 2, 3, 4, 6];

  /// <summary>The values node gives for <see cref="Script"/> and <see cref="Closed"/> at <see cref="_arguments"/>.</summary>
  private static readonly (string Function, double[] Values)[] _node = [
    ("copies", [1021, 1121, 1221, 1321, 1421, 1621]),
    ("declared", [3010, 3010, 3010, 201, 201, 201]),
    ("first", [700, 700, 700, 201, 201, 201]),
    ("second", [3010, 3010, 3010, 700, 700, 700]),
    ("global", [3010, 3010, 3010, 201, 201, 201]),
    ("nested", [0, 18, 46, 144, 494, 2602]),
    ("closed", [-2, -1014, -2026, 6034, 8046, 12070])
  ];

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    return result.Module ?? throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
  }

  private static string Emitted(IrModule module, VisualBasicProfile profile) {
    var translation = VbNetFixtures.Translate(module, profile);
    return translation.Source ?? throw new InvalidOperationException(string.Join("\n", translation.Problems));
  }

  /// <summary>Test design 1 to 4 and 7: node's values without a lambda called where it stands, before Visual Basic 10 too, integer checks on and off.</summary>
  [Test]
  public void EveryPlace_ComputesWhatNodeDoes_WithoutALambdaInPlace([Values("vbnet/vb16.9", "vbnet/vb9")] string name, [Values] bool removeIntegerChecks) {
    var profile = VisualBasicProfile.Parse(name) with { RemoveIntegerChecks = removeIntegerChecks };
    var isOld = name == "vbnet/vb9";
    var source = Emitted(Imported(isOld ? Script : Script + Closed), profile);
    Assert.That(source, Does.Not.Contain("(Function()"));
    var assembly = VbNetFixtures.Load(source, profile, removeIntegerChecks);
    foreach (var (function, values) in _node.Where(row => !isOld || row.Function != "closed"))
      Assert.That(_arguments.Select(argument => VbNetFixtures.Procedure(assembly, function).Invoke(null, [argument])), Is.EqualTo(values), function + "\n" + source);
  }

  /// <summary>Test design 3: a conditional without a statement in a branch stays <c>If(c, a, b)</c>, one with is an <c>If</c>.</summary>
  [TestCase("n > 2 ? n * 2 : 7", true)]
  [TestCase("n > 2 ? (k += 1, k * 2) : 7", false)]
  [TestCase("n > 2 ? 7 : (k += 1, k * 2)", false)]
  public void OnlyABranchWithAStatement_IsSplit(string value, bool isExpression) {
    var source = Emitted(Imported($"/** @param {{number}} n @returns {{number}} */\nexport function f(n) {{ let k = n; const v = {value}; return v * 100 + k; }}\n"), VisualBasicProfile.VbNetLatest);
    Assert.That(source, isExpression ? Does.Contain("If(n > 2.0, ") : Does.Contain("If n > 2.0 Then\n").And.Contain("Else\n"));
  }

  /// <summary>Test design 5: the object a store goes into is taken before its value, which may replace the variable that held it.</summary>
  [Test]
  public void AFieldOfAnObjectTheValueReplaces_KeepsItsObject() {
    var module = Imported("""
      class C { constructor() { this.f = 1; } }
      /** @param {number} n @returns {number} */
      export function f(n) { let c = new C(); const d = c; c.f = n > 2 ? (c = new C(), 5) : 7; return d.f * 10 + c.f; }
      """);
    var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(Emitted(module, VisualBasicProfile.VbNetLatest)), "f");
    Assert.That(new[] { 2.0, 3.0 }.Select(argument => procedure.Invoke(null, [argument])), Is.EqualTo(new[] { 77.0, 51.0 }), "node's values");
  }

  private static IrConst I(int value) => new(IrType.I32, value);

  /// <summary>Test design 5: a declaration whose value names the variable is left to the lambda, as the variable has no value before it.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void ADeclarationWhoseValueNamesItsVariable_IsNotSplit(bool names) {
    IrLocal n = new("n", IrType.I32), v = new("v", IrType.I32), k = new("k", IrType.I32);
    var last = names ? new IrBind(v, new IrLocalRef(k)) : (IrExpr)new IrLocalRef(k);
    var branch = new IrBlockValue(new IrBlock([new IrDeclare(k, I(4))]), last);
    var choice = new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(n), I(2)), branch, I(7));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [n], [v, k], new IrBlock([new IrDeclare(v, choice), new IrReturn(new IrLocalRef(v))]))]);
    var legalized = VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException(), VisualBasicProfile.VbNetLatest, FloatMode.Accurate);
    Assert.That(IrTree.Nodes(legalized.Functions[0].Body).OfType<IrLambda>().Count(), Is.EqualTo(names ? 1 : 0));
  }

  /// <summary>
  /// Test design 5: a store into a field is split where nothing in the function gives the variable that
  /// holds the object another one: no assignment, no binding, no reference to it, in a lambda neither.
  /// </summary>
  [TestCase("none", 0)]
  [TestCase("assigned", 1)]
  [TestCase("bound", 1)]
  [TestCase("referred to", 1)]
  [TestCase("assigned in a lambda", 2)]
  [TestCase("assigned inside an expression", 1)]
  public void AStoreIntoAFieldOfAVariable_IsSplitWhereTheVariableIsNotWritten(string written, int lambdas) {
    var type = new IrClassType("C");
    var field = new IrField("F", IrType.I32, false);
    IrLocal o = new("o", IrType.Object(type)), n = new("n", IrType.I32), k = new("k", IrType.I32);
    var other = new IrNull(IrType.Object(type));
    var assign = new IrAssign(o, other);
    IrStmt[] before = written switch {
      "assigned" => [assign],
      "bound" => [new IrExprStmt(new IrBind(o, other))],
      "referred to" => [new IrExprStmt(new IrCall("G", IrType.Void, [new IrRef(new IrLocalRef(o))]))],
      "assigned in a lambda" => [new IrExprStmt(new IrInvoke(IrType.Void, IrLambda.Of([], IrType.Void, [], new IrBlock([assign])), []))],
      "assigned inside an expression" => [new IrExprStmt(new IrBlockValue(new IrBlock([assign]), I(1)))],
      _ => []
    };
    var branch = new IrBlockValue(new IrBlock([new IrDeclare(k, I(4))]), new IrLocalRef(k));
    var choice = new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(n), I(2)), branch, I(7));
    // The store stands in a block of its own, which stays one.
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [o, n], [k], new IrBlock([.. before, new IrBlock([new IrFieldStore(new IrLocalRef(o), field, choice)])]))]);
    var body = VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException(), VisualBasicProfile.VbNetLatest, FloatMode.Accurate).Functions[0].Body;
    Assert.Multiple(() => {
      Assert.That(IrTree.Nodes(body).OfType<IrLambda>().Count(), Is.EqualTo(lambdas));
      Assert.That(((IrBlock)body.Statements[^1]).Statements.Single(), lambdas == 0 ? Is.TypeOf<IrIf>() : Is.TypeOf<IrFieldStore>());
    });
  }

  /// <summary>A function that returns in both branches ends there: no value is returned after the <c>End If</c>; one that returns in one branch goes on.</summary>
  [Test]
  public void AfterAReturnInBothBranches_NothingFollows() {
    var source = Emitted(Imported("""
      /** @param {number} n @returns {number} */
      export function f(n) { let k = n; return n > 2 ? (k += 1, k) : 7; }
      /** @param {number} n @returns {number} */
      export function g(n) { let k = n; if (n > 2) { k += 1; return k; } else { k += 5; } return k; }
      """), VisualBasicProfile.VbNetLatest);
    Assert.That(source, Does.Contain("            Return 7.0\n        End If\n    End Function\n").And.Contain("        End If\n        Return k\n"));
    var assembly = VbNetFixtures.Load(source);
    Assert.That(new[] { ("f", 2.0), ("f", 3.0), ("g", 2.0), ("g", 3.0) }.Select(call => VbNetFixtures.Procedure(assembly, call.Item1).Invoke(null, [call.Item2])), Is.EqualTo(new[] { 7.0, 4.0, 7.0, 4.0 }));
  }

  /// <summary>Test design 6: a conditional inside a larger expression is the call of a lambda, and refused where there is none; one that is the whole value is not.</summary>
  [TestCase("vbnet/vb16.9", false)]
  [TestCase("vbnet/vb9", true)]
  [TestCase("vba7", true)]
  public void AConditionalInsideAnExpression_NeedsALambda(string name, bool isRefused) {
    IReadOnlyList<Diagnostic> Refusals(string returned) {
      var module = Imported($"/** @param {{number}} n @returns {{number}} */\nexport function f(n) {{ let k = n; {returned} }}\n");
      var legalized = VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException(), VisualBasicProfile.Parse(name), FloatMode.Accurate);
      return IrBlockValues.Refusals(legalized, "visualbasic");
    }

    Assert.Multiple(() => {
      Assert.That(Refusals("return 1 + n * (n > 2 ? (k += 1, k) : k);").Select(refusal => refusal.Code), Is.EqualTo(isRefused ? new[] { "PLY0102" } : []));
      Assert.That(Refusals("return n > 2 ? (k += 1, k) : k;"), Is.Empty);
    });
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>Test design 7: every profile compiles the split conditionals without a warning.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_Compiles(string name) {
    var profile = VisualBasicProfile.Parse(name);
    var module = Imported("""
      /** @param {number} n @returns {number} */
      export function f(n) { let k = 0; const v = n > 2 ? (k += 1, n > 3 ? (k += 1, k) : 0) : (k += 10, k * 3); return n > 5 ? (k += v, k) : v; }
      """);
    var source = Emitted(module, profile);
    Assert.That(VbNetFixtures.Complaints(source, profile, ReferenceAssemblies.Of(profile.Framework!.Name)), Is.Empty, source);
  }

}
