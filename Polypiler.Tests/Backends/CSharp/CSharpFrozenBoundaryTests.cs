using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// #3754: C# gives every frozen Array a module lets out a read-only type at the boundary - <c>IReadOnlyList&lt;T&gt;</c> at each level
/// from .NET Framework 4.5 on, <c>ReadOnlyCollection&lt;T&gt;</c> around one level before it - as a public property or method in front
/// of the writable member the module's own code keeps using. A caller that writes through it does not compile (CS0200); the writes
/// the frontend made on that promise are then no warning. Nested rows before 4.5, which no form types without a copy, keep the
/// boundary untyped. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class CSharpFrozenBoundaryTests {

  private const string List = "global::System.Collections.Generic.IReadOnlyList";

  private const string Collection = "global::System.Collections.ObjectModel.ReadOnlyCollection";

  /// <summary>A public field of a frozen Array that a method reads, iterates, measures and copies; the method writes its parameter.</summary>
  private const string Field = "\"use strict\"; class G { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } "
    + "/** @param {number[]} s */ t(s) { s[0] = 5; let n = 0; for (const v of this.S) n += v; return s[0] + this.S[1] + this.S.length * 10 + this.S.slice(1)[0] * 100 + n * 1000; } } "
    + "function make() { return new G(); } function run() { return make().t([0, 0]); }";

  /// <summary>A public field of frozen rows.</summary>
  private const string Rows = "\"use strict\"; class G { constructor() { /** @type {number[][]} */ this.S = Object.freeze([Object.freeze([1, 2]), Object.freeze([3, 4])]); } "
    + "/** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[1][0] + this.S[0].length * 10; } } function make() { return new G(); } function run() { return make().t([0, 0]); }";

  /// <summary>A static field of a class.</summary>
  private const string Static = "\"use strict\"; class G { /** @param {number[]} s */ static t(s) { s[0] = 5; return s[0] + G.S[1]; } } G.S = Object.freeze([1, 2]); function run() { return G.t([0, 0]); }";

  /// <summary>The result of a public function, and a global the function gives, which C# keeps private.</summary>
  private const string Result = "'use strict'; let T = Object.freeze([1, 2]); export function get() { return T; } "
    + "/** @param {number[]} s */ export function t(s) { s[0] = 5; return s[0] + T[1] + get().length * 10; } export function run() { return t([0, 0]); }";

  /// <summary>An exported variable.</summary>
  private const string Exported = "export const T = Object.freeze([1, 2]); /** @param {number[]} s */ export function t(s) { s[0] = 5; return s[0] + T[1]; }";

  /// <summary>An exported variable whose Array a statement replaces (#3938).</summary>
  private const string Replaced = "export let T = Object.freeze([1, 2]); export function set() { T = Object.freeze([3, 4, 5]); } /** @param {number[]} s */ export function t(s) { s[0] = 5; return s[0] + T[1]; }";

  /// <summary>The result of a public method.</summary>
  private const string Method = "\"use strict\"; class G { gen() { return Object.freeze([1, 2]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.gen()[1]; } } "
    + "function make() { return new G(); } function run() { return make().t([0, 0]); }";

  private static IrModule Imported(string file, string source) {
    var result = JavaScriptFrontend.Import(file, source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.FrozenBoundary.IsEmpty, Is.False);
    return result.Module!;
  }

  private static string Emitted(IrModule module, CSharpProfile profile) => LegalizedCSharp.Emit(module, profile).Single().Content;

  /// <summary>What the compiler of a profile says of the generated file with a caller of it after it.</summary>
  private static string[] Compiled(string text, CSharpProfile profile, string caller = "")
    => [.. GeneratedCSharp.ComplaintsFor(text + "\npublic static class Caller {\n" + caller + "\n}\n", profile.Name, profile.LanguageVersionName)];

  /// <summary>Test design 1, 7: the marked field is read-only at the boundary; the method reads, iterates, measures and copies it as node does.</summary>
  [Test]
  public void AMarkedPublicField_IsReadOnly_AndTheModuleComputesWhatNodeDoes() {
    var module = Imported("field.js", Field);
    var text = Emitted(module, CSharpProfile.Net100);
    Assert.That(text, Does.Contain($"  public {List}<int> S => this.SMutable;\n").And.Contain("  internal int[] SMutable;\n").And.Not.Contain("public int[] S"));
    Assert.That(Compiled(text, CSharpProfile.Net100), Is.Empty, text);
    Assert.That(Compiled(text, CSharpProfile.Net100, "public static int Read(G g) { int n = 0; foreach (int v in g.S) n += v; return n + g.S.Count; }"), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(3227.0));
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(Emitted(module, CSharpProfile.Default), false).Method("run").Invoke(null, [])), Is.EqualTo(3227.0));
  }

  /// <summary>Test design 5: a caller that writes an element through the boundary, or adds one, does not compile.</summary>
  [TestCase("public static void Write(G g) { g.S[0] = 1; }", "CS0200")]
  [TestCase("public static void Write(G g) { g.S = null; }", "CS0200")]
  public void AWriteThroughTheBoundary_DoesNotCompile(string caller, string diagnostic) {
    var text = Emitted(Imported("field.js", Field), CSharpProfile.Net100);
    Assert.That(Compiled(text, CSharpProfile.Net100, caller), Has.Some.Contains(diagnostic));
  }

  /// <summary>Test design 3: frozen rows are read-only at both levels, and an Array of rows is one without a copy.</summary>
  [TestCase("public static void Write(G g) { g.S[0][0] = 1; }")]
  [TestCase("public static void Write(G g) { g.S[0] = null; }")]
  public void NestedFrozenRows_AreReadOnlyOnBothLevels(string caller) {
    var module = Imported("rows.js", Rows);
    var text = Emitted(module, CSharpProfile.Net100);
    Assert.That(text, Does.Contain($"  public {List}<{List}<int>> S => this.SMutable;\n"));
    Assert.That(Compiled(text, CSharpProfile.Net100), Is.Empty, text);
    Assert.That(Compiled(text, CSharpProfile.Net100, caller), Has.Some.Contains("CS0200"));
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(Emitted(module, CSharpProfile.Default), false).Method("run").Invoke(null, [])), Is.EqualTo(28.0));
  }

  /// <summary>Test design 2: a static field and the result of a public function are read-only; the global behind the result stays private.</summary>
  [TestCase("static.js", Static, "  public static " + List + "<int> S => SMutable;\n", "public static void Write() { G.S[0] = 1; }", 7.0)]
  [TestCase("result.mjs", Result, "  public static " + List + "<int> get() => getMutable();\n", "public static void Write() { result.get()[0] = 1; }", 27.0)]
  [TestCase("method.js", Method, "  public " + List + "<int> gen() => this.genMutable();\n", "public static void Write(G g) { g.gen()[0] = 1; }", 7.0)]
  public void AMarkedStaticOrResult_IsReadOnly(string file, string source, string declaration, string caller, double expected) {
    var module = Imported(file, source);
    var text = Emitted(module, CSharpProfile.Net100);
    Assert.That(text, Does.Contain(declaration));
    Assert.That(Compiled(text, CSharpProfile.Net100), Is.Empty, text);
    Assert.That(Compiled(text, CSharpProfile.Net100, caller), Has.Some.Contains("CS0200"));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(Emitted(module, CSharpProfile.Default), false).Method("run").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// An exported variable is public in C# (#3783), so a frozen Array it holds is read-only too, a table, rows and an Array a call makes
  /// alike; one the module writes again is read through the same property.
  /// </summary>
  [TestCase("export const T = Object.freeze([1, 2]);", "T[1]", "  public static " + List + "<int> T => TMutable;\n", "exported.T[0] = 1;", TestName = "An exported frozen Array")]
  [TestCase("export const T = Object.freeze([Object.freeze([1, 2]), Object.freeze([3, 2])]);", "T[1][1]", "  public static " + List + "<" + List + "<int>> T => TMutable;\n", "exported.T[0][0] = 1;", TestName = "Exported frozen rows")]
  [TestCase("function made(n) { const a = []; for (let i = 0; i < n; ++i) a.push(i * 2); return a; } export const T = Object.freeze(made(3));", "T[1]", "  public static " + List + "<double> T => TMutable;\n", "exported.T[0] = 1;", TestName = "An exported frozen Array a call makes")]
  [TestCase("function made(n) { const a = []; for (let i = 0; i < n; ++i) a.push(i); return a; } export let T = Object.freeze(made(2)); export function set() { T = Object.freeze(made(3)); return T[2]; }", "set()", "  public static " + List + "<int> T => TMutable;\n", "exported.T[0] = 1;", TestName = "An exported frozen Array of a call the module replaces")]
  [TestCase("export let T = Object.freeze([1, 9]); export function set() { T = Object.freeze([4, 2, 8]); return T[1]; }", "set()", "  public static " + List + "<int> T => TMutable;\n", "exported.T[0] = 1;", TestName = "An exported frozen Array a statement replaces by a longer one")]
  [TestCase("export let T = Object.freeze([1, 9]); export function set() { T = Object.freeze([4, 2, 8]); return T[1]; }", "set()", "  public static " + List + "<int> T => TMutable;\n", "exported.T = null;", TestName = "An exported frozen Array a statement replaces is not assigned outside")]
  [TestCase("export let T = Object.freeze([Object.freeze([1, 9])]); export function set() { T = Object.freeze([Object.freeze([4, 2, 8])]); return T[0][1]; }", "set()", "  public static " + List + "<" + List + "<int>> T => TMutable;\n", "exported.T[0][0] = 1;", TestName = "Exported frozen rows a statement replaces")]
  public void AnExportedVariable_IsReadOnly(string declaration, string read, string face, string write) {
    var module = Imported("exported.mjs", $"{declaration} /** @param {{number[]}} s */ export function t(s) {{ s[0] = 5; return s[0] + {read}; }} export function run() {{ return t([0, 0]); }}");
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net100), Is.True);
    var text = Emitted(module, CSharpProfile.Net100);
    Assert.That(text, Does.Contain(face));
    Assert.That(Compiled(text, CSharpProfile.Net100), Is.Empty, text);
    Assert.That(Compiled(text, CSharpProfile.Net100, $"public static void Write() {{ {write} }}"), Has.Some.Contains("CS0200"));
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(Emitted(module, CSharpProfile.Default), false).Method("run").Invoke(null, [])), Is.EqualTo(7.0));
  }

  /// <summary>A module of values alone (#4140) has no function that writes, and its frozen Arrays are read-only for an importer all the same; an Array nothing froze keeps its type.</summary>
  [TestCase("net10.0", "  public static " + List + "<int> T => TMutable;\n")]
  [TestCase("net2.0", "    return TMutable == null ? null : new " + Collection + "<int>(TMutable);\n")]
  public void AModuleOfValuesAlone_IsReadOnly(string name, string face) {
    var profile = CSharpProfile.All.Single(candidate => candidate.Name == name);
    var module = Imported("values.mjs", "export let T = Object.freeze([1, 2]); T = Object.freeze([7, 8, 9]); export const P = [3, 4];");
    var text = Emitted(module, profile);
    Assert.That(text, Does.Contain(face).And.Contain("  public static readonly int[] P = "));
    Assert.That(Compiled(text, profile, "public static int Read() { return values.T[2] + values.T.Count + values.P.Length; }"), Is.Empty, text);
    Assert.That(Compiled(text, profile, "public static void Write() { values.T[0] = 1; }"), Has.Some.Contains("CS0200"));
  }

  /// <summary>
  /// The writable member behind a face has a name no class of the module uses: one of a class below would hide it from that class's code
  /// and one of a class above would be hidden by it, which reads another Array without a word where the types agree.
  /// </summary>
  [TestCase("class A { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } W } class B extends A { constructor() { super(); /** @type {number[]} */ this.SMutable = [7, 8]; } sum() { return this.S[1] * 10 + this.SMutable[1]; } } function make() { return new B(); } function run() { return make().sum() + A.t([0]); }", 33.0, TestName = "Behind a face: a field of a class below, of the same type")]
  [TestCase("class A { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } W } class B extends A { constructor() { super(); this.SMutable = 7; } sum() { return this.S[1] * 10 + this.SMutable; } } function make() { return new B(); } function run() { return make().sum() + A.t([0]); }", 32.0, TestName = "Behind a face: a field of a class below, of another type")]
  [TestCase("class A { constructor() { /** @type {number[]} */ this.SMutable = [7, 8]; } W } class B extends A { constructor() { super(); /** @type {number[]} */ this.S = Object.freeze([1, 2]); } sum() { return this.S[1] * 10 + this.SMutable[1]; } } function make() { return new B(); } function run() { return make().sum() + A.t([0]); }", 33.0, TestName = "Behind a face: a field of a class above")]
  [TestCase("class A { constructor() { /** @type {number[]} */ this.S$ = Object.freeze([1, 2]); } W } class B extends A { constructor() { super(); /** @type {number[]} */ this.S$Mutable = [7, 8]; } sum() { return this.S$[1] * 10 + this.S$Mutable[1]; } } function make() { return new B(); } function run() { return make().sum() + A.t([0]); }", 33.0, TestName = "Behind a face: a name C# spells another way")]
  [TestCase("class A { gen() { return Object.freeze([1, 2]); } W } class B extends A { genMutable() { return [7, 8]; } sum() { return this.gen()[1] * 10 + this.genMutable()[1]; } } function make() { return new B(); } function run() { return make().sum() + A.t([0]); }", 33.0, TestName = "Behind a face: a method of a class below")]
  [TestCase("class A { W static u() { const SMutable = [7, 8]; SMutable[0] = 3; return A.S[1] * 10 + SMutable[1]; } } A.S = Object.freeze([1, 2]); function run() { return A.u() + A.t([0]); }", 33.0, TestName = "Behind a face: a local of a method")]
  public void TheMemberBehindAFace_HidesNoMemberOfAnotherClass(string source, double expected) {
    var module = Imported("hidden.js", "\"use strict\"; " + source.Replace("W", "/** @param {number[]} s */ static t(s) { s[0] = 5; return s[0]; }"));
    foreach (var profile in new[] { CSharpProfile.Net100, CSharpProfile.Net20 }) {
      var text = Emitted(module, profile);
      Assert.That(Compiled(text, profile), Is.Empty, text);
    }

    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Default), Is.True);
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(Emitted(module, CSharpProfile.Default), false).Method("run").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Test design 2, boundary: before .NET Framework 4.5 one level is a ReadOnlyCollection around the Array, null where the field is.</summary>
  [TestCase("field.js", Field, "    return this.SMutable == null ? null : new " + Collection + "<int>(this.SMutable);\n", "public static void Write(G g) { g.S[0] = 1; }")]
  [TestCase("result.mjs", Result, "    return new " + Collection + "<int>(getMutable());\n", "public static void Write() { result.get()[0] = 1; }")]
  [TestCase("exported.mjs", Exported, "    return TMutable == null ? null : new " + Collection + "<int>(TMutable);\n", "public static void Write() { exported.T[0] = 1; }")]
  [TestCase("exported.mjs", Replaced, "    return TMutable == null ? null : new " + Collection + "<int>(TMutable);\n", "public static void Write() { exported.T[0] = 1; }")]
  public void BeforeFramework45_OneLevel_IsAReadOnlyCollection(string file, string source, string read, string caller) {
    var module = Imported(file, source);
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net20), Is.True);
    var text = Emitted(module, CSharpProfile.Net20);
    Assert.That(text, Does.Contain(read));
    Assert.That(Compiled(text, CSharpProfile.Net20), Is.Empty, text);
    Assert.That(Compiled(text, CSharpProfile.Net20, caller), Has.Some.Contains("CS0200"));
  }

  /// <summary>Test design 6: nested rows before 4.5 have no read-only form without a copy, so the field stays as it is and the boundary untyped.</summary>
  [TestCase("net2.0", false)]
  [TestCase("net3.5", false)]
  [TestCase("net4.6", true)]
  public void NestedRows_AreTypedFromFramework45On(string name, bool typed) {
    var module = Imported("rows.js", Rows);
    var profile = CSharpProfile.All.Single(candidate => candidate.Name == name);
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, profile), Is.EqualTo(typed));
    var text = Emitted(module, profile);
    Assert.That(text.Contains("SMutable"), Is.EqualTo(typed));
    Assert.That(Compiled(text, profile), Is.Empty, text);
  }

  /// <summary>Test design 4: an exported Array nothing froze keeps its writable type, and a module without marks is typed trivially.</summary>
  [Test]
  public void AnUnmarkedArray_KeepsItsType() {
    var result = JavaScriptFrontend.Import("plain.js", "\"use strict\"; class G { constructor() { /** @type {number[]} */ this.S = [1, 2]; } } function make() { return new G(); }");
    var module = result.Module!;
    Assert.That(module.FrozenBoundary.IsEmpty, Is.True);
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net20), Is.True);
    Assert.That(Emitted(module, CSharpProfile.Net100), Does.Contain("  public int[] S;\n").And.Not.Contain("IReadOnlyList"));
  }

  /// <summary>The marks survive the legalization of C#: the verifier accepts the module the backend writes.</summary>
  [TestCase("field.js", Field)]
  [TestCase("rows.js", Rows)]
  [TestCase("static.js", Static)]
  [TestCase("result.mjs", Result)]
  public void TheLegalizedModule_KeepsItsMarks(string file, string source) {
    var legalized = CSharpEmitter.Legalize(Imported(file, source), () => PrecomputedImplementations.Module, CSharpProfile.Net100, FloatMode.Accurate);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    Assert.That(legalized.FrozenBoundary.IsEmpty, Is.False);
  }

  private static readonly IrType Words = IrType.Array(IrType.U32);

  private static IrFunction Giving(string name, IrType? type = null, bool isPublic = true, IReadOnlyList<IrLocal>? parameters = null)
    => new(name, isPublic, type ?? Words, parameters ?? [], [], new IrBlock([new IrReturn(new IrNewArray(type ?? Words, new IrConst(IrType.I32, 2)))]));

  /// <summary>A module of one class with the given fields, method and static fields, the boundary marking the given names of each.</summary>
  private static IrModule Classed(IReadOnlyList<IrField> fields, IrMethod? method, IReadOnlyList<IrGlobal> statics, IReadOnlyList<IrFunction> functions,
      System.Func<IrClassType, IrFrozenBoundary> boundary, bool isRecord = false, bool isLibrary = false, IReadOnlyList<IrProperty>? properties = null) {
    var type = new IrClassType("C") { IsRecord = isRecord, IsLibrary = isLibrary };
    type.Define(fields);
    type.DefineMembers([], method is null ? [] : [method], properties ?? [], statics);
    return new IrModule("M", functions) { Types = [type], FrozenBoundary = boundary(type) };
  }

  private static IrFrozenBoundary Marking(IReadOnlyList<IrField>? fields = null, IReadOnlyList<IrGlobal>? globals = null, IReadOnlyList<IrModuleConst>? constants = null, IReadOnlyList<string>? results = null)
    => new(fields ?? [], globals ?? [], constants ?? [], results ?? [], []);

  private static IEnumerable<TestCaseData> Shapes() {
    var field = new IrField("T", Words, false);
    yield return new TestCaseData(Classed([field], null, [], [], _ => Marking([field])), true).SetName("Faces: a public field of a class");
    yield return new TestCaseData(Classed([field with { }], null, [], [], _ => Marking([new IrField("T", Words, false) { Visibility = IrVisibility.Public }])), true).SetName("Faces: a field a pass made anew, by its name");
    yield return new TestCaseData(Classed([new IrField("T", Words, false) { Visibility = IrVisibility.Private }], null, [], [], type => Marking([type.Fields[0]])), true).SetName("Faces: a private field is no boundary");
    yield return new TestCaseData(Classed([new IrField("N", IrType.I32, false)], null, [], [], type => Marking([type.Fields[0]])), true).SetName("Faces: a field of no Array is no face");
    yield return new TestCaseData(Classed([field], null, [], [], type => Marking([type.Fields[0]]), isRecord: true), false).SetName("Faces: a field of a record is not typed");
    yield return new TestCaseData(Classed([field], null, [], [], type => Marking([type.Fields[0]]), isLibrary: true), false).SetName("Faces: a field of a library class is not typed");
    yield return new TestCaseData(Classed([field], null, [], [], type => Marking([type.Fields[0]]), properties: [new IrProperty("T", Words) { BackingField = field }]), false).SetName("Faces: the field of a property is not typed");
    var structure = new IrStructType("S", [new IrField("T", Words, true)]);
    yield return new TestCaseData(new IrModule("M", []) { Types = [structure], FrozenBoundary = Marking([structure.Fields[0]]) }, false).SetName("Faces: a field of a struct is not typed");
    var box = new IrGlobal("C.Box", Words, null) { Visibility = IrVisibility.Public };
    yield return new TestCaseData(Classed([], null, [box], [], _ => Marking(globals: [box])), true).SetName("Faces: a public static field");
    yield return new TestCaseData(Classed([], null, [box with { Visibility = IrVisibility.Private }], [], type => Marking(globals: [type.StaticFields[0]])), true).SetName("Faces: a private static field is no boundary");
    yield return new TestCaseData(Classed([], null, [new IrGlobal("C.N", IrType.I32, null) { Visibility = IrVisibility.Public }], [], type => Marking(globals: [type.StaticFields[0]])), true).SetName("Faces: a static field of no Array is no face");
    var variable = new IrGlobal("T", Words, null) { IsPublic = true };
    yield return new TestCaseData(new IrModule("M", []) { Globals = [variable], FrozenBoundary = Marking(globals: [variable]) }, true).SetName("Faces: an exported variable");
    yield return new TestCaseData(new IrModule("M", []) { Globals = [variable with { IsPublic = false }], FrozenBoundary = Marking(globals: [variable with { IsPublic = false }]) }, true).SetName("Faces: a variable of the module is no boundary");
    var method = new IrMethod("get", "C.get", true);
    yield return new TestCaseData(Classed([], method, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), true).SetName("Faces: a public method");
    yield return new TestCaseData(Classed([], method with { Visibility = IrVisibility.Private }, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), true).SetName("Faces: a private method is no boundary");
    yield return new TestCaseData(Classed([], method, [], [Giving("C.get", IrType.I32)], _ => Marking(results: ["C.get"])), true).SetName("Faces: a method of no Array is no face");
    yield return new TestCaseData(Classed([], method, [], [], _ => Marking(results: ["C.get"])), true).SetName("Faces: a method of no function of the module is no face");
    yield return new TestCaseData(Classed([], new IrMethod("get", "C.get", false) { Dispatch = IrDispatch.Virtual }, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), false).SetName("Faces: a virtual method is not typed");
    yield return new TestCaseData(Classed([], method with { Implements = [new IrMethod("get", "I.get", false)] }, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), false).SetName("Faces: a method of an interface is not typed");
    yield return new TestCaseData(Classed([], method with { IsSpecialisation = true }, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), false).SetName("Faces: a specialisation is not typed");
    yield return new TestCaseData(Classed([], method with { Kind = IrMethodKind.Getter }, [], [Giving("C.get")], _ => Marking(results: ["C.get"])), false).SetName("Faces: an accessor is not typed");
    yield return new TestCaseData(Classed([], method, [], [Giving("C.get") with { Defaults = [new IrConst(IrType.I32, 1)] }], _ => Marking(results: ["C.get"])), false).SetName("Faces: a method with values left out is not typed");
    yield return new TestCaseData(new IrModule("M", [Giving("get")]) { FrozenBoundary = Marking(results: ["get"]) }, true).SetName("Faces: a public function");
    yield return new TestCaseData(new IrModule("M", [Giving("get", isPublic: false)]) { FrozenBoundary = Marking(results: ["get"]) }, true).SetName("Faces: a private function is no boundary");
    yield return new TestCaseData(new IrModule("M", [Giving("get", IrType.I32)]) { FrozenBoundary = Marking(results: ["get"]) }, true).SetName("Faces: a function of no Array is no face");
    yield return new TestCaseData(new IrModule("M", [Giving("get") with { OverloadOf = "other" }]) { FrozenBoundary = Marking(results: ["get"]) }, false).SetName("Faces: an overload is not typed");
    yield return new TestCaseData(new IrModule("M", [Giving("get") with { Origin = new IrGenericOrigin("get", ["T"], [IrType.I32], []) }]) { FrozenBoundary = Marking(results: ["get"]) }, false).SetName("Faces: an instantiation is not typed");
    yield return new TestCaseData(new IrModule("M", [Giving("get", parameters: [new IrLocal("p", IrType.I32) { Mode = IrLocalMode.Ref }])]) { FrozenBoundary = Marking(results: ["get"]) }, false).SetName("Faces: a function of a parameter by reference is not typed");
    var table = new IrModuleConst("Sbox", Words, [1, 2, 3]) { IsPublic = true };
    yield return new TestCaseData(new IrModule("M", [], [table]) { FrozenBoundary = Marking(constants: [table]) }, true).SetName("Faces: an exported table");
  }

  /// <summary>Error paths and equivalence classes: which marked places a profile with IReadOnlyList types, and which it leaves untyped.</summary>
  [TestCaseSource(nameof(Shapes))]
  public void WhatIsTyped_DependsOnThePlace(IrModule module, bool typed) => Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net100), Is.EqualTo(typed));

  /// <summary>Boundary: before 4.5 an optional result, read once, cannot be tested for null; an optional field can, and nested rows cannot be wrapped.</summary>
  [TestCase("result", false)]
  [TestCase("field", true)]
  [TestCase("rows", false)]
  [TestCase("exported rows", false)]
  public void BeforeFramework45_TheFormDependsOnTheType(string place, bool typed) {
    var optional = IrType.Optional(Words);
    var rows = new IrGlobal("T", IrType.Array(Words), null) { IsPublic = true };
    var module = place switch {
      "result" => new IrModule("M", [Giving("get", optional)]) { FrozenBoundary = Marking(results: ["get"]) },
      "exported rows" => new IrModule("M", []) { Globals = [rows], FrozenBoundary = Marking(globals: [rows]) },
      "field" => Classed([new IrField("T", optional, false)], null, [], [], type => Marking([type.Fields[0]])),
      _ => Classed([new IrField("T", IrType.Array(Words), false)], null, [], [], type => Marking([type.Fields[0]]))
    };
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net20), Is.EqualTo(typed));
    Assert.That(CSharpEmitter.TypesFrozenBoundary(module, CSharpProfile.Net46), Is.True);
  }

  /// <summary>An exported table is read-only at the boundary, in every form of a property, and the class reads the table behind it.</summary>
  [TestCase("net10.0", "  public static " + List + "<uint> Sbox => SboxMutable;\n")]
  [TestCase("net2.0", "    return SboxMutable == null ? null : new " + Collection + "<uint>(SboxMutable);\n")]
  public void AnExportedTable_IsReadOnly(string name, string declaration) {
    var profile = CSharpProfile.All.Single(candidate => candidate.Name == name);
    var table = new IrModuleConst("Sbox", Words, [1, 2, 3]) { IsPublic = true };
    var first = new IrFunction("First", true, IrType.U32, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrConstRef(table), new IrConst(IrType.I32, 0)))]));
    var module = new IrModule("M", [first], [table]) { FrozenBoundary = Marking(constants: [table]) };
    var text = Emitted(module, profile);
    Assert.That(text, Does.Contain(declaration).And.Contain("internal static readonly uint[] SboxMutable"));
    Assert.That(Compiled(text, profile), Is.Empty, text);
    Assert.That(Compiled(text, profile, "public static void Write() { M.Sbox[0] = 1; }"), Has.Some.Contains("CS0200"));
  }

}
