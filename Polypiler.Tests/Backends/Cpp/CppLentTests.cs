using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// What a function is passed stays what it was while the function gives the place it was read from another
/// value, or lets go what holds that place (#3226). Each function returns what the interpreter gives and the
/// source says, in C++17, C++20 and C++23.
/// </summary>
[TestFixture]
public sealed class CppLentTests {

  /// <summary>Test design 1 to 3, by the place a string or an array is read from.</summary>
  private const string Script = """
    export class Node {
      /** @param {string} name */
      constructor(name) { /** @type {string} */ this.name = name; /** @type {int32[]} */ this.data = [5, 6]; }
      /** @param {string} seen @returns {int32} */
      swap(seen) { this.name = 'x'; return seen.length; }
      /** @returns {int32} */
      own() { return this.swap(this.name); }
      /** @param {string} seen @returns {int32} */
      handOn(seen) { return this.swap(seen) + seen.length; }
      /** @param {boolean} first @returns {int32} */
      either(first) { return this.swap(first ? this.name : 'no'); }
      /** @returns {int32} */
      handed() { return this.handOn(this.name); }
    }
    export class Tree {
      constructor() { /** @type {Node} */ this.head = new Node('a name longer than the buffer of a string'); }
      /** @param {string} seen @returns {int32} */
      drop(seen) { this.head = new Node('b'); return seen.length; }
      /** @param {int32[]} seen @returns {int32} */
      dropData(seen) { this.head = new Node('b'); return seen[0] * 10 + seen.length; }
      /** @returns {int32} */
      name() { return this.drop(this.head.name); }
      /** @returns {int32} */
      data() { return this.dropData(this.head.data); }
    }
    /** @type {string} */
    let title = 'global';
    /** @param {string} seen @returns {int32} */
    function retitle(seen) { title = 'g'; return seen.length; }
    /** @param {string[]} list @param {string} seen @returns {int32} */
    function clear(list, seen) { list[0] = 'z'; return seen.length; }
    /** @param {string[]} list @param {string} seen @returns {int32} */
    function grow(list, seen) { for (let i = 0; i < 40; i++) list.push('more'); return seen.length; }
    /** @param {string} seen @param {function(): void} change @returns {int32} */
    function during(seen, change) { change(); return seen.length; }
    /** @returns {int32} */
    export function own() { return new Node('abc').own(); }
    /** @returns {int32} */
    export function handed() { return new Node('abc').handed(); }
    /** @returns {int32} */
    export function either() { return new Node('abc').either(true); }
    /** @returns {int32} */
    export function name() { return new Tree().name(); }
    /** @returns {int32} */
    export function data() { return new Tree().data(); }
    /** @returns {int32} */
    export function global() { return retitle(title); }
    /** @returns {int32} */
    export function element() { const list = ['four', 'b']; return clear(list, list[0]); }
    /** @returns {int32} */
    export function grown() { const list = ['an element longer than the buffer of a string']; return grow(list, list[0]); }
    /** @returns {int32} */
    export function captured() { let text = 'five5'; const seen = during(text, () => { text = 'y'; }); return seen * 10 + text.length; }
    """;

  /// <summary>Test design 5: a value of a map, in C#, whose dictionaries a function takes.</summary>
  private const string Maps = """
    using System.Collections.Generic;

    public static class Snippet {
      static int Put(Dictionary<string, string> map, string seen) { map["k"] = "x"; return seen.Length; }
      public static int Maps() { var map = new Dictionary<string, string>(); map["k"] = "four"; return Put(map, map["k"]) * 10 + map["k"].Length; }
    }
    """;

  /// <summary>Test design 4 and 6: a call of a slot, and a field a closure of the constructor stores.</summary>
  private const string Indirect = """
    export class Reader {
      constructor() { /** @type {string} */ this.name = 'abc'; }
      /** @param {string} seen @returns {int32} */
      take(seen) { return seen.length; }
      /** @returns {int32} */
      own() { return this.take(this.name); }
    }
    export class Writer extends Reader {
      constructor() { super(); }
      /** @param {string} seen @returns {int32} */
      take(seen) { this.name = 'x'; return seen.length; }
    }
    export class Late {
      /** @param {string} name */
      constructor(name) {
        /** @type {string} */ this.name = name;
        /** @type {function(): void} */ this.change = () => { this.name = 'x'; };
      }
      /** @param {string} seen @returns {int32} */
      take(seen) { this.change(); return seen.length; }
      /** @returns {int32} */
      own() { return this.take(this.name); }
    }
    /** @returns {int32} */
    export function slots() { return new Writer().own() * 10 + new Reader().own(); }
    /** @returns {int32} */
    export function closures() { const late = new Late('abc'); return late.own() * 10 + late.name.length; }
    """;

  /// <summary>Test design 8 and 9: a place nothing replaces, and a function that replaces nothing.</summary>
  private const string Kept = """
    export class Node {
      /** @param {string} name */
      constructor(name) { /** @type {string} */ this.fixed = name; /** @type {string} */ this.name = name; this.count = 0; }
      /** @param {string} given */
      rename(given) { this.name = given; }
      /** @param {string} still @returns {int32} */
      change(still) { this.name = 'x'; return still.length; }
      /** @param {string} read @returns {int32} */
      look(read) { this.count = this.count + 1; return read.length; }
      /** @returns {int32} */
      run() { return this.change(this.fixed) + this.look(this.name) + this.change('constant'); }
    }
    """;

  private static readonly string[] _script = ["own", "handed", "either", "name", "data", "global", "element", "grown", "captured"];
  private static readonly int[] _expected = [3, 6, 3, 41, 52, 6, 4, 45, 51];

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("snippet.js", source);
    Assert.That(result.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return result.Module!;
  }

  private static void Runs(IrModule module, IReadOnlyList<string> names, int[] expected) {
    var functions = names.Select(name => module.Functions.Single(function => function.IsPublic && function.Name.Split('.')[^1] == name)).ToList();
    Assert.That(functions.Select(function => Convert.ToInt32(Eval(module, function.Name), CultureInfo.InvariantCulture)), Is.EqualTo(expected));
    var calls = string.Join(" << ' ' << ", names.Select(name => $"snippet::{name.ToLowerInvariant()}()"));
    CompileAndRunAllStandards(module, $$"""
      #include "snippet.hpp"
      #include <iostream>
      int main() { std::cout << {{calls}}; }
      """, output => Assert.That(output, Is.EqualTo(string.Join(' ', expected))));
  }

  [Test, Category("Slow")]
  public void AParameter_KeepsWhatItWasPassed() => Runs(Import(Script), _script, _expected);

  [Test, Category("Slow")]
  public void AParameter_KeepsWhatItWasPassed_AcrossSlotsAndClosures() => Runs(Import(Indirect), ["slots", "closures"], [33, 31]);

  [Test, Category("Slow")]
  public void AParameter_KeepsTheValueOfAMap() => Runs(ImportCSharp(Maps), ["Maps"], [41]);

  /// <summary>Test design 8 and 9: no copy is made that nobody could see.</summary>
  [Test]
  public void AParameter_IsAReferenceWhereNothingReplacesWhatItNames() {
    var header = Header(Import(Kept));
    Assert.That(header, Does.Contain("change(const std::string& still)").And.Contain("look(const std::string& read)").And.Contain("rename(const std::string& given)"));
  }

  private static string Header(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;

  /// <summary>Test design 7 and 8: the ways an expression names a place, by how the function that replaces it takes its parameter.</summary>
  [TestCase("global", true)]
  [TestCase("other", false)]
  [TestCase("choice", true)]
  [TestCase("coalesce", true)]
  [TestCase("unwrap", true)]
  [TestCase("union", true)]
  [TestCase("text", false)]
  public void AParameter_IsACopyWhereTheWayToItsArgumentIsReplaced(string way, bool isCopied) {
    var union = IrType.Union(IrType.String, IrType.I32);
    var (title, other) = (new IrGlobal("title", IrType.String, new IrStrConst("a")), new IrGlobal("other", IrType.String, new IrStrConst("b")));
    var (maybe, either) = (new IrGlobal("maybe", IrType.Optional(IrType.String), new IrNone(IrType.Optional(IrType.String))), new IrGlobal("either", union, new IrUnionOf(union, 1, new IrStrConst("c"))));
    var seen = L("seen", IrType.String);
    IrExpr argument = way switch {
      "global" => new IrGlobalRef(title),
      "other" => new IrGlobalRef(other),
      "choice" => new IrConditional(B(true), new IrGlobalRef(other), new IrGlobalRef(title)),
      "coalesce" => new IrCoalesce(new IrGlobalRef(maybe), new IrStrConst("d")),
      "unwrap" => new IrUnwrap(new IrGlobalRef(maybe)),
      "union" => new IrUnionValue(new IrGlobalRef(either), 1),
      _ => new IrStrConst("d")
    };
    var module = new IrModule("Snippet", [
      Function("Take", IrType.I32, [seen], new IrGlobalAssign(title, new IrStrConst("x")), new IrGlobalAssign(maybe, new IrNone(maybe.Type)),
        new IrGlobalAssign(either, new IrUnionOf(union, 0, I(1))), new IrReturn(I(1))),
      Function("Run", IrType.I32, [], new IrReturn(new IrCall("Take", IrType.I32, [argument])))
    ]) { Globals = [title, other, maybe, either] };
    Assert.That(Header(module), Does.Contain(isCopied ? "take(std::string seen)" : "take(const std::string& seen)"));
  }

}
