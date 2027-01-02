using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A file imported with the files it requires (#1365): the three module shapes - a UMD factory, a
/// wrapper that assigns <c>module.exports</c>, CommonJS - their exports reached by name or through one
/// object, what only probes the environment folded away, what the entry does not reach left out, and
/// every form the link refuses, with the diagnostic in the file it is about. Test design 1 of #1365:
/// a UMD wrapper, plain CommonJS and an ES module are imported, a script that uses globals is refused.
/// </summary>
[TestFixture]
public sealed class JavaScriptModuleGraphTests {

  private static readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "polypiler-modules"));

  private static string At(string name) => Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));

  /// <summary>A UMD factory as the Cipher files are written: its wrapper requires the files the factory takes.</summary>
  private static string Factory(string parameters, string requires, string body) => $$"""
    // A header comment
    (function (root, factory) {
      if (typeof define === 'function' && define.amd) {
        define([], factory);
      } else if (typeof module === 'object' && module.exports) {
        module.exports = factory({{requires}});
      } else {
        factory(root.A, root.B);
      }
    }((function() {
      if (typeof globalThis !== 'undefined') return globalThis;
      throw new Error('Unable to locate global object');
    })(), function ({{parameters}}) {
    {{body}}
    }));
    """.ReplaceLineEndings("\n");

  /// <summary>A helper library as OpCodes is written: a wrapper whose object literal is the export.</summary>
  private static readonly string Helpers = """
    (function(global) {
      'use strict';
      const Ops = {
        /** @param {int32} a @param {int32} b @returns {int32} */
        Add: function(a, b) { return (a + b) | 0; },
        /** @param {int32} a @returns {int32} */
        Twice: function(a) { return Ops.Add(a, a); },
        Unused: function(a) { return void a; }
      };
      global.Ops = Ops;
      if (typeof module !== 'undefined' && module.exports) {
        module.exports = Ops;
      }
    })(typeof global !== 'undefined' ? global : this);
    """.ReplaceLineEndings("\n");

  private static readonly string Library = """
      /** @param {int32} a @returns {int32} */
      function square(a) { return Math.imul(a, a); }
      function broken(a) { return void a; }
      return { square, broken };
    """.ReplaceLineEndings("\n");

  private static ImportResult Import(string entry, params (string Name, string Text)[] files) {
    var all = files.ToDictionary(file => At(file.Name), file => file.Text);
    return JavaScriptFrontend.Import(At(entry), all[At(entry)], null, path => all.GetValueOrDefault(path));
  }

  private static IrModule Imported(string entry, params (string Name, string Text)[] files) {
    var result = Import(entry, files);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static Diagnostic Refusal(string entry, params (string Name, string Text)[] files) {
    var result = Import(entry, files);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics, Is.Not.Empty);
    return result.Diagnostics[0];
  }

  [Test]
  public void Factory_IsImportedWithWhatItRequires_AndOnlyWhatItReaches() {
    var module = Imported("algorithms/a.js",
      ("algorithms/a.js", Factory("Lib, Ops", "require('../lib'), require('../ops.js')", """
        if (!Lib) {
          throw new Error('Lib dependency is required');
        }
        const { square } = Lib;
        /** @param {int32} x @returns {int32} */
        function f(x) { return Ops.Twice(square(x)) + Lib.square(2); }
        return { f };
      """)),
      ("lib.js", Factory("", "", Library)),
      ("ops.js", Helpers));
    Assert.That(module.Name, Is.EqualTo("a"));
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "Add", "Twice", "square", "f" }));
    Assert.That(IrInterpreter.Call(module, "f", [3]), Is.EqualTo(22));
  }

  /// <summary>
  /// A file the wrapper requires as a statement of its own, for what it does when it is loaded (#2380), as
  /// <c>mac/f9.js</c> requires <c>block/kasumi.js</c> to register the cipher it looks up by name: it is linked
  /// before the module, and what it does at its top level is kept.
  /// </summary>
  [Test]
  public void FileRequiredForItsEffects_IsLinkedBeforeTheModule() {
    var module = Imported("a.js",
      ("a.js", Factory("Reg", "require('./reg')", "  function f() { return Reg.count(); }\n  return { f };").Replace("module.exports = factory(", "require('./plugin');\n        module.exports = factory(", StringComparison.Ordinal)),
      ("plugin.js", Factory("Reg", "require('./reg')", "  Reg.add(5);\n  Reg.add(6);\n  return {};")),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(2.0));
  }

  /// <summary>
  /// A file the wrapper requires into a name it never gives the factory (#2446), as <c>hash/mdc2.js</c> binds
  /// <c>block/des.js</c> to <c>desModule</c> and finds DES by name: it is linked before the module for its effects.
  /// Equivalence classes: <c>const</c>, <c>let</c> and <c>var</c>.
  /// </summary>
  [TestCase("const")]
  [TestCase("let")]
  [TestCase("var")]
  public void FileTheWrapperBindsToAnUnusedName_IsLinkedBeforeTheModule(string declaration) {
    var module = Imported("a.js",
      ("a.js", Factory("Reg", "require('./reg')", "  function f() { return Reg.count(); }\n  return { f };").Replace("module.exports = factory(", declaration + " unused = require('./plugin');\n        module.exports = factory(", StringComparison.Ordinal)),
      ("plugin.js", Factory("Reg", "require('./reg')", "  Reg.add(5);\n  Reg.add(6);\n  return {};")),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(2.0));
  }

  /// <summary>
  /// A file the factory requires for its effect from a guarded block (#2409), as <c>crypto/aeswrap.js</c>
  /// loads <c>block/rijndael.js</c> where the cipher it looks up is not registered yet: the file is linked
  /// before the module, the call is gone and <c>typeof require</c> is <c>"function"</c>. Happy path and
  /// equivalence classes: <c>!==</c> 'undefined' in a <c>try</c>, <c>===</c> 'function' bare in a
  /// function, two of them; node gives 2, 2 and 3.
  /// </summary>
  [TestCase("  if (Reg.count() === 0 && typeof require !== 'undefined') {\n    try { require('./plugin'); } catch (e) { }\n  }\n  function f() { return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { if (Reg.count() === 0 && typeof require === 'function') require('./plugin'); return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  if (typeof require !== 'undefined') {\n    require('./plugin');\n    require('./other');\n  }\n  function f() { return Reg.count(); }\n  return { f };", 3.0)]
  public void FileRequiredForItsEffectsInsideTheFactory_IsLinkedBeforeTheModule(string body, double expected) {
    var module = Imported("a.js",
      ("a.js", Factory("Reg", "require('./reg')", body)),
      ("plugin.js", Factory("Reg", "require('./reg')", "  Reg.add(5);\n  Reg.add(6);\n  return {};")),
      ("other.js", Factory("Reg", "require('./reg')", "  Reg.add(7);\n  return {};")),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>
  /// A top-level <c>require('./x.js');</c> statement of a CommonJS file (#2439), of which the KAT harness writes a file to translate
  /// a mode with the cipher it names: the file is linked for what it does when it is loaded, in order, and so registers what it registers.
  /// Happy path and boundaries: one file, two files, the same file twice; a required file that is no module is refused.
  /// </summary>
  [TestCase("require('./plugin');\n", 2.0)]
  [TestCase("require('./plugin');\nrequire('./other.js');\n", 3.0)]
  [TestCase("require('./plugin');\nrequire('./plugin');\nrequire('./other');\n", 3.0)]
  public void FileOfRequiresOnly_LinksEveryFileForItsEffects(string entry, double expected) {
    var module = Imported("entry.js",
      ("entry.js", "const Reg = require('./reg');\n" + entry + "function f() { return Reg.count(); }\n"),
      ("plugin.js", Factory("Reg", "require('./reg')", "  Reg.add(5);\n  Reg.add(6);\n  return {};")),
      ("other.js", Factory("Reg", "require('./reg')", "  Reg.add(7);\n  return {};")),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>Error path: a file of requires that names a file that is no module refuses it, as any require does.</summary>
  [Test]
  public void FileOfRequiresOnly_OfAFileThatIsNoModule_IsRefused()
    => Assert.That(Refusal("entry.js", ("entry.js", "require('./plain');\n"), ("plain.js", "function g() { return 1; }\n")).Message, Does.Contain("which is no module"));

  /// <summary>
  /// A file a function of the factory requires by a computed specifier (#2573), as <c>mac/hmac.js</c> loads
  /// <c>'../hash/' + file + '.js'</c> and <c>kdf/pbkdf1.js</c> a path it picks: every file the module's own strings may name - as they
  /// are, and lower-case without dashes - is linked before the module, the call is gone, and <c>typeof module</c> is <c>"object"</c>.
  /// Happy path and equivalence classes: a concatenation, a variable, a name of other case and dashes, a probe of module; boundaries: a
  /// string that names no file and one that names no module are no file the call loads, and the try that catches its error goes on, as
  /// node does. Node gives 2, 2, 2, 2, 0 and 0.
  /// </summary>
  [TestCase("  const NAME = 'plugin';\n  function f() { if (Reg.count() === 0) { try { require('./' + NAME + '.js'); } catch (e) { } } return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { let m = ''; if (Reg.count() === 0) m = './plugin.js'; if (m) require(m); return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { const n = 'Plu-gin'; if (Reg.count() === 0) require('./' + n.toLowerCase().replace(/-/g, '') + '.js'); return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { if (Reg.count() === 0 && typeof module !== 'undefined' && typeof require !== 'undefined') require('./plugin.js'); return Reg.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { try { require('./' + 'missing' + '.js'); } catch (e) { } return Reg.count(); }\n  return { f };", 0.0)]
  [TestCase("  function f() { const n = 'plain'; try { require('./' + n + '.js'); } catch (e) { } return Reg.count(); }\n  return { f };", 0.0)]
  public void FileAComputedSpecifierMayName_IsLinkedBeforeTheModule(string body, double expected) {
    var module = Imported("a.js",
      ("a.js", Factory("Reg", "require('./reg')", body)),
      ("plugin.js", Factory("Reg", "require('./reg')", "  Reg.add(5);\n  Reg.add(6);\n  return {};")),
      ("plain.js", "function g() { return 1; }\n"),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>
  /// A file a function of the factory binds to a name, <c>const M = require('…')</c> (#2615), as <c>block/lion.js</c> loads SHA-1
  /// in its hash: the file is linked before the module and <c>M.x</c> is the name <c>x</c> has in it. Happy path and equivalence classes:
  /// one function, two functions binding one name to one file, a probing <c>if</c> around a <c>try</c>, two names of one file in one
  /// declaration, and one probing <c>if</c> of the factory itself, which is blanked. The registry is one object wherever it is
  /// required, as in node, which gives 1, 2, 10, 2 and 0.
  /// </summary>
  [TestCase("  function f() { const R = require('./reg'); R.add(4); return R.count(); }\n  return { f };", 1.0)]
  [TestCase("  function g() { const R = require('./reg'); R.add(1); }\n  function f() { g(); const R = require('./reg'); R.add(2); return R.count(); }\n  return { f };", 2.0)]
  [TestCase("  function f() { if (typeof require !== 'undefined') { try { const R = require('./reg'); R.add(3); return R.count() * 10; } catch (e) { } } return -1; }\n  return { f };", 10.0)]
  [TestCase("  function f() { const R = require('./reg'), Q = require('./reg'); R.add(1); Q.add(2); return Q.count(); }\n  return { f };", 2.0)]
  [TestCase("  if (typeof require !== 'undefined') { try { const R = require('./reg'); } catch (e) { } }\n  function f() { const R = require('./reg'); return R.count(); }\n  return { f };", 0.0)]
  public void FileAFunctionOfTheFactoryBinds_IsLinkedUnderItsName(string body, double expected) {
    var module = Imported("a.js",
      ("a.js", Factory("", "", body)),
      ("reg.js", Factory("", "", "  const items = [];\n  function add(x) { items.push(x); }\n  function count() { return items.length; }\n  return { add, count };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a name a function binds to one file and another function to another, and one the module declares as another value
  /// as well, a parameter or a variable, are refused by name rather than read as the file everywhere.
  /// </summary>
  [TestCase("  function f() { const R = require('./reg'); return R.count(); }\n  function g() { const R = require('./other'); return R.count(); }\n  return { f, g };", "binds two required files")]
  [TestCase("  function f() { const R = require('./reg'); return R.count(); }\n  function g(R) { return R; }\n  return { f, g };", "declared as another value")]
  [TestCase("  function f() { const R = require('./reg'); return R.count(); }\n  function g() { const R = 3; return R; }\n  return { f, g };", "declared as another value")]
  public void NameBoundToARequiredFileAndAnotherValue_IsRefused(string body, string message) {
    var refusal = Refusal("a.js",
      ("a.js", Factory("", "", body)),
      ("reg.js", Factory("", "", "  function count() { return 0; }\n  return { count };")),
      ("other.js", Factory("", "", "  function count() { return 1; }\n  return { count };")));
    Assert.That(refusal.Message, Does.Contain(message));
  }

  private static readonly string Tables = """
      /** @type {int32} */
      const K = 7;
      /** @type {int32[]} */
      const T = [1, 2, 3];
      /** @param {int32} a @returns {int32} */
      function square(a) { return Math.imul(a, a); }
      let count = 7;
      function next() { count = count + 1; return count; }
      let size = 0;
      size = 5;
      return { K, T, square, Other: K, count, next, size };
    """.ReplaceLineEndings("\n");

  /// <summary>
  /// A function that destructures a required module, <c>const { x } = B;</c> as <c>compression/brotli.js</c> takes its dictionary
  /// (#3773): each name is the declaration of the module, as at the top level. Happy path and equivalence classes: one name, several
  /// names, two declarators, two functions taking the same name, a method, a name read several times, the head of a loop, an arrow function, a
  /// name its module writes only as it is loaded. Boundary: lines without semicolons around it do not run together. Node gives the same.
  /// </summary>
  [TestCase("  function f() { const { K } = Lib; return K; }\n  return { f };", 7.0)]
  [TestCase("  function f() { const { K, T } = Lib; return K + T[2]; }\n  return { f };", 10.0)]
  [TestCase("  function f() { const { K } = Lib, { T } = Lib; return K * T[1]; }\n  return { f };", 14.0)]
  [TestCase("  function g() { const { K } = Lib; return K; }\n  function f() { const { K, square } = Lib; return square(K) + g(); }\n  return { f };", 56.0)]
  [TestCase("  class C { m() { const { T } = Lib; return T[0] + T[1] + T[2]; } }\n  function f() { const { K } = Lib; return new C().m() * K; }\n  return { f };", 42.0)]
  [TestCase("  function f() { let s = 0; for (const { K } = Lib; s < K; s += 2) { } return s; }\n  return { f };", 8.0)]
  [TestCase("  function f() { const h = () => { const { T } = Lib; return T[2]; }; return h(); }\n  return { f };", 3.0)]
  [TestCase("  function f() { const { size } = Lib; return size; }\n  return { f };", 5.0)]
  [TestCase("  function f() {\n    const y = [5, 6]\n    let x = 0\n    x = y[0]\n    const { K } = Lib\n    ;(K > 1) ? x++ : x--\n    return x\n  }\n  return { f };", 6.0)]
  public void ModuleAFunctionDestructures_TakesItsDeclarations(string body, double expected) {
    var module = Imported("a.js", ("a.js", Factory("Lib", "require('./lib')", body)), ("lib.js", Factory("", "", Tables)));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a name the module does not export, one it exports under another name, a destructuring under another name, with a
  /// default or a rest, and a name the file binds elsewhere as well - a parameter, a local, a declaration of its top level - are
  /// refused by name. So are <c>let</c> and <c>var</c>, whose name is a variable of its own, a name the file writes, one a function of
  /// the module writes, whose value was taken as the module was loaded, and a parameter named as the module.
  /// </summary>
  [TestCase("  function f() { const { Z } = Lib; return Z; }\n  return { f };", "'Z', which the module 'Lib' does not export by name")]
  [TestCase("  function f() { const { Other } = Lib; return Other; }\n  return { f };", "'Other', which the module 'Lib' exports under another name")]
  [TestCase("  function f() { const { K: k } = Lib; return k; }\n  return { f };", "a destructured export under another name")]
  [TestCase("  function f() { const { K = 1 } = Lib; return K; }\n  return { f };", "a destructured export under another name")]
  [TestCase("  function f() { const { ...r } = Lib; return r; }\n  return { f };", "a destructured export under another name")]
  [TestCase("  function f() { const { K } = Lib; return K; }\n  function g(K) { return K; }\n  return { f, g };", "'K' destructured of the module 'Lib' in a file that binds it elsewhere as well")]
  [TestCase("  function f() { const { K } = Lib; return K; }\n  function g() { const [K] = [1]; return K; }\n  return { f, g };", "binds it elsewhere as well")]
  [TestCase("  const K = 3;\n  function f() { const { K } = Lib; return K; }\n  return { f };", "binds it elsewhere as well")]
  [TestCase("  function f() { try { return 0; } catch (K) { return 1; } }\n  function g() { const { K } = Lib; return K; }\n  return { f, g };", "binds it elsewhere as well")]
  [TestCase("  function g() { let { K } = Lib; K = K + 5; return K; }\n  function f() { return g(); }\n  return { f };", "the module 'Lib' as a value")]
  [TestCase("  function f(c) { if (c) var { K } = Lib; return 2; return 3; }\n  return { f };", "the module 'Lib' as a value")]
  [TestCase("  function f() { const { K } = Lib; K = 9; return K; }\n  return { f };", "'K' destructured of the module 'Lib' in a file that writes it")]
  [TestCase("  function f() { const { K } = Lib; K++; return K; }\n  return { f };", "in a file that writes it")]
  [TestCase("  function f() { const { K } = Lib; for (K of [1]) { } return K; }\n  return { f };", "in a file that writes it")]
  [TestCase("  function f() { const { K } = Lib; for (K in [1]) { } return K; }\n  return { f };", "in a file that writes it")]
  [TestCase("  function f() { const { K } = Lib; [K] = [1]; return K; }\n  return { f };", "in a file that writes it")]
  [TestCase("  function f() { Lib.next(); const { count } = Lib; return count; }\n  return { f };", "'count' destructured of the module 'Lib', which a function of that module writes")]
  [TestCase("  function f(Lib) { const { K } = Lib; return K; }\n  return { f };", "the module 'Lib' as a value")]
  public void ModuleAFunctionDestructures_RefusesWhatIsNoDeclarationOfIt(string body, string message) {
    var refusal = Refusal("a.js", ("a.js", Factory("Lib", "require('./lib')", body)), ("lib.js", Factory("", "", Tables)));
    Assert.That(refusal.Message, Does.Contain(message));
  }

  /// <summary>
  /// A wrapper that requires a file into the global object inside a probing <c>if</c> and registers what it makes, exporting nothing
  /// (#2610), as <c>hash/subterranean-hash.js</c> loads OpCodes: the file is linked under the name of the property, read by that name,
  /// through <c>global.X</c> under its own name or another, destructured, or put on <c>window</c>.
  /// </summary>
  [TestCase("global.Ops = require('./ops');", "", "Ops.Add(x, 1)")]
  [TestCase("global.Ops = require('./ops');", "const Ops = global.Ops;", "Ops.Add(x, 1)")]
  [TestCase("{ window.Ops = require('./ops'); }", "", "Ops.Add(x, 1)")]
  [TestCase("global.Lib = require('./lib');", "const L = global.Lib;", "(L.square(x) - 1639) | 0")]
  [TestCase("global.Lib = require('./lib');", "const { square } = global.Lib;", "(square(x) - 1639) | 0")]
  public void FileRequiredIntoTheGlobalObject_IsLinkedUnderItsName(string load, string take, string use) {
    var module = Imported("main.js",
      ("main.js", $$"""
        (function(global) {
          'use strict';
          if (!global.Ops && !global.Lib && typeof require !== 'undefined')
            {{load}}
          {{take}}
          /** @param {int32} x @returns {int32} */
          function f(x) { return {{use}}; }
          Register(f);
        })(typeof window !== 'undefined' ? window : this);
        """),
      ("ops.js", Helpers),
      ("lib.js", Factory("", "", Library)));
    Assert.That(IrInterpreter.Call(module, "f", [41]), Is.EqualTo(42));
  }

  /// <summary>
  /// The calls of the host the linked script leaves out are named at the line of the entry file, and as in a file it requires
  /// where a required file makes them (#3710).
  /// </summary>
  [Test]
  public void HostCallsOfALinkedScript_AreNamedWhereTheyStand() {
    var result = Import("main.js",
      ("main.js", "const L = require('./lib');\n/** @returns {int32} */\nfunction f() { return L.square(2); }\nRegister(f);\nmodule.exports = { f };"),
      ("lib.js", "/** @param {int32} x @returns {int32} */\nfunction square(x) { return Math.imul(x, x); }\nAnnounce(square);\nmodule.exports = { square };"));
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Caveats.Single(caveat => caveat.Id == JavaScriptFrontend.HostCall).Description,
      Does.EndWith(": Announce(square) at a file it requires, Register(f) at line 4"));
  }

  /// <summary>Error path: an export of a file required into the global object destructured under another name stays refused.</summary>
  [Test]
  public void ExportOfTheGlobalObjectUnderAnotherName_IsRefused()
    => Assert.That(Refusal("main.js",
      ("main.js", """
        (function(global) {
          if (!global.Ops && typeof require !== 'undefined') global.Ops = require('./ops');
          const { Add: plus } = global.Ops;
          /** @param {int32} x @returns {int32} */
          function f(x) { return plus(x, 1); }
          Register(f);
        })(this);
        """),
      ("ops.js", Helpers)).Message, Does.Contain("a destructured export under another name"));

  [Test]
  public void CommonJs_IsImportedWithWhatItRequires() {
    var module = Imported("main.js",
      ("main.js", """
        const Ops = require('./ops');
        /** @param {int32} x @returns {int32} */
        function f(x) { return Ops.Add(x, 1); }
        module.exports = { f };
        """),
      ("ops.js", Helpers));
    Assert.That(IrInterpreter.Call(module, "f", [41]), Is.EqualTo(42));
  }

  [Test]
  public void RequiredDirectory_IsItsIndexFile() {
    var module = Imported("main.js",
      ("main.js", "const Ops = require('./ops');\n/** @param {int32} x @returns {int32} */\nfunction f(x) { return Ops.Twice(x); }\nmodule.exports = { f };"),
      ("ops/index.js", Helpers));
    Assert.That(IrInterpreter.Call(module, "f", [4]), Is.EqualTo(8));
  }

  /// <summary>
  /// A function a required file declares - of its own or of an object it exports - is a helper of the
  /// translation, which nothing outside calls: its parameters take what the entry passes, a truth value
  /// here, where a function the file is called from outside with is a double without JSDoc.
  /// </summary>
  [Test]
  public void FunctionOfARequiredFile_TakesWhatTheEntryPasses() {
    var module = Imported("a.js",
      ("a.js", Factory("Lib", "require('./lib')", "  function f() { return Lib.pick(true) + Lib.Ops.flip(false); }\n  return { f };")),
      ("lib.js", Factory("", "", "  function pick(flag) { return flag ? 1 : 2; }\n  const Ops = { flip: function (flag) { return flag ? 10 : 20; } };\n  return { pick, Ops };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(21));
    Assert.That(module.Functions.Where(function => function.Name != "f").Select(function => function.IsPublic), Is.All.False);
    Assert.That(module.Functions.Single(function => function.Name == "pick").Parameters.Single().Type, Is.EqualTo(IrType.Bool));
    // Imported alone, the function is called from outside as well: its parameter is a variant that a number and the truth value reach (#1593).
    var alone = JavaScriptFrontend.Import("lib.js", "function pick(flag) { return flag ? 1 : 2; } function g() { return pick(true); }");
    Assert.That(alone.Module!.Functions.Single(function => function.Name == "pick").Parameters.Single().Type, Is.EqualTo(IrType.Variant));
    Assert.That(IrInterpreter.Call(alone.Module, "g", []), Is.EqualTo(1));
  }

  [Test]
  public void NamespaceUsedAsAValue_IsReachedWhole() {
    var result = Import("main.js",
      ("main.js", "const Ops = require('./ops');\nfunction f() { return Ops; }\nmodule.exports = { f };"),
      ("ops.js", Helpers));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.File), Has.Some.EqualTo(At("ops.js")), "Unused is imported too, and refused there");
  }

  [Test]
  public void EsModule_AndAScriptWithoutAShape_AreImportedAsTheyAre() {
    var module = Imported("m.mjs", ("m.mjs", "/** @param {int32} a @returns {int32} */\nexport function f(a) { return a | 0; }"));
    Assert.That(module.Functions.Single().Name, Is.EqualTo("f"));
    var script = Imported("s.js", ("s.js", "/** @param {int32} a @returns {int32} */\nfunction g(a) { return a | 0; }"));
    Assert.That(script.Functions.Single().Name, Is.EqualTo("g"));
    var wrapper = Imported("w.js", ("w.js", "(function () { /** @param {int32} a @returns {int32} */ function h(a) { return a | 0; } })();"));
    Assert.That(wrapper.Functions.Single().Name, Is.EqualTo("h"));
  }

  /// <summary>Test design 1: a script that uses what the environment defines is refused by name.</summary>
  [Test]
  public void ScriptWithGlobals_IsRefusedByName() {
    var refusal = Refusal("s.js", ("s.js", "/** @param {int32} a @returns {int32} */\nfunction g(a) { return window.Ops.Add(a, a); }"));
    Assert.That(refusal.Message, Does.Contain("window"));
  }

  [Test]
  public void Diagnostic_PointsIntoTheFileItIsAbout() {
    var refusal = Refusal("a.js",
      ("a.js", Factory("Lib", "require('./lib')", "  /** @param {int32} x @returns {int32} */\n  function f(x) { return Lib.square(x) + void x; }\n  return { f };")),
      ("lib.js", Factory("", "", Library)));
    Assert.That((refusal.File, refusal.Line), Is.EqualTo((At("a.js"), 15)));
    var inLibrary = Refusal("a.js",
      ("a.js", Factory("Lib", "require('./lib')", "  function f(x) { return Lib.broken(x); }\n  return { f };")),
      ("lib.js", Factory("", "", Library)));
    Assert.That((inLibrary.File, inLibrary.Line), Is.EqualTo((At("lib.js"), 16)));
  }

  [Test]
  public void SyntaxErrorOfARequiredFile_IsReportedThere() {
    var refusal = Refusal("main.js", ("main.js", "const B = require('./b');\nmodule.exports = { B };"), ("b.js", "function ("));
    Assert.That((refusal.Code, refusal.File), Is.EqualTo((JavaScriptFrontend.SyntaxError, At("b.js"))));
  }

  [TestCase("const B = require('./missing');\nmodule.exports = {};", "'the required file './missing', which cannot be read' is not supported yet")]
  [TestCase("const B = require('lodash');\nmodule.exports = {};", "'the required file 'lodash', which cannot be read' is not supported yet")]
  [TestCase("const B = require('./plain');\nmodule.exports = {};", "'the required file './plain', which is no module' is not supported yet")]
  [TestCase("const B = require('./self');\nmodule.exports = {};", "'a cycle of required files through './self'' is not supported yet")]
  [TestCase("const { x } = require('./ops');\nmodule.exports = {};", "'a required file that is destructured' is not supported yet")]
  [TestCase("const B = require('./ops');\nfunction f() { return B.Add(1, 2); }\nmodule.exports = { f };", "'a module bound to 'B' whose export is the object 'Ops'' is not supported yet")]
  [TestCase("const L = require('./lib');\nfunction f() { return L.cube(1); }\nmodule.exports = { f };", "''cube', which the module 'L' does not export' is not supported yet")]
  [TestCase("const L = require('./lib');\nfunction f() { return L; }\nmodule.exports = { f };", "'the module 'L' as a value' is not supported yet")]
  [TestCase("const L = require('./lib');\nconst { square: s } = L;\nmodule.exports = {};", "'a destructured export under another name' is not supported yet")]
  [TestCase("const L = require('./lib');\nconst { ['square']: square } = L;\nmodule.exports = {};", "'a destructured export under another name' is not supported yet")]
  [TestCase("const L = require('./lib');\nconst { square: { x } } = L;\nmodule.exports = {};", "'a destructured export under another name' is not supported yet")]
  [TestCase("const L = require('./lib');\nconst { ...rest } = L;\nmodule.exports = {};", "'a destructured export under another name' is not supported yet")]
  [TestCase("const L = require('./lib');\nfunction square() { return L.square(2); }\nmodule.exports = { square };", "'the name 'square', which 'lib.js' declares as well' is not supported yet")]
  [TestCase("const L = require('./lib');\nconst { cube } = L;\nmodule.exports = {};", "''cube', which the module 'L' does not export by name' is not supported yet")]
  [TestCase("const O = require('./ops');\nconst { Add } = O;\nmodule.exports = {};", "''Add', which the module 'O' does not export by name' is not supported yet")]
  [TestCase("const R = require('./renamed');\nconst { sq } = R;\nmodule.exports = {};", "''sq', which the module 'R' exports under another name' is not supported yet")]
  [TestCase("const R = require('./renamed');\nconst sq = R.sq;\nmodule.exports = {};", "''sq', which the module 'R' exports under another name' is not supported yet")]
  public void LinkThatIsNotSupported_IsRefusedByName(string main, string message) {
    var refusal = Refusal("self.js",
      ("self.js", main),
      ("plain.js", "function p() { return 1; }"),
      ("renamed.js", "/** @param {int32} a @returns {int32} */\nfunction square(a) { return Math.imul(a, a); }\nmodule.exports = { sq: square };"),
      ("ops.js", Helpers),
      ("lib.js", Factory("", "", Library)));
    Assert.That(refusal.Message, Is.EqualTo(message));
    Assert.That(refusal.File, Is.EqualTo(At("self.js")));
  }

  [TestCase("A, B", "require('./x')", "'the factory parameter 'B', which the wrapper gives no required file' is not supported yet")]
  [TestCase("{ a }", "require('./x')", "'a factory parameter that is no name' is not supported yet")]
  [TestCase("A", "root.A", "'a factory that its wrapper does not call with the files it requires' is not supported yet")]
  public void FactoryThatIsNotSupported_IsRefusedByName(string parameters, string requires, string message) {
    var refusal = Refusal("f.js", ("f.js", Factory(parameters, requires, "  return {};")), ("x.js", Factory("", "", "  return {};")));
    Assert.That(refusal.Message, Is.EqualTo(message));
  }

  [Test]
  public void FactoryReturningNothing_ExportsNothing() {
    var module = Imported("f.js", ("f.js", Factory("", "", "  /** @param {int32} a @returns {int32} */\n  function g(a) { return a | 0; }\n  return;")));
    Assert.That(module.Functions.Single().Name, Is.EqualTo("g"));
  }

  [Test]
  public void NamespaceOfTheEntry_IsImportedWhole() {
    var module = Imported("ops.js", ("ops.js", Helpers.Replace("    Unused: function(a) { return void a; }\n", "")));
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "Add", "Twice" }));
  }

  [Test]
  public void ExportThatIsNoName_IsRefusedWhereAModuleTakesSomethingOfIt_AndNotInTheEntry() {
    var refusal = Refusal("main.js", ("main.js", "const B = require('./bad');\nfunction f() { return B.x; }\nmodule.exports = { f };"), ("bad.js", Factory("", "", "  return 1;")));
    Assert.That((refusal.File, refusal.Message), Is.EqualTo((At("bad.js"), "'an export that is no name of the module' is not supported yet")));
    // A value computed in the export is a constant of that module (#3783); a module of nothing but that one is still refused where it is taken.
    var taken = Refusal("main.js", ("main.js", "const B = require('./bad');\nconst { x } = B;\nmodule.exports = { x };"), ("bad.js", "module.exports = { x: 1 };"));
    Assert.That((taken.File, taken.Message), Is.EqualTo((At("bad.js"), "'a file without a function' is not supported yet")));
    // The entry's object of data and its function value, which the translation has no member for, are warned about by name (#3783).
    var entry = Import("main.js",
      ("main.js", "/** @param {int32} a @returns {int32} */\nfunction f(a) { return a | 0; }\nmodule.exports = { f, PARAMETERS: { a: 1 }, g: function () { return 2; } };"));
    Assert.That(entry.Module!.Functions.Select(function => function.Name), Has.Member("f"));
    Assert.That(entry.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Line, diagnostic.Column)), Is.EqualTo(new[] {
      (JavaScriptFrontend.DroppedExport, DiagnosticSeverity.Warning, "export 'PARAMETERS' is not part of the translation", 3, 23),
      (JavaScriptFrontend.DroppedExport, DiagnosticSeverity.Warning, "export 'g' is not part of the translation", 3, 45)
    }));
  }

  [Test]
  public void RequiredFileUnderAnotherName_OrAnExportTakenUnderItsOwnName_IsThatModule() {
    var module = Imported("main.js",
      ("main.js", "const L = require('./lib');\nconst Other = L;\nconst square = Other.square;\n/** @param {int32} x @returns {int32} */\nfunction f(x) { return square(x) + Other.square(1); }\nmodule.exports = { f };"),
      ("lib.js", Factory("", "", Library)));
    Assert.That(IrInterpreter.Call(module, "f", [3]), Is.EqualTo(10));
  }

  [Test]
  public void ProblemOfARequiredFile_IsReportedThere() {
    var refusal = Refusal("main.js", ("main.js", "const B = require('./bad');\nmodule.exports = {};"), ("bad.js", "(function () { }(this, function () { return {}; }));"));
    Assert.That((refusal.File, refusal.Message), Is.EqualTo((At("bad.js"), "'a factory that its wrapper does not call with the files it requires' is not supported yet")));
  }

  [Test]
  public void MemberOfSomethingElseUnderItsOwnName_IsNoExportTaken() {
    var module = Imported("main.js", ("main.js", "const Ops = require('./ops');\nconst PI = Math.PI;\nconst plus = Ops.Add;\n/** @param {int32} x @returns {int32} */\nfunction f(x) { return Ops.Add(x, 1); }\nmodule.exports = { f };"), ("ops.js", Helpers));
    Assert.That(IrInterpreter.Call(module, "f", [1]), Is.EqualTo(2));
  }

  [Test]
  public void NameOfAModule_AsAKeyOrAPropertyName_IsNoUseOfTheModule() {
    var module = Imported("main.js",
      ("main.js", "const L = require('./lib');\n/** @returns {int32} */\nfunction f() { const o = { L: 3 }; return o.L + L.square(2); }\nmodule.exports = { f };"),
      ("lib.js", Factory("", "", Library)));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(7));
    var shorthand = Refusal("main.js",
      ("main.js", "const L = require('./lib');\nfunction f() { const o = { L }; return 1; }\nmodule.exports = { f };"),
      ("lib.js", Factory("", "", Library)));
    Assert.That(shorthand.Message, Is.EqualTo("'the module 'L' as a value' is not supported yet"));
  }

  [Test]
  public void ClassOfARequiredFile_IsReachedWhole_AndWhatAFileDoesBesidesDeclaringStays() {
    var module = Imported("main.js",
      ("main.js", "const B = require('./box');\nconst o = { a: { b: 1 } };\nif (Math.random()) { }\nif (!o) { }\nif (typeof o === 'undefined') { }\n/** @returns {int32} */\nfunction f() { return new B.Box().square(); }\nmodule.exports = { f };"),
      ("box.js", Factory("", "", """
          class Box {
            side = 3;
            constructor() { this.unused = 0; }
            /** @returns {int32} */
            square() { return Math.imul(this.side, this.side); }
          }
          class Spare { }
          const [first] = [1];
          void first;
          return { Box };
        """)));
    Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Name), Is.EqualTo(new[] { "Box" }));
    // The file's probe of Math.random runs as it loads, so the module needs a host (#3710).
    Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("f", []), Is.EqualTo(9));
    // A store the file makes when it loads stays, and runs: one the subset lacks is refused where it stands (#3710).
    var stored = Import("main.js", ("main.js", "const o = { a: { b: 1 } };\no.a.b = 2;\n/** @returns {int32} */\nfunction f() { return 1; }\nmodule.exports = { f };"));
    Assert.That(stored.Diagnostics.Select(diagnostic => (diagnostic.Line, diagnostic.Message)), Has.Some.EqualTo((2, "'an object literal written after it is built (o.a.b)' is not supported yet")));
  }

  /// <summary>
  /// Names two files declare that one of them does not export (#1376): renamed apart in that file, a
  /// shorthand property keeping its key - a function and a constant, read, called and in a shorthand.
  /// </summary>
  [Test]
  public void NameTwoFilesDeclare_IsRenamedInTheOneThatDoesNotExportIt() {
    var module = Imported("a.js",
      ("a.js", Factory("Lib", "require('./lib')", "  const scale = 5;\n  function helper(x) { return x + scale; }\n  function f() { return Lib.twice(3) + helper(1); }\n  return { f };")),
      ("lib.js", Factory("", "", "  const scale = 2;\n  function helper(x) { const o = { scale }; return x * o.scale; }\n  function twice(x) { return helper(x); }\n  return { twice };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(12));
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "helper", "helper_2" }));
    var three = Imported("a.js",
      ("a.js", Factory("Lib, Other", "require('./lib'), require('./other')", "  function helper(x) { return x + 100; }\n  function f() { return Lib.twice(3) + Other.half(8) + helper(1); }\n  return { f };")),
      ("lib.js", Factory("", "", "  function helper(x) { return x * 2; }\n  function twice(x) { return helper(x); }\n  return { twice };")),
      ("other.js", Factory("", "", "  function helper(x) { return x / 2; }\n  function half(x) { return helper(x); }\n  return { half };")));
    Assert.That(IrInterpreter.Call(three, "f", []), Is.EqualTo(111));
  }

  /// <summary>
  /// A name two files both export is renamed apart in the required one, whose export keeps the name, where no file reaches that
  /// export (#3794): each file's calls call its own function, and the entry's export keeps its name. node gives 1308 and 10.
  /// </summary>
  [Test]
  public void NameTwoFilesBothExport_IsRenamedInTheOneNoFileReaches() {
    var module = Imported("a.js",
      ("a.js", Factory("Lib", "require('./lib')", "  function square(a) { return a + a; }\n  function f() { return Lib.sumsq(2, 3) * 100 + square(4); }\n  return { f, square };")),
      ("lib.js", Factory("", "", "  function square(a) { return a * a; }\n  function sumsq(a, b) { return square(a) + square(b); }\n  return { square, sumsq };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(1308));
    Assert.That(IrInterpreter.Call(module, "square", [5.0]), Is.EqualTo(10.0));
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "square", "square_2" }));
  }

  /// <summary>Equivalence class: module.exports of an object, and a renamed name that a third file declares renamed again past it.</summary>
  [Test]
  public void NameTwoFilesBothExport_ThroughModuleExports_TakesAFreeName() {
    var module = Imported("main.js",
      ("main.js", "const L = require('./lib');\nconst O = require('./other');\nfunction square(a) { return a + a; }\nfunction f() { return L.sumsq(1, 2) + square(3) + O.square_2(); }\nmodule.exports = { f, square };"),
      ("lib.js", Factory("", "", "  function square(a) { return a * a; }\n  function sumsq(a, b) { return square(a) + square(b); }\n  return { square, sumsq };")),
      ("other.js", "function square_2() { return 100; }\nmodule.exports = { square_2 };"));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(111));
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "square", "square_2", "square_3" }));
  }

  /// <summary>Equivalence class: a class two files both export, each file making its own, as node gives 12.</summary>
  [Test]
  public void ClassThatTwoFilesBothExport_IsRenamedInTheOneNoFileReaches() {
    var module = Imported("main.js",
      ("main.js", "const B = require('./box');\nclass Box { v() { return 2; } }\nfunction f() { return B.make() * 10 + new Box().v(); }\nmodule.exports = { f, Box };"),
      ("box.js", Factory("", "", "  class Box { v() { return 1; } }\n  function make() { return new Box().v(); }\n  return { Box, make };")));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(12));
  }

  /// <summary>Error path: a class both files export, whose required one the entry reaches, stays refused.</summary>
  [Test]
  public void ClassThatTwoFilesBothExportAndTheEntryReaches_IsRefused() {
    var refusal = Refusal("main.js",
      ("main.js", "const B = require('./box');\nclass Box { }\nfunction f() { return new B.Box(); }\nmodule.exports = { Box, f };"),
      ("box.js", Factory("", "", "  class Box { }\n  return { Box };")));
    Assert.That(refusal.Message, Is.EqualTo("'the name 'Box', which 'box.js' declares as well' is not supported yet"));
  }

  [Test]
  public void WrapperAfterADirective_WithCarriageReturns_AndCommentsInItsNamespace_IsLinked() {
    var helpers = "'use strict';\n;\n" + Helpers.Replace(
      "    Unused: function(a) { return void a; }\n",
      "    \"Quoted\": function(a) { return void a; } // not reached\n    /* nor this */ ,\n    Unused: function(a) { return void a; }\n").Replace("\n", "\r\n");
    Assert.That(helpers, Does.Contain("Quoted"));
    var module = Imported("main.js",
      ("main.js", "const Ops = require('./ops');\n/** @param {int32} x @returns {int32} */\nfunction f(x) { return Ops.Twice(x); }\nmodule.exports = { f };"),
      ("ops.js", helpers));
    Assert.That(IrInterpreter.Call(module, "f", [5]), Is.EqualTo(10));
    var refusal = Refusal("main.js",
      ("main.js", "const Ops = require('./ops');\nfunction f(x) { return Ops.Twice(x) + void x; }\nmodule.exports = { f };"),
      ("ops.js", helpers));
    Assert.That((refusal.File, refusal.Line), Is.EqualTo((At("main.js"), 2)), "the lines of a file with carriage returns stay");
  }

  [Test]
  public void FactoryWhoseWrapperHasNoParameterForIt_IsRefused() {
    var refusal = Refusal("f.js", ("f.js", "(function () { }(this, function () { return {}; }));"));
    Assert.That(refusal.Message, Is.EqualTo("'a factory that its wrapper does not call with the files it requires' is not supported yet"));
  }

  [Test]
  public void SecondRequireOfTheSameFile_IsTheSameModule() {
    var twice = Imported("main.js",
      ("main.js", "const Ops = require('./ops');\nconst L = require('./lib');\nconst M = require('./lib.js');\n/** @param {int32} x @returns {int32} */\nfunction f(x) { return Ops.Add(L.square(x), M.square(1)); }\nmodule.exports = { f };"),
      ("ops.js", Helpers), ("lib.js", Factory("", "", Library)));
    Assert.That(IrInterpreter.Call(twice, "f", [3]), Is.EqualTo(10));
  }

}
