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
/// value, or lets go what holds that place (#3226, #3350). Each function returns what the interpreter gives and the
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

  /// <summary>The places a <c>bigint</c> is read from (#3350), its digits in the value (64 bits) and in an array (700 bits).</summary>
  private const string BigInts = """
    export class Counter {
      /** @param {bigint} start */
      constructor(start) { /** @type {bigint} */ this.at = start; /** @type {bigint} */ this.fixed = start; }
      /** @param {bigint} seen @returns {bigint} */
      reset(seen) { this.at = 1n; return seen + this.at; }
      /** @param {bigint} seen @returns {bigint} */
      handOn(seen) { return this.reset(seen) + seen; }
      /** @param {bigint} read @returns {bigint} */
      look(read) { return read + this.fixed; }
      /** @param {bigint} read @param {bigint} other @returns {bigint} */
      mixed(read, other) { return read * 10n + other; }
      /** @returns {bigint} */
      both() { return this.mixed(this.at, this.reset(this.at)); }
      /** @returns {bigint} */
      own() { return this.reset(this.at); }
      /** @returns {bigint} */
      handed() { return this.handOn(this.at); }
      /** @returns {bigint} */
      kept() { return this.look(this.at); }
    }
    export class Skipping extends Counter {
      /** @param {bigint} start */
      constructor(start) { super(start); }
      /** @param {bigint} read @returns {bigint} */
      look(read) { this.at = 9n; return read + this.at; }
    }
    export class Holder {
      constructor() { /** @type {Counter} */ this.head = new Counter(1n << 700n); }
      /** @param {bigint} seen @returns {bigint} */
      drop(seen) { this.head = new Counter(2n); return seen >> 690n; }
      /** @returns {bigint} */
      run() { return this.drop(this.head.at); }
    }
    /** @type {bigint} */
    let state = 1n << 700n;
    /** @param {bigint} seen @returns {bigint} */
    function advance(seen) { state = 3n; return (seen >> 699n) + state; }
    /** @param {bigint[]} words @param {bigint} seen @returns {bigint} */
    function clear(words, seen) { words[0] = 0n; return seen; }
    /** @param {bigint} seen @param {function(): void} change @returns {bigint} */
    function during(seen, change) { change(); return seen; }
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function gcd(a, b) { while (b !== 0n) { const rest = a % b; a = b; b = rest; } return a; }
    /** @param {bigint} added @returns {function(bigint): bigint} */
    function adder(added) { return (/** @type {bigint} */ value) => value + added; }
    /** @returns {bigint} */
    export function own() { return new Counter(5n).own(); }
    /** @returns {bigint} */
    export function handed() { return new Counter(5n).handed(); }
    /** @returns {bigint} */
    export function kept() { return new Counter(5n).kept(); }
    /** @returns {bigint} */
    export function slot() { return new Skipping(5n).kept(); }
    /** @returns {bigint} */
    export function object() { return new Holder().run(); }
    /** @returns {bigint} */
    export function global() { return advance(state); }
    /** @returns {bigint} */
    export function element() { const words = [-7n, 8n]; return clear(words, words[0]) + words[0]; }
    /** @returns {bigint} */
    export function unsigned64() { const words = [7n, 8n]; return clear(words, words[0]) + words[0]; }
    /** @returns {bigint} */
    export function captured() { let word = 6n; const seen = during(word, () => { word = 1n; }); return seen * 10n + word; }
    /** @returns {bigint} */
    export function assigned() { const a = 48n; return gcd(a, 36n) + a; }
    /** @returns {bigint} */
    export function twice() { return new Counter(3n).both(); }
    /** @returns {bigint} */
    export function closure() { const add = adder(1n << 70n); return add(4n) >> 68n; }
    """;

  /// <summary>What node v22 gives for each of <see cref="BigInts"/>.</summary>
  private static readonly (string Name, string Value)[] _bigInts = [("own", "6"), ("handed", "11"), ("kept", "10"), ("slot", "14"), ("object", "1024"), ("global", "5"),
    ("element", "-7"), ("unsigned64", "7"), ("captured", "61"), ("assigned", "60"), ("twice", "34"), ("closure", "4")];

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

  /// <summary>#3350: a parameter of an integer of any size keeps its value whatever the call replaces.</summary>
  [Test, Category("Slow")]
  public void ABigIntParameter_KeepsWhatItWasPassed() {
    var module = Import(BigInts);
    Assert.Multiple(() => {
      foreach (var (name, value) in _bigInts)
        Assert.That(Eval(module, module.Functions.Single(function => function.IsPublic && function.Name.Split('.')[^1] == name).Name)?.ToString(), Is.EqualTo(value), name);
    });
    CompileAndRunAllStandards(module, $$"""
      #include "snippet.hpp"
      #include <iostream>
      int main() { std::cout << {{string.Join(" << ' ' << ", _bigInts.Select(expected => $"snippet::{expected.Name}().to_double()"))}}; }
      """, output => Assert.That(output, Is.EqualTo(string.Join(' ', _bigInts.Select(expected => expected.Value)))));
  }

  /// <summary>#3350: a reference where nothing replaces what the parameter names, a value where a call does, where a method of the slot does, or where the function does.</summary>
  [TestCase("PlyBigInt Counter::mixed(const PlyBigInt& read, const PlyBigInt& other) {")]
  [TestCase("adder(const PlyBigInt& added) {")]
  [TestCase("Counter::Counter(const PlyBigInt& start)")]
  [TestCase("PlyBigInt Counter::reset(PlyBigInt seen) {")]
  [TestCase("PlyBigInt Counter::look(PlyBigInt read) {")]
  [TestCase("PlyBigInt Skipping::look(PlyBigInt read) {")]
  [TestCase("PlyBigInt Holder::drop(PlyBigInt seen) {")]
  [TestCase("static PlyBigInt advance(PlyBigInt seen) {")]
  [TestCase("static PlyBigInt clear(std::vector<PlyBigInt>& words, PlyBigInt seen) {")]
  [TestCase("static PlyBigInt gcd(PlyBigInt a, PlyBigInt b) {")]
  public void ABigIntParameter_IsAReferenceWhereNothingReplacesWhatItNames(string definition)
    => Assert.That(CppEmitter.Emit(Legalize(Import(BigInts), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(definition));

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
      "choice" => new IrConditional(new IrIsNone(new IrGlobalRef(maybe)), new IrGlobalRef(other), new IrGlobalRef(title)),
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

  /// <summary>#4592: a function that reads through a view nobody writes through replaces nothing; what is written through another is not known.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void AParameter_IsAReferenceWhereTheFunctionOnlyReadsThroughAView(bool isReadOnly) {
    var title = new IrGlobal("title", IrType.String, new IrStrConst("a"));
    var seen = L("seen", IrType.String);
    var data = L("data", IrType.Array(IrType.U8));
    IrExpr length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [R(data)])]);
    IrStmt[] body = isReadOnly ? [new IrReturn(length)]
      : [new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [R(data)]), new IrConst(IrType.U8, 7)])), new IrReturn(length)];
    var module = new IrModule("Snippet", [
      Function("Take", IrType.I32, [seen, data], body),
      Function("Rename", IrType.I32, [], new IrGlobalAssign(title, new IrStrConst("x")), new IrReturn(I(1))),
      Function("Run", IrType.I32, [data], new IrReturn(new IrCall("Take", IrType.I32, [new IrGlobalRef(title), R(data)])))
    ]) { Globals = [title] };
    Assert.That(Header(module), Does.Contain(isReadOnly ? "take(const std::string& seen" : "take(std::string seen"));
  }

}
