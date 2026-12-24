using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A stated parameter its own function compares with <c>null</c> or <c>undefined</c> (#2818), as <c>Feed(data)</c> of
/// <c>hash/tuplehash.js</c> starts with <c>if (data === null || data === undefined) return;</c>: a JSDoc type is a hint, so the
/// parameter admits null, which the IR takes undefined as, and the test is not folded away. A parameter the function does not
/// test keeps its stated type. The expected values are node's (22.23.3); a null argument stands for both null and undefined.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedNullTestTests {

  private const string Source = """
    class Tuple {
      constructor() { this.n = 0; this.fed = 0; }
      /** @param {uint8[]} data */
      Feed(data) {
        if (data === null || data === undefined) return;
        this.fed++;
        for (let i = 0; i < data.length; i++) this.n += data[i];
      }
    }
    /** @param {uint8[]} a @returns {number} */
    export function strict(a) { const t = new Tuple(); t.Feed(a); return t.fed * 1000 + t.n; }
    /** @param {uint8[]} data @returns {int32} */
    export function loose(data) { if (data == null) return -1; return data.length; }
    /** @param {uint8[]} data @returns {int32} */
    export function defined(data) { if (data !== undefined) return data.length; return -1; }
    /** @param {uint8[]} data @returns {int32} */
    export function reversed(data) { return null === data ? -1 : data.length; }
    /** @param {string} s @returns {string} */
    export function text(s) { return s === null ? "none" : s.toUpperCase(); }
    /** @param {uint8[]} data @returns {int32} */
    export function untested(data) { return data.length; }
    /** @param {int32} k @returns {int32} */
    export function count(k) { return k === undefined ? -1 : k + 1; }
    /** @param {uint8[]} bytes @returns {int32} */
    function copied(bytes) { if (bytes !== null && bytes !== undefined) return bytes.length; return -1; }
    /** @param {int32} k @returns {int32} */
    export function both(k) { return k === 0 ? copied() : k === 1 ? copied(null) : copied([1, 2]); }
    const Ops = {
      /** @param {uint32} length @param {uint8} value @returns {uint8[]} */
      Fill: function(length, value) { value = value !== undefined ? value : 0; const arr = new Array(length); for (let i = 0; i < length; ++i) arr[i] = value; return arr; }
    };
    /** @param {int32} v @returns {int32} */
    export function filled(v) { const a = Ops.Fill(2, v); a.push(3); return a[0] + a[1] + a[2] + a.length * 1000; }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static object? Bytes(int[]? values) => values?.Select(value => (byte)value).ToArray();

  private static void AssertResult(string function, object? argument, object expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(Module, function, [argument!])), Is.EqualTo(Convert.ToDouble(expected)), "interpreted");
    Assert.That(Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [argument])), Is.EqualTo(Convert.ToDouble(expected)), "C#");
  }

  /// <summary>Happy path and boundaries: Feed(null) and Feed(undefined) feed nothing, an empty array is an element, bytes are summed.</summary>
  [TestCase(null, 0)]
  [TestCase(new int[0], 1000)]
  [TestCase(new[] { 1, 2, 250 }, 1253)]
  public void AStrictTestOfAMethod_AdmitsNull(int[]? data, int node) => AssertResult("strict", Bytes(data), node);

  /// <summary>Equivalence classes: == null, !== undefined and null === data, each with null, an empty array and bytes.</summary>
  [TestCase("loose", null, -1)]
  [TestCase("loose", new int[0], 0)]
  [TestCase("loose", new[] { 1, 2, 250 }, 3)]
  [TestCase("defined", null, -1)]
  [TestCase("defined", new int[0], 0)]
  [TestCase("defined", new[] { 1, 2, 250 }, 3)]
  [TestCase("reversed", null, -1)]
  [TestCase("reversed", new int[0], 0)]
  [TestCase("reversed", new[] { 1, 2, 250 }, 3)]
  public void EveryComparisonWithAnAbsentValue_AdmitsNull(string function, int[]? data, int node) => AssertResult(function, Bytes(data), node);

  /// <summary>Equivalence class: a stated string compared with null.</summary>
  [TestCase(null, "none")]
  [TestCase("ab", "AB")]
  public void AStatedString_AdmitsNull(string? text, string node) {
    Assert.That(IrInterpreter.Call(Module, "text", [text!]), Is.EqualTo(node), "interpreted");
    Assert.That(_compiled.Value.Method("text").Invoke(null, [text]), Is.EqualTo(node), "C#");
  }

  /// <summary>Equivalence class: a stated number, which holds no absent value of its own, takes undefined where its function tests for it.</summary>
  [TestCase(null, -1)]
  [TestCase(4, 5)]
  public void AStatedNumber_AdmitsNull(int? k, int node) {
    // The interpreter holds a missing number as a value of its own, which a call from outside cannot pass: C# takes the null.
    Assert.That(Module.Functions.Single(function => function.Name == "count").Parameters[0].Type.IsOptional, Is.True);
    // A number undefined reaches is the double undefined + 1 makes a NaN of.
    Assert.That(Convert.ToDouble(_compiled.Value.Method("count").Invoke(null, [(double?)k])), Is.EqualTo(node), "C#");
  }

  /// <summary>Boundary: calls of the file leave the argument out and pass null, which the strict tests both see as the null it holds, as cshake's copyBytes does.</summary>
  [TestCase(0, -1)]
  [TestCase(1, -1)]
  [TestCase(2, 2)]
  public void ACallerPassingBothAbsentValues_IsTakenAsNull(int k, int node) => AssertResult("both", k, node);

  /// <summary>
  /// Equivalence class: a stated number the function replaces where it is absent, as OpCodes.CreateArray does with
  /// value = value !== undefined ? value : 0, takes no null from the test, so the Array it fills, which grows, holds numbers.
  /// </summary>
  [TestCase(5, 3013)]
  [TestCase(0, 3003)]
  public void AParameterTheFunctionDefaults_KeepsItsType(int v, int node) {
    AssertResult("filled", v, node);
  }

  /// <summary>
  /// Equivalence class: a stated number of a function a call of the file reaches takes what the calls pass, which is never absent, as
  /// special/rc2wrap.js's getRC2Cipher does: it keeps its type, so a field that holds undefined until it stores the number holds no
  /// null besides. node gives 100, 101, 102 and 105 for k of 0, 1, 2 and 5.
  /// </summary>
  [TestCase(0, 100)]
  [TestCase(1, 101)]
  [TestCase(2, 102)]
  [TestCase(5, 105)]
  public void AStatedNumberEveryCallOfTheFilePasses_KeepsItsType(int k, int node) {
    var result = JavaScriptFrontend.Import("k.mjs", """
      class Box { constructor() { this.bits = undefined; } }
      /** @param {Box} box @param {int32} bits @param {boolean} force */
      function put(box, bits, force) { if (force || (bits !== undefined && bits !== null)) box.bits = bits; }
      /** @param {int32} k @returns {int32} */
      export function kept(k) { const b = new Box(); const before = b.bits === undefined ? 100 : 0; put(b, k, k > 1); return before + (b.bits === undefined ? -1 : b.bits); }
      """);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "put").Parameters[1].Type, Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "kept", [k])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("kept").Invoke(null, [k])), Is.EqualTo(node), "C#");
  }

  /// <summary>
  /// Boundary: a stated number of a function calls of the file reach, one of which leaves it out, takes the undefined that call
  /// passes. node gives -99 for k of 0 and -96 for k of 3.
  /// </summary>
  [TestCase(0, -99)]
  [TestCase(3, -96)]
  public void AStatedNumberACallOfTheFileLeavesOut_AdmitsNull(int k, int node) {
    var result = JavaScriptFrontend.Import("k.mjs", """
      /** @param {int32} k @returns {int32} */
      function inc(k) { return k === undefined ? -1 : k + 1; }
      /** @param {int32} k @returns {int32} */
      export function g(k) { return inc() * 100 + inc(k); }
      """);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "g", [k])), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: a stated number of an entry point that replaces it where it is absent keeps its type; node gives 8 for 4.</summary>
  [Test]
  public void AStatedNumberAnEntryPointDefaults_KeepsItsType() {
    var result = JavaScriptFrontend.Import("k.mjs", """
      /** @param {int32} v @returns {int32} */
      export function doubled(v) { v = v !== undefined ? v : 7; return v * 2; }
      """);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "doubled").Parameters[0].Type, Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "doubled", [4])), Is.EqualTo(8));
  }

  /// <summary>
  /// Happy path (#2864): a stated number that strict tests tell null from undefined keeps the two apart, whatever reaches it - a
  /// call that passes null, one that leaves it out, one that passes a number. node gives -120 for k of 0 and -117 for 3.
  /// </summary>
  [TestCase(0, -120)]
  [TestCase(3, -117)]
  public void StrictTestsOfAStatedNumber_TellNullFromUndefined(int k, int node) {
    var module = Imported("""
      /** @param {int32} k @returns {int32} */
      function kinds(k) { if (k === null) return -1; if (k === undefined) return -2; return k; }
      /** @param {int32} k @returns {int32} */
      export function runKinds(k) { return kinds(null) * 100 + kinds() * 10 + kinds(k); }
      """);
    // The C# of an optional of both absent values is the struct the command writes, which the missing-set tests run.
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "runKinds", [k])), Is.EqualTo(node));
  }

  /// <summary>
  /// Equivalence class (#2864): a stated number of an entry point that strict tests tell apart holds both absent values, each tested
  /// for itself, never one for the other.
  /// </summary>
  [Test]
  public void AStatedNumberOfAnEntryPoint_HoldsBothAbsentValues() {
    var module = Imported("""
      /** @param {int32} k @returns {int32} */
      export function kinds(k) { if (k === null) return -1; if (k === undefined) return -2; return k; }
      """);
    var parameter = module.Functions.Single(function => function.Name == "kinds").Parameters[0].Type;
    Assert.That(parameter.IsOptional, Is.True);
    Assert.That(parameter.Missing, Is.EqualTo(IrMissing.Null | IrMissing.Undefined));
    Assert.That(module.Functions.Single(function => function.Name == "kinds").Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIsNone>().Select(test => test.Missing),
      Is.EquivalentTo(new[] { IrMissing.Null, IrMissing.Undefined }));
  }

  /// <summary>
  /// Boundaries (#2864): the guard of both absent values in the other order, with the operands swapped and with !== and &amp;&amp;, is
  /// the loose test it is; node gives -110 for k of 0 and -107 for 3.
  /// </summary>
  [TestCase("d === undefined || d === null", 0, -110)]
  [TestCase("null === d || undefined === d", 3, -107)]
  [TestCase("!(d !== null && d !== undefined)", 3, -107)]
  public void TheGuardOfBothAbsentValues_IsTheLooseTest(string guard, int k, int node) {
    var module = Imported($$"""
      /** @param {uint8[]} d @returns {int32} */
      function lens(d) { if ({{guard}}) return -1; return d.length; }
      /** @param {int32} k @returns {int32} */
      export function runLens(k) { return lens() * 100 + lens(null) * 10 + lens(new Uint8Array(k)); }
      """);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "runLens", [k])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error paths (#2864): a stated array that strict tests tell null from undefined is refused, as an unstated one is; a guard of two
  /// variables, or of the same absent value twice, is no guard of both and stays strict.
  /// </summary>
  [TestCase("if (d === null) return -1; if (d === undefined) return -2;")]
  [TestCase("if (d === null || e === undefined) return -1; if (d === undefined) return -2;")]
  [TestCase("if (d === null || d === null) return -1; if (d === undefined) return -2;")]
  public void StrictTestsOfAStatedArray_ThatTellNullFromUndefined_AreRefused(string tests) {
    var result = JavaScriptFrontend.Import("k.mjs", $$"""
      /** @param {uint8[]} d @param {uint8[]} e @returns {int32} */
      export function lens(d, e) { {{tests}} return d.length; }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("holds both null and undefined, and the program tells them apart"));
  }

  /// <summary>
  /// Happy path and boundary: a stated string its function tests with <c>=== null || === undefined</c> stays a string that may be
  /// null, as hash/xxhash3.js's <c>setSeed</c>, and its methods are called on it; node gives 0 for null and the hex digits' count.
  /// </summary>
  [TestCase(null, 0)]
  [TestCase("", 0)]
  [TestCase("a-b c", 3)]
  public void AStatedStringTestedForBoth_StaysAString(string? seed, int node) {
    var module = Imported("""
      /** @param {string} seed @returns {int32} */
      export function digits(seed) {
        if (seed === null || seed === undefined) return 0;
        return seed.replace(/[^0-9a-fA-F]/g, '').length;
      }
      """);
    Assert.That(module.Functions.Single(function => function.Name == "digits").Parameters.Single().Type, Is.EqualTo(IrType.String));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "digits", [seed!])), Is.EqualTo(node));
  }

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("k.mjs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>Error path: a parameter its function does not test is read as it is, and null fails there as in node (a TypeError).</summary>
  [Test]
  public void AnUntestedParameter_FailsOnNull()
    => Assert.That(() => IrInterpreter.Call(Module, "untested", [null!]), Throws.InstanceOf<IrTrapException>());
}
