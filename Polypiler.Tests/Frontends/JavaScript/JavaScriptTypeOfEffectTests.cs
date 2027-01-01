using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>typeof</c> of an operand with an effect evaluates it once and names the kind of what it gives (#3033; ECMA-262 §13.5.3), as
/// asymmetric/cross.js's <c>KeySetup</c> asks <c>typeof keyData.length !== 'number'</c>. The expected values are node's.
/// Every case imports and compiles for itself: the counter of the source is a static of the generated class.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypeOfEffectTests {

  private const string Source = """
    let calls = 0;
    function f(x) { calls++; return x * 2; }
    function g(x) { calls++; if (x > 0) return 'y'; }
    function boom(x) { if (x > 5) throw new Error('boom'); return x; }
    class C { m() { calls++; return true; } }
    /** @param {number[]} keyData @returns {number} */
    function check(keyData) { if (typeof keyData.length !== 'number') return -1; return keyData.length; }
    /** @param {int32} k @returns {string} */
    export function run(k) {
      calls = 0;
      const list = [];
      for (let i = 0; i < k; i++) list.push(i);
      let i = 0;
      const parts = [typeof f(k), typeof g(k), typeof new C().m(), typeof new C(), typeof (i++), typeof boom(k), String(check(list)), String(i), String(calls)];
      return parts.join(',');
    }
    """;

  private static (IrModule Module, GeneratedCSharp Compiled) Import(string source) {
    var imported = JavaScriptFrontend.Import("effects.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return (imported.Module!, GeneratedCSharp.Compile(LegalizedCSharp.Emit(IrMissingSets.ToStructs(imported.Module!), CSharpProfile.Default)[0].Content, false));
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a call, a call whose result may be undefined (absent at 0, present at 2), a
  /// method call, <c>new</c>, a step and a list's length, each operand evaluated once - three calls and one step.
  /// </summary>
  [TestCase(0, "number,undefined,boolean,object,number,number,0,1,3")]
  [TestCase(2, "number,string,boolean,object,number,number,2,1,3")]
  public void TypeOfAnOperandWithAnEffect_EvaluatesItOnce(int k, string expected) {
    var (module, compiled) = Import(Source);
    Assert.That(IrInterpreter.Call(module, "run", [k]), Is.EqualTo(expected), "interpreter");
    Assert.That(compiled.Method("run").Invoke(null, [k]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Error path: an operand that throws throws out of typeof, as node's 'boom'.</summary>
  [Test]
  public void TypeOfAnOperandThatThrows_Throws() {
    var (module, compiled) = Import(Source);
    Assert.That(() => IrInterpreter.Call(module, "run", [6]), Throws.Exception, "interpreter");
    Assert.That(() => compiled.Method("run").Invoke(null, [6]), Throws.Exception.With.InnerException.Message.EqualTo("boom"), "C#");
  }

  /// <summary>
  /// Equivalence classes of an operand with an effect: a call through a function value, an assignment to a variable, a field and
  /// under an operator, a call within an operator, a choice, a getter, a result either absent value reaches, a function result.
  /// The number behind the kind counts what the operand did.
  /// </summary>
  [TestCase("function ap(h, x) { return typeof h(x); }", "const t = ap(f, k); return t + calls;", "number1", "number1", TestName = "TypeOfEffect_CallOfAFunctionParameter")]
  [TestCase("function ap(h, x) { return typeof h(x); }", "const t = ap(g, k); return t + calls;", "undefined1", "string1", TestName = "TypeOfEffect_CallOfAFunctionParameterThatMayGiveUndefined")]
  [TestCase("", "const h = (x) => { calls += 5; return x; }; const t = typeof h(k); return t + calls;", "number5", "number5", TestName = "TypeOfEffect_CallOfAClosure")]
  [TestCase("", "let i = 0; const t = typeof (i = k + 1); return t + i;", "number1", "number3", TestName = "TypeOfEffect_Assignment")]
  [TestCase("", "let i = 1; const t = typeof (i += 2); return t + i;", "number3", "number3", TestName = "TypeOfEffect_CompoundAssignment")]
  [TestCase("", "const c = new C(); const t = typeof (c.q = 9); return t + c.q;", "number9", "number9", TestName = "TypeOfEffect_AssignmentToAField")]
  [TestCase("", "const t = typeof (f(k) + 1); return t + calls;", "number1", "number1", TestName = "TypeOfEffect_CallInASum")]
  [TestCase("", "const t = typeof !g(k); return t + calls;", "boolean1", "boolean1", TestName = "TypeOfEffect_CallUnderNot")]
  [TestCase("", "const t = typeof (k > 0 ? f(1) : g(1)); return t + calls;", "string1", "number1", TestName = "TypeOfEffect_ChoiceOfTwoKinds")]
  [TestCase("", "const c = new C(); const t = typeof c.p; return t + calls;", "number1", "number1", TestName = "TypeOfEffect_Getter")]
  [TestCase("function n(x) { calls++; return x > 0 ? 'y' : null; }", "const t = typeof n(k); return t + calls;", "object1", "string1", TestName = "TypeOfEffect_ResultThatMayBeNull")]
  [TestCase("function b(x) { calls++; if (x > 1) return 7; if (x > 0) return null; return undefined; }", "const t = typeof b(k) + typeof b(k - 1); return t + calls;", "undefinedundefined2", "numberobject2", TestName = "TypeOfEffect_ResultBothAbsentValuesReach")]
  [TestCase("function mk() { calls++; return (x) => x; }", "const t = typeof mk(); return t + calls;", "function1", "function1", TestName = "TypeOfEffect_ResultThatIsAFunction")]
  [TestCase("", "let r = 'n'; if (typeof (calls = k) !== 'number') r = 'bad'; return r + calls;", "n0", "n2", TestName = "TypeOfEffect_TestDecidedByTheKind")]
  [TestCase("", "let i = 0; let j = 0; const t = typeof (i = j = k + 1); return t + i + j;", "number11", "number33", TestName = "TypeOfEffect_AssignmentOfAnAssignment")]
  [TestCase("", "const t = typeof (k > 0 ? f(1) : f(2)); return t + calls;", "number1", "number1", TestName = "TypeOfEffect_ChoiceOfTwoCalls")]
  [TestCase("function o(x) { calls++; return x > 0 ? { a: x } : null; }", "let t = 'none'; try { t = typeof o(k).a; } catch (e) { t = 'thrown'; } return t + calls;", "thrown1", "number1", TestName = "TypeOfEffect_FieldOfAnObjectThatMayBeNull")]
  public void TypeOfAnOperandWithAnEffect_KeepsTheEffect(string declarations, string body, string atZero, string atTwo) {
    var (module, compiled) = Import($$"""
      let calls = 0;
      function f(x) { calls++; return x * 2; }
      function g(x) { calls++; if (x > 0) return 'y'; }
      class C { constructor() { this.q = 3; } get p() { calls++; return 5; } }
      {{declarations}}
      /** @param {int32} k @returns {string} */
      export function run(k) { calls = 0; {{body}} }
      """);
    foreach (var (k, expected) in new[] { (0, atZero), (2, atTwo) }) {
      Assert.That(IrInterpreter.Call(module, "run", [k]), Is.EqualTo(expected), $"interpreter, {k}");
      Assert.That(compiled.Method("run").Invoke(null, [k]), Is.EqualTo(expected), $"C#, {k}");
    }
  }

  /// <summary>
  /// Error paths and boundary (#4205): an operand that throws without an effect - the length of an array that may be null, the
  /// length of a property an object of a class above the declaring one reads as undefined (#2931) - is evaluated, so typeof throws
  /// node's TypeError where node's does; a present one gives the kind. The values are node's.
  /// </summary>
  [TestCase("""
    /** @param {uint8[]} a @returns {string} */
    function kind(a) { return typeof a.length; }
    /** @param {uint8[]} a @returns {string} */
    function told(a) { try { return kind(a); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
    /** @returns {string} */
    export function run() { return told([1, 2]) + "," + told(null); }
    """, TestName = "TypeOfMayThrow_LengthOfAnArrayThatMayBeNull")]
  [TestCase("""
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); this.k = [1, 2]; } }
    /** @param {Base} b @returns {string} */
    function kind(b) { return typeof b.k.length; }
    /** @param {Base} b @returns {string} */
    function told(b) { try { return kind(b); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
    /** @returns {string} */
    export function run() { return told(new A()) + "," + told(new Base()); }
    """, TestName = "TypeOfMayThrow_LengthOfAPropertyOfAClassBelow")]
  [TestCase("""
    let made = 0;
    function step() { made++; return 1; }
    /** @param {uint8[]} a @returns {string} */
    function kind(a) { return typeof (step(), a.length); }
    /** @param {uint8[]} a @returns {string} */
    function told(a) { try { return kind(a); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
    /** @returns {string} */
    export function run() { return told([1, 2]) + "," + told(null) + (made === 2 ? "" : " evaluated " + made); }
    """, TestName = "TypeOfMayThrow_LengthBehindAnEffect")]
  [TestCase("""
    /** @param {uint8[]} a @returns {string} */
    function kind(a) { return typeof a[0]; }
    /** @param {uint8[]} a @returns {string} */
    function told(a) { try { return kind(a); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
    /** @returns {string} */
    export function run() { return told([1, 2]) + "," + told(null); }
    """, TestName = "TypeOfMayThrow_ElementOfAnArrayThatMayBeNull")]
  [TestCase("""
    /** @param {uint8[]} a @returns {string} */
    function kind(a) { return typeof (a.length + 1); }
    /** @param {uint8[]} a @returns {string} */
    function told(a) { try { return kind(a); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
    /** @returns {string} */
    export function run() { return told([1, 2]) + "," + told(null); }
    """, TestName = "TypeOfMayThrow_ReadInsideAnOperator")]
  public void TypeOfAnOperandThatMayThrow_ThrowsWhereNodeThrows(string source) {
    var (module, compiled) = Import(source);
    Assert.That(IrInterpreter.Call(module, "run", []), Is.EqualTo("number,TypeError"), "interpreter");
    Assert.That(compiled.Method("run").Invoke(null, []), Is.EqualTo("number,TypeError"), "C#");
  }

  /// <summary>Equivalence class (#4205): a guard that the array is there leaves typeof of its length the constant, as node's value.</summary>
  [Test]
  public void TypeOfAGuardedLength_GivesNodesValue() {
    var (module, compiled) = Import("""
      /** @param {uint8[]} a @returns {string} */
      function kind(a) { return a && typeof a.length === 'number' ? "array" : "none"; }
      /** @returns {string} */
      export function run() { return kind([1, 2]) + "," + kind(null); }
      """);
    Assert.That(IrInterpreter.Call(module, "run", []), Is.EqualTo("array,none"), "interpreter");
    Assert.That(compiled.Method("run").Invoke(null, []), Is.EqualTo("array,none"), "C#");
  }

  /// <summary>Boundary (#4205): undefined behind a read that may throw is no value to keep; the read is still evaluated.</summary>
  [Test]
  public void TypeOfUndefinedBehindAReadThatMayThrow_EvaluatesTheRead() {
    var (module, compiled) = Import("""
      /** @param {uint8[]} a @returns {string} */
      function kind(a) { let n = 0; return typeof (n = a.length, undefined) + n; }
      /** @param {uint8[]} a @returns {string} */
      function told(a) { try { return kind(a); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
      /** @returns {string} */
      export function run() { return told([1, 2]) + "," + told(null); }
      """);
    Assert.That(IrInterpreter.Call(module, "run", []), Is.EqualTo("undefined2,TypeError"), "interpreter");
    Assert.That(compiled.Method("run").Invoke(null, []), Is.EqualTo("undefined2,TypeError"), "C#");
  }

  /// <summary>
  /// A list's length alone has no effect: typeof of it is the constant, and a test of it is decided without a read.
  /// </summary>
  [Test]
  public void TypeOfAListsLength_IsTheConstant() {
    var (module, _) = Import(Source);
    var check = module.Functions.Single(function => function.Name == "check");
    Assert.That(IrTree.Nodes(check.Body).OfType<IrStrConst>(), Is.Empty);
    Assert.That(IrTree.Nodes(check.Body).Count(node => node is IrCollection { Op: IrCollectionOp.ListCount } or IrArrayLength), Is.EqualTo(1));
  }

  /// <summary>Only a call or a step stands as a statement of its own; an operator and a choice go into a temporary.</summary>
  [TestCase("typeof (k > 0 ? f(1) : f(2))", TestName = "TypeOfEffect_DropsAChoiceIntoATemporary")]
  [TestCase("typeof (f(k) + 1)", TestName = "TypeOfEffect_DropsASumIntoATemporary")]
  [TestCase("typeof (calls = k)", TestName = "TypeOfEffect_DropsAnAssignmentWithoutItsRead")]
  public void TypeOfAnOperandWithAnEffect_LeavesNoValueAsAStatement(string expression) {
    var (module, _) = Import($$"""
      let calls = 0;
      function f(x) { calls++; return x * 2; }
      /** @param {int32} k @returns {string} */
      export function run(k) { return {{expression}}; }
      """);
    var blocks = IrTree.Nodes(module.Functions.Single(function => function.Name == "run").Body).OfType<IrBlockValue>().ToList();
    Assert.That(blocks, Is.Not.Empty);
    Assert.That(blocks.SelectMany(block => block.Body.Statements).OfType<IrExprStmt>().Select(statement => statement.Expression), Has.All.InstanceOf<IrCall>());
  }

}
