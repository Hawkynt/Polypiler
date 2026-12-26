using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A parameter that is an object, a shared array or a function value is a reference to the pointer or the function
/// value it was passed, and a copy where the function may give the place it was read from another one (#3578).
/// </summary>
[TestFixture]
public sealed class CppPointerParameterTests {

  /// <summary>Test design 1 to 7, by the place an argument is read from.</summary>
  private const string Script = """
    export class Link {
      /** @param {int32} size @param {Link|null} next */
      constructor(size, next) { /** @type {int32} */ this.size = size; /** @type {Link|null} */ this.next = next; }
    }
    export class Chain {
      constructor() {
        /** @type {Link} */ this.head = new Link(7, new Link(9, new Link(11, null)));
        /** @type {int32} */ this.reads = 0;
        /** @type {function(int32): int32} */ this.hook = (/** @type {int32} */ value) => value + 1;
      }
      /** @param {Link} seen @returns {int32} */
      replace(seen) { this.head = new Link(2, null); return seen.size; }
      /** @param {Link} seen @returns {int32} */
      handOn(seen) { return this.replace(seen) * 10 + seen.size; }
      /** @param {Link} link @returns {int32} */
      adopt(link) { this.head = link; return link.size * 10 + this.head.size; }
      /** @param {Link} read @returns {int32} */
      look(read) { this.reads = this.reads + 1; return read.size; }
      /** @param {function(int32): int32} hook @returns {int32} */
      rehook(hook) { this.hook = (/** @type {int32} */ value) => value + 2; return hook(4); }
      /** @returns {int32} */
      replaced() { return this.replace(this.head); }
      /** @returns {int32} */
      handed() { return this.handOn(this.head); }
      /** @returns {int32} */
      unlinked() { const next = this.head.next; return next === null ? 0 : this.adopt(next); }
      /** @returns {int32} */
      looked() { return this.look(this.head) * 10 + this.reads; }
      /** @returns {int32} */
      hooked() { return this.rehook(this.hook) * 10 + this.hook(4); }
    }
    export class Skipping extends Chain {
      constructor() { super(); }
      /** @param {Link} read @returns {int32} */
      look(read) { this.head = new Link(3, null); return read.size + this.head.size; }
    }
    /** @type {Link} */
    let first = new Link(5, null);
    /** @param {Link} seen @returns {int32} */
    function advance(seen) { first = new Link(6, null); return seen.size * 10 + first.size; }
    /** @param {Link[]} list @param {Link} seen @returns {int32} */
    function clear(list, seen) { list[0] = new Link(1, null); return seen.size * 10 + list[0].size; }
    /** @param {Link} seen @param {function(): void} change @returns {int32} */
    function during(seen, change) { change(); return seen.size; }
    /** @param {Link} link @returns {int32} */
    function last(link) { while (link.next !== null) link = link.next; return link.size; }
    /** @param {Link} link @returns {function(): int32} */
    function keeper(link) { return () => link.size; }
    /** @param {Link} link @returns {int32} */
    export function sizeOf(link) { return link.size; }
    /** @returns {int32} */
    export function replaced() { return new Chain().replaced(); }
    /** @returns {int32} */
    export function handed() { return new Chain().handed(); }
    /** @returns {int32} */
    export function unlinked() { return new Chain().unlinked(); }
    /** @returns {int32} */
    export function looked() { return new Chain().looked(); }
    /** @returns {int32} */
    export function hooked() { return new Chain().hooked(); }
    /** @returns {int32} */
    export function slot() { return new Skipping().looked(); }
    /** @returns {int32} */
    export function global() { return advance(first); }
    /** @returns {int32} */
    export function element() { const list = [new Link(8, null)]; return clear(list, list[0]); }
    /** @returns {int32} */
    export function captured() { let link = new Link(6, null); const seen = during(link, () => { link = new Link(1, null); }); return seen * 10 + link.size; }
    /** @returns {int32} */
    export function assigned() { const link = new Link(4, new Link(3, null)); return last(link) * 10 + sizeOf(link); }
    /** @returns {int32} */
    export function kept() { const size = keeper(new Link(12, null)); return size(); }
    """;

  private static readonly string[] _names = ["replaced", "handed", "unlinked", "looked", "hooked", "slot", "global", "element", "captured", "assigned", "kept"];

  /// <summary>What node v22 gives for each of <see cref="_names"/>.</summary>
  private static readonly int[] _expected = [7, 77, 99, 71, 56, 100, 56, 81, 61, 34, 12];

  private static IrModule Import() {
    var result = JavaScriptFrontend.Import("snippet.js", Script);
    Assert.That(result.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return result.Module!;
  }

  private static string Source(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Test design 2 to 8: each function gives what node gives, and <c>null</c> is refused where its field is read.</summary>
  [Test, Category("Slow")]
  public void AParameter_KeepsTheObjectItWasPassed() {
    var module = Import();
    Assert.That(_names.Select(name => Convert.ToInt32(Eval(module, module.Functions.Single(function => function.IsPublic && function.Name.Split('.')[^1] == name).Name), CultureInfo.InvariantCulture)), Is.EqualTo(_expected));
    CompileAndRunAllStandards(module, $$"""
      #include "snippet.hpp"
      #include <iostream>
      #include <stdexcept>
      int main() {
        std::cout << {{string.Join(" << ' ' << ", _names.Select(name => $"snippet::{name}()"))}};
        try { snippet::size_of(nullptr); } catch (const std::runtime_error& error) { std::cout << ' ' << error.what(); }
      }
      """, output => Assert.That(output, Is.EqualTo(string.Join(' ', _expected) + " null reference")));
  }

  /// <summary>Test design 1, 3 and 6: a reference where nothing replaces what the parameter names.</summary>
  [TestCase("std::int32_t size_of(const std::shared_ptr<Link>& link) {")]
  [TestCase("Link::Link(std::int32_t size, const std::shared_ptr<Link>& next) {")]
  [TestCase("keeper(const std::shared_ptr<Link>& link) {")]
  // Test design 2: a value where a call replaces the place, itself or through a function it calls.
  [TestCase("std::int32_t Chain::replace(std::shared_ptr<Link> seen) {")]
  [TestCase("double Chain::hand_on(std::shared_ptr<Link> seen) {")]
  [TestCase("double Chain::rehook(std::function<double(std::int32_t)> hook) {")]
  [TestCase("static double advance(std::shared_ptr<Link> seen) {")]
  [TestCase("static std::int32_t during(std::shared_ptr<Link> seen, const std::function<void()>& change) {")]
  // Test design 4: in every method of a slot.
  [TestCase("double Chain::look(std::shared_ptr<Link> read) {")]
  [TestCase("double Skipping::look(std::shared_ptr<Link> read) {")]
  // Test design 5: the parameter is assigned.
  [TestCase("static std::int32_t last(std::shared_ptr<Link> link) {")]
  public void AParameter_IsAReferenceWhereNothingReplacesWhatItNames(string definition) => Assert.That(Source(Import()), Does.Contain(definition));

  /// <summary>Test design 1 and 2: an array C++ holds by a pointer, by whether the function called replaces the global it is read from.</summary>
  [TestCase(false, "take(const std::shared_ptr<std::vector<std::int32_t>>& seen)")]
  [TestCase(true, "take(std::shared_ptr<std::vector<std::int32_t>> seen)")]
  public void ASharedArray_IsAReferenceUnlessItsPlaceIsReplaced(bool isReplaced, string declaration) {
    var ints = IrType.List(IrType.I32);
    var (data, other) = (new IrGlobal("data", ints, new IrNull(ints)), new IrGlobal("other", ints, new IrNull(ints)));
    var seen = L("seen", ints);
    var module = new IrModule("Snippet", [
      Function("Take", IrType.Bool, [seen], new IrGlobalAssign(isReplaced ? data : other, new IrNull(ints)), new IrReturn(new IrIsNull(R(seen)))),
      Function("Set", IrType.Void, [], new IrGlobalAssign(data, new IrCollection(IrCollectionOp.ListNew, ints, []))),
      Function("Run", IrType.Bool, [], new IrReturn(new IrCall("Take", IrType.Bool, [new IrGlobalRef(data)])))
    ]) { Globals = [data, other] };
    Assert.That(Source(module), Does.Contain(declaration));
  }

}
