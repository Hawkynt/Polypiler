using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An object inside the object a required file exports, as <c>OpCodes.UInt64</c> is, is imported function by
/// function: what the entry does not reach of it is left out, and refuses nothing. The expected values are those
/// node gives for the same files. <c>broken</c> is a function the subset does not take.
/// </summary>
[TestFixture]
public sealed class JavaScriptNestedNamespaceTests {

  private static string At(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "polypiler-nested", name));

  private const string Members = """
        /** @param {int32} a @returns {int32} */
        broken: function(a) { return void a; },
        BASE: 7,
        /** @param {int32} a @param {int32} b @returns {int32} */
        add: function(a, b) { return (a + b) | 0; } /* the sum, with a comma */ ,
        /** @param {int32} a @returns {int32} */
        twice: function(a) { return Ops.U.add(a, a); },
    """;

  private static ImportResult Import(string body, string last = "last: function(a) { return void a; }", string members = Members) {
    var files = new Dictionary<string, string> {
      [At("main.js")] = $"const Ops = require('./ops');\n/** @returns {{int32}} */\nfunction f() {{ {body} }}\nmodule.exports = {{ f }};",
      [At("ops.js")] = $$"""
        (function(global) {
          'use strict';
          const Ops = {
            /** @param {int32} a @param {int32} b @returns {int32} */
            Less: function(a, b) { return (a - b) | 0; },
            U: {
        {{members}}
              {{last}}
            },
            TABLE: [5, 6, 7],
            Unused: function(a) { return void a; }
          };
          if (typeof module !== 'undefined' && module.exports) {
            module.exports = Ops;
          }
        })(typeof global !== 'undefined' ? global : this);
        """.ReplaceLineEndings("\n")
    };
    return JavaScriptFrontend.Import(At("main.js"), files[At("main.js")], null, path => files.GetValueOrDefault(path));
  }

  [TestCase("return Ops.U.add(1, 2);", 3, new[] { "add" })]
  [TestCase("return Ops.U.twice(4);", 8, new[] { "add", "twice" })]
  [TestCase("return Ops.U.add(1, 2) * 10 + Ops.U.twice(3);", 36, new[] { "add", "twice" })]
  [TestCase("return Ops.Less(Ops.U.add(1, 2), 1);", 2, new[] { "Less", "add" })]
  [TestCase("return Ops.Less(3, 1);", 2, new[] { "Less" })]
  public void OnlyTheFunctionsTheEntryReaches_AreImported(string body, int expected, string[] functions) {
    var result = Import(body);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(expected));
    Assert.That(result.Module!.Functions.Select(function => function.Name), Has.Exactly(functions.Length + 1).Items);
    Assert.That(result.Module.Functions.Select(function => function.Name.Split('.', '_')[^1]), Is.SupersetOf(functions));
  }

  /// <summary>
  /// Where the functions reached cannot be told by name the object is imported whole, and what the subset does not
  /// take in it is refused there: the object as a value, alone or after a call of one of its functions, a member by
  /// an expression, one the object does not have, the object around it as a value, a <c>this</c>, a spread, a
  /// computed key and a key that is no identifier inside it.
  /// </summary>
  [TestCase("return Object.keys(Ops.U).length;", "last: function(a) { return 1; }")]
  [TestCase("const s = Ops.U.add(1, 2); return s + Object.keys(Ops.U).length;", "last: function(a) { return 1; }")]
  [TestCase("const k = 'add'; return Ops.U[k](1, 2);", "last: function(a) { return 1; }")]
  [TestCase("return Ops.U.missing === undefined ? 1 : 2;", "last: function(a) { return 1; }")]
  [TestCase("return Object.keys(Ops).length + Ops.U.add(1, 2);", "last: function(a) { return 1; }")]
  [TestCase("return Ops.U.add(1, 2);", "last: function(a) { return this.add(a, 1); }")]
  [TestCase("return Ops.U.add(1, 2);", "...{ last: 1 }")]
  [TestCase("return Ops.U.add(1, 2);", "['la' + 'st']: 1")]
  [TestCase("return Ops.U.add(1, 2);", "'last': 1")]
  public void AnObjectNotReachedByName_IsImportedWhole(string body, string last) {
    var result = Import(body, last);
    Assert.That(result.Module, Is.Null);
    var line = Import("return Ops.U.broken(1);").Diagnostics.Single(diagnostic => diagnostic.File == At("ops.js")).Line;
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.File == At("ops.js")).Select(diagnostic => diagnostic.Line), Does.Contain(line), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Error path: a function the entry reaches is refused where it stands.</summary>
  [Test]
  public void ReachedFunctionTheSubsetDoesNotTake_IsRefusedInItsFile() {
    var refusal = Import("return Ops.U.broken(1);");
    Assert.That(refusal.Module, Is.Null);
    Assert.That((refusal.Diagnostics[0].File, refusal.Diagnostics[0].Line), Is.EqualTo((At("ops.js"), 8)));
  }

  /// <summary>Error path: a member of a property that is no object is refused where the entry reads it, and brings in nothing else of the required file.</summary>
  [Test]
  public void MemberOfAPropertyThatIsNoObject_IsRefusedInTheEntry() {
    var refusal = Import("return Ops.TABLE.length;");
    Assert.That(refusal.Module, Is.Null);
    Assert.That(refusal.Diagnostics.Select(diagnostic => diagnostic.File), Is.All.EqualTo(At("main.js")));
    Assert.That(refusal.Diagnostics[0].Message, Does.Contain("Ops.TABLE"));
  }

}
