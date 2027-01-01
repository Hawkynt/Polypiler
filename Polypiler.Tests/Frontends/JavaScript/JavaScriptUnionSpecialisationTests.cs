using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A method whose parameter JSDoc states as a union, <c>string|uint8[]</c>, that a <c>typeof</c> test of the body separates is
/// specialised once per alternative (#2744; asymmetric/esign.js, classical/nihilist.js, phillips.js, trifid.js): C# gets
/// overloads, JavaScript, Python and Perl one method that tests the value and calls the specialisation of its kind. A union
/// nothing separates stays refused: no alternative is picked. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptUnionSpecialisationTests {

  private const string Source = """
    export class Buffer {
      constructor() {
        /** @type {uint8[]} */
        this.inputBuffer = [];
      }
      /** @param {string|uint8[]} data */
      Feed(data) {
        if (!data || data.length === 0) return;
        if (typeof data === 'string') {
          for (let i = 0; i < data.length; i++) this.inputBuffer.push(data.charCodeAt(i) & 255);
        } else if (data && typeof data.length === 'number') {
          for (let i = 0; i < data.length; i++) this.inputBuffer.push(data[i]);
        } else {
          this.inputBuffer.push(data);
        }
      }
      /** @param {uint8[]|string} data @param {int32} times @returns {int32} */
      Weigh(data, times) {
        if (typeof data !== 'string') return data.length * times;
        return data.length * times + 1000;
      }
      /** @returns {int32} */
      Sum() {
        let sum = 0;
        for (let i = 0; i < this.inputBuffer.length; i++) sum = (sum * 7 + this.inputBuffer[i]) | 0;
        return sum;
      }
    }
    /** @returns {int32} */
    export function run() { const b = new Buffer(); b.Feed("AB"); b.Feed([67, 68]); b.Feed(""); return b.Sum() + b.Weigh("xyz", 2) * 10 + b.Weigh([1, 2], 3); }
    """;

  /// <summary>What a caller outside the module does with each translation: feeds bytes, then a string; node gives 559.</summary>
  private const int Outside = 559;

  private static IrModule Imported(string source = Source) {
    var imported = JavaScriptFrontend.Import("union.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static Diagnostic Refusal(string source) {
    var imported = JavaScriptFrontend.Import("union.mjs", source);
    return imported.Diagnostics.First(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
  }

  /// <summary>Happy path: each call reaches the specialisation of its kind, in the interpreter and in C#, whose overloads take a string and bytes; node gives 36132.</summary>
  [Test]
  public void ASeparatedUnion_IsAnOverloadPerAlternative() {
    var module = Imported();
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(36132), "interpreter");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("public void Feed(string data)").And.Contain("public void Feed(byte[] data)"));
    Assert.That(text, Does.Contain("public double Weigh(byte[] data, int times)").And.Contain("public double Weigh(string data, int times)"));
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [])), Is.EqualTo(36132), "C#");
  }

  /// <summary>Happy path of the IR: the specialisations are marked as such, which the bytes of a module keep; no other method is.</summary>
  [Test]
  public void TheSpecialisations_AreMarked_AndKeepTheMarkInTheBytes() {
    var read = IrModuleFormat.Read(IrModuleFormat.Write(Imported()));
    var methods = read.Types.OfType<IrClassType>().Single(type => type.Name == "Buffer").Methods;
    Assert.That(methods.Where(method => method.IsSpecialisation).Select(method => method.Name), Is.EqualTo(new[] { "Feed", "Feed", "Weigh", "Weigh" }));
    Assert.That(methods.Single(method => !method.IsSpecialisation).Name, Is.EqualTo("Sum"));
  }

  /// <summary>Boundary: the branch a specialisation rules out is neither typed nor lowered - the string one would push a string into bytes.</summary>
  [Test]
  public void TheBranchAnAlternativeRulesOut_IsNotLowered() {
    var feeds = Imported().Functions.Where(function => function.Name.StartsWith("Buffer.Feed", StringComparison.Ordinal)).ToList();
    Assert.That(feeds.Select(function => function.Parameters[1].Type), Is.EquivalentTo(new[] { IrType.String, IrType.Array(IrType.U8) }));
    Assert.That(feeds.Select(function => IrBodies.Statements(function.Body).OfType<IrIf>().Count()), Is.All.EqualTo(1), "only the test of emptiness is left");
  }

  /// <summary>Boundaries: a union with null, and one of three alternatives an else-if chain separates; node gives 0 and 321.</summary>
  [TestCase("/** @param {string|uint8[]|null} d @returns {int32} */ static Size(d) { if (d === null) return -1; if (typeof d === 'string') return d.length; return d.length * 2; }", "return C.Size('a') + C.Size(null) + C.Size([1]) - 2;", 0)]
  [TestCase("/** @param {string|int32|boolean} d @returns {int32} */ static Size(d) { if (typeof d === 'string') return d.length; else if (typeof d === 'number') return d * 10; return d ? 300 : 0; }", "return C.Size('a') + C.Size(2) + C.Size(true);", 321)]
  public void ANullableUnionAndThreeAlternatives_AreSpecialised(string method, string body, int node) {
    var module = Imported($"export class C {{ {method} }}\n/** @returns {{int32}} */ export function run() {{ {body} }}\n");
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node), "C#");
  }

  /// <summary>
  /// The branch of a <c>?:</c> the alternative rules out, and what stands behind an <c>if</c> whose taken branch leaves, are not typed
  /// either (#4759): an element of the string made the result a string or a number, and the call ill-typed IR. An empty string, one
  /// element and several; a <c>var</c> and a function declared behind such an <c>if</c> are kept. The values are node's.
  /// </summary>
  [TestCase("string|uint8[]", "return typeof v === 'string' ? v.length : v[0];", 7040)]
  [TestCase("uint8[]|string", "return typeof v !== 'string' ? v[0] : v.length;", 7040)]
  [TestCase("string|uint8[]", "if (typeof v === 'string') return v.length; return v[0];", 7040)]
  [TestCase("string|uint8[]", "if (typeof v === 'string') { const n = v.length; return n * 2; } const r = v[0]; return r + 1;", 8080)]
  [TestCase("string|uint8[]", "const r = typeof v === 'string' ? v.length : v[0]; return r;", 7040)]
  [TestCase("string|uint8[]", "let r = 1; typeof v === 'string' ? r += v.length : r += v[0]; return r;", 8051)]
  [TestCase("string|uint8[]", "return Array.isArray(v) ? v[0] : v.length;", 7040)]
  [TestCase("string|uint8[]", "if (Array.isArray(v)) return v[0]; return v.length;", 7040)]
  [TestCase("string|uint8[]", "if (typeof v !== 'string') return v[v.length - 1]; if (v.length === 0) return 9; return v.charCodeAt(0);", 8979)]
  [TestCase("string|uint8[]", "if (typeof v === 'string') return v.length; var k = v.length; return k;", 2040)]
  [TestCase("string|uint8[]", "if (typeof v === 'string') return g(); return v.length + g(); function g() { return 3; }", 5033)]
  public void AnElementOfTheOtherAlternative_IsNotTyped(string type, string body, int node) {
    foreach (var name in new[] { "hid", "#hid" }) {
      var module = Imported($$"""
        export class C {
          /** @param {{{type}}} v @returns {int32} */
          {{name}}(v) { {{body}} }
          /** @returns {int32} */
          own() { return this.{{name}}([7, 8]) * 1000 + this.{{name}}("abcd") * 10 + this.{{name}}(""); }
        }
        /** @returns {int32} */
        export function run() { const c = new C(); return c.own(); }
        """);
      Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node), $"{name}, interpreter");
      var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
      Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node), $"{name}, C#");
    }
  }

  private const string Dies = "export class C { /** @returns {int32} */ static Die() { throw new Error('x'); } /** @param {string|uint8[]} v @returns {int32} */ static Size(v) { BODY } }\n"
    + "/** @returns {int32} */ export function run() { return C.Size([7]); }";

  /// <summary>Boundary: an alternative whose branch is a call that only throws throws, and the other one gives its value, 7 in node.</summary>
  [Test]
  public void AnAlternativeThatOnlyThrows_LeavesTheOtherItsValue() {
    var module = Imported(Dies.Replace("BODY", "return typeof v === 'string' ? C.Die() : v[0];"));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(7));
  }

  /// <summary>Error path: the value of such a call is needed, which is refused by the name of the call and never ill-typed IR.</summary>
  [Test]
  public void TheValueOfAnAlternativeThatOnlyThrows_IsRefusedByName()
    => Assert.That(Refusal(Dies.Replace("BODY", "return 1 + (typeof v === 'string' ? C.Die() : v[0]);")).Message, Does.Contain("the value of C.Die(), a call that only throws"));

  /// <summary>Error paths: what is no union of types a test separates stays refused - the union is never narrowed to one alternative.</summary>
  [TestCase("export class C { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return d.length; } }", "no test separates")]
  [TestCase("/** @param {string|uint8[]} d @returns {int32} */ export function size(d) { return typeof d === 'string' ? 1 : 2; }", "a function of the module")]
  [TestCase("export class C { /** @param {string|int32|int32} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 1 : 2; } }", "two alternatives of one type")]
  [TestCase("export class C { /** @param {string|Nothing} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 1 : 2; } }", "an alternative that is no type")]
  [TestCase("export class C { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 1 : 2; } } export class D extends C { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return 3; } }", "a method a derived class overrides")]
  [TestCase("export class B { /** @param {int32} d @returns {int32} */ Size(d) { return d; } } export class C extends B { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 1 : 2; } }", "an override of a method none of whose alternatives the base takes")]
  public void WhatIsNoSeparatedUnion_StaysRefused(string source, string why) {
    var refusal = Refusal(source);
    Assert.That(refusal.Message, Does.Contain("has no supported JSDoc type"), why);
  }

  /// <summary>Equivalence class: an override takes the base class's alternative and keeps its name; the other is an overload of its own.</summary>
  [Test]
  public void AnOverride_IsTheSpecialisationOfTheBaseClasssAlternative() {
    var module = Imported("""
      export class B { /** @param {uint8[]} d @returns {int32} */ Size(d) { return d.length; } }
      export class C extends B { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 100 : 200; } }
      /** @returns {int32} */ export function run() { /** @type {B} */ const b = new C(); const c = new C(); return b.Size([1]) + c.Size('a'); }
      """);
    var methods = module.Types.OfType<IrClassType>().Single(type => type.Name == "C").Methods.Where(method => method.Name == "Size").ToList();
    Assert.That(methods.Select(method => method.Overrides is not null), Is.EqualTo(new[] { true, false }));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [])), Is.EqualTo(300));
  }

  private static string Python(IrModule module) {
    var legalized = PythonEmitter.Legalize(module, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate);
    Assert.That(PythonEmitter.Check(legalized, PythonProfile.Default), Is.Empty);
    return PythonEmitter.Emit(legalized, PythonProfile.Default).Single().Content;
  }

  private static string Perl(IrModule module) {
    var legalized = PerlEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(PerlEmitter.Check(legalized), Is.Empty);
    return PerlEmitter.Emit(legalized).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content;
  }

  private static string JavaScript(IrModule module) {
    var legalized = JavaScriptEmitter.Legalize(module, () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate);
    Assert.That(JavaScriptEmitter.Check(legalized, JavaScriptProfile.Default), Is.Empty);
    return JavaScriptEmitter.Emit(legalized, JavaScriptProfile.Default).Single().Content;
  }

  /// <summary>Happy path in the targets without overloads: one method of the name tests the value and calls the specialisation of its kind.</summary>
  [Test]
  public void TheDynamicTargets_TestTheValueInOneMethod() {
    var module = Imported();
    Assert.That(Python(module), Does.Contain("    def feed(self, data) -> None:\n        if isinstance(data, str):\n            return self._feed_1(data)\n        return self._feed_2(data)").And.Contain("if isinstance(data, list):\n            return self._weigh_1(data, times)"));
    Assert.That(Perl(module), Does.Contain("    sub feed {\n        goto &_feed_1 if !ref($_[1]);\n        goto &_feed_2;\n    }")
      .And.Contain("goto &_weigh_1 if ref($_[1]) eq 'ARRAY';"));
    Assert.That(JavaScript(module), Does.Contain("  Feed(data) {\n    if (typeof data === \"string\") return this.Feed$1(data);\n    return this.Feed$2(data);\n  }").And.Contain("if (typeof data === \"object\") return this.Weigh$1(data, times);"));
  }

  /// <summary>Equivalence class: a static method's test calls the specialisation of the class, and a class or a truth value is told apart as well.</summary>
  [Test]
  public void AStaticMethod_DispatchesOnTheClass() {
    var module = Imported("""
      export class K { }
      export class C { /** @param {boolean|K|int32} d @returns {int32} */ static Size(d) { if (typeof d === 'boolean') return 1; if (typeof d === 'number') return 2; return 3; } }
      """);
    Assert.That(Python(module), Does.Contain("    @staticmethod\n    def size(d) -> int:\n        if isinstance(d, bool):\n            return C._size_1(d)\n        if isinstance(d, K):\n            return C._size_2(d)\n        return C._size_3(d)"));
    Assert.That(JavaScript(module), Does.Contain("static Size(d) {\n    if (typeof d === \"boolean\") return this.Size$1(d);\n    if (typeof d === \"object\") return this.Size$2(d);\n    return this.Size$3(d);\n  }"));
  }

  private static string Rust(IrModule module) => string.Concat(RustEmitter.Emit(module, RustProfile.Default).Where(file => file.Path.EndsWith(".rs", StringComparison.Ordinal)).Select(file => file.Content));

  /// <summary>
  /// Happy path in Rust: one function per alternative, the one the trait or base class declares under the name and every other after
  /// what it takes - <c>feed_bytes</c>, <c>weigh_str</c>, and <c>c_size_str</c> of a method of a hierarchy - never by position.
  /// </summary>
  [Test]
  public void Rust_NamesEachSpecialisationAfterItsAlternative() {
    var text = Rust(Imported());
    Assert.That(text, Does.Contain("pub fn feed(&self, data: &[u16])").And.Contain("pub fn feed_bytes(").And.Contain("pub fn weigh(&self, data: &[u8]").And.Contain("pub fn weigh_str("));
    Assert.That(text, Does.Not.Contain("feed_2").And.Not.Contain("weigh_2"));
    var hierarchy = Rust(Imported("""
      export class B { /** @param {uint8[]} d @returns {int32} */ Size(d) { return d.length; } }
      export class C extends B { /** @param {string|uint8[]} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 100 : 200; } }
      /** @returns {int32} */ export function run() { /** @type {B} */ const b = new C(); const c = new C(); return b.Size([1]) + c.Size('a'); }
      """));
    Assert.That(hierarchy, Does.Contain("fn c_size_str(").And.Not.Contain("c_size_2"));
  }

  /// <summary>Boundaries of the Rust names: a type of no word of its own is spelled out, and two alternatives of one word are both spelled out.</summary>
  [Test]
  public void Rust_SpellsOutATypeOfNoWordAndTwoOfOneWord() {
    Assert.That(Rust(Imported("export class C { /** @param {string|int32} d @returns {int32} */ Size(d) { return typeof d === 'string' ? 1 : 2; } }")), Does.Contain("pub fn size_i32("));
    var type = new IrClassType("K");
    type.Inherit(null, []);
    type.Define([]);
    type.DefineMembers([new IrConstructor("K.ctor")], [new IrMethod("Size", "K.Size", false) { IsSpecialisation = true }, new IrMethod("Size", "K.Size$2", false) { IsSpecialisation = true }], [], []);
    var self = new IrLocal("this", IrType.Object(type));
    IrFunction Sized(string name, IrType parameter, int value) => new(name, false, IrType.I32, [self, new IrLocal("d", parameter)], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, value))]));
    var module = new IrModule("k", [new IrFunction("K.ctor", false, IrType.Void, [self], [], new IrBlock([])), Sized("K.Size", IrType.Array(IrType.U8), 1), Sized("K.Size$2", IrType.List(IrType.U8), 2)], []) { Types = [type] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = Rust(module);
    Assert.That(text, Does.Contain("fn size(").And.Not.Contain("size_bytes").And.Not.Contain("size_2"));
    Assert.That(text, Does.Match(@"fn size_list\w*\("));
  }

  /// <summary>Error paths of the targets: specialisations their test cannot tell apart are refused by name, never by an internal error.</summary>
  [Test]
  public void SpecialisationsATargetCannotTellApart_AreRefused() {
    var numbers = Imported("export class C { /** @param {number|string} d @returns {int32} */ static Size(d) { return typeof d === 'string' ? 1 : 2; } }");
    var python = PythonEmitter.Check(PythonEmitter.Legalize(numbers, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate), PythonProfile.Default);
    Assert.That(python.Select(problem => problem.Message), Has.Some.Contains("cannot be told apart by isinstance"));
    var perl = PerlEmitter.Check(PerlEmitter.Legalize(numbers, () => PrecomputedImplementations.Module));
    Assert.That(perl.Select(problem => problem.Message), Has.Some.Contains("which no test of ref tells apart"));
    var wide = Imported("export class C { /** @param {uint64|string} d @returns {int32} */ static Size(d) { return typeof d === 'string' ? 1 : 2; } }");
    var legalized = JavaScriptEmitter.Legalize(wide, () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate);
    Assert.That(JavaScriptEmitter.Check(legalized, JavaScriptProfile.Default).Select(problem => problem.Message), Has.Some.Contains("that typeof does not tell apart"));
  }

  /// <summary>Happy path end to end: a caller of each translation feeds bytes, then a string, and gets node's result.</summary>
  [Test, Category("EndToEnd")]
  public void ACallerOfEachTarget_GetsNodesResult() {
    var module = Imported();
    var directory = Directory.CreateTempSubdirectory("union-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, "union.py"), Python(module) + "\nb = Buffer()\nb.feed([1, 2, 3])\nb.feed('a')\nprint(b.sum())\n");
      File.WriteAllText(Path.Combine(directory, "Union.pm"), Perl(module));
      File.WriteAllText(Path.Combine(directory, "union.pl"), "use lib '.'; use Union; my $b = Union::Buffer->new(); $b->feed([1, 2, 3]); $b->feed('a'); print $b->sum(), \"\\n\";\n");
      File.WriteAllText(Path.Combine(directory, "union.mjs"), JavaScript(module) + "\nconst b = new Buffer(); b.Feed([1, 2, 3]); b.Feed('a'); console.log(b.Sum());\n");
      Assert.That(Run(directory, "python3", "union.py"), Is.EqualTo(Outside.ToString()), "Python");
      Assert.That(Run(directory, "perl", "union.pl"), Is.EqualTo(Outside.ToString()), "Perl");
      Assert.That(Run(directory, "node", "union.mjs"), Is.EqualTo(Outside.ToString()), "JavaScript");
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Run(string directory, string program, string script) {
    var start = new ProcessStartInfo(program) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(script);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return output.Trim();
  }

}
