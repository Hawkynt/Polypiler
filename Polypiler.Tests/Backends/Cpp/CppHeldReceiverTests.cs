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
/// What a call is made on lives until the call has returned, also where the function called gives the place it
/// was read from another value (#3297). Each function returns what the interpreter gives and the source says;
/// the source shows where C++ holds the object and where it does not.
/// </summary>
[TestFixture]
public sealed class CppHeldReceiverTests {

  /// <summary>Test design 1, 2 and 4, by the place the object is read from.</summary>
  private const string Places = """
    export class Tree {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; }
      /** @param {Holder} holder @returns {int32} */
      drop(holder) { holder.tree = new Tree(2); return this.size; }
      /** @param {Tree[]} list @returns {int32} */
      clear(list) { list[0] = new Tree(3); return this.size; }
      /** @returns {int32} */
      retire() { root = new Tree(4); return this.size; }
      /** @param {function(): void} change @returns {int32} */
      during(change) { change(); return this.size; }
      /** @returns {int32} */
      look() { return this.size; }
    }
    /** @type {Tree} */
    let root = new Tree(9);
    export class Holder {
      constructor() { /** @type {Tree} */ this.tree = new Tree(7); }
      /** @returns {int32} */
      run() { return this.tree.drop(this) * 10 + this.tree.look(); }
    }
    export class Bell {
      constructor() {
        /** @type {int32} */ this.rung = 1;
        const start = 4;
        /** @type {function(): int32} */ this.ring = () => { this.ring = () => 5; return start + this.rung; };
      }
    }
    /** @returns {int32} */
    export function run() {
      const list = [new Tree(8)];
      let tree = new Tree(6);
      const bell = new Bell();
      let sum = new Holder().run();
      sum = sum * 100 + list[0].clear(list) * 10 + list[0].look();
      sum = sum * 100 + root.retire() * 10 + root.look();
      sum = sum * 10 + tree.during(() => { tree = new Tree(1); });
      return sum * 100 + bell.ring() * 10 + bell.ring();
    }
    """;

  /// <summary>Test design 3: the object that holds the field goes, and only the method below replaces the field.</summary>
  private const string Ways = """
    export class Leaf {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; }
      /** @param {Tree} tree @returns {int32} */
      fall(tree) { tree.branch = new Branch(1); return this.size; }
    }
    export class Branch {
      /** @param {int32} size */
      constructor(size) { /** @type {Leaf} */ this.leaf = new Leaf(size); }
    }
    export class Tree {
      constructor() { /** @type {Branch} */ this.branch = new Branch(7); /** @type {State} */ this.state = new State(3); }
      /** @returns {int32} */
      shed() { return this.branch.leaf.fall(this); }
      /** @returns {int32} */
      step() { return this.state.next(this); }
    }
    export class State {
      /** @param {int32} at */
      constructor(at) { /** @type {int32} */ this.at = at; }
      /** @param {Tree} tree @returns {int32} */
      next(tree) { return this.at; }
    }
    export class Begin extends State {
      constructor() { super(5); }
      /** @param {Tree} tree @returns {int32} */
      next(tree) { tree.state = new State(6); return this.at; }
    }
    /** @returns {int32} */
    export function run() {
      const tree = new Tree();
      tree.state = new Begin();
      return tree.shed() * 100 + tree.step() * 10 + tree.step();
    }
    """;

  /// <summary>Test design 5: a getter.</summary>
  private const string Getter = """
    public sealed class Part {
      public int Size;
      public Shelf Home;
      public Part(int size, Shelf home) { Size = size; Home = home; }
      public int Taken { get { Home.First = null; return Size; } }
    }
    public sealed class Shelf {
      public Part First;
      public int Take() { return First.Taken; }
    }
    public static class Snippet {
      public static int Run() { var shelf = new Shelf(); shelf.First = new Part(8, shelf); return shelf.Take() * 10 + (shelf.First == null ? 1 : 0); }
    }
    """;

  /// <summary>Test design 6: nothing is replaced while the object is called.</summary>
  private const string Kept = """
    export class Tree {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; /** @type {function(): int32} */ this.count = () => 3; }
      /** @param {Holder} holder @returns {int32} */
      drop(holder) { holder.tree = new Tree(2); return this.look(); }
      /** @returns {int32} */
      look() { return this.size; }
    }
    export class Holder {
      constructor() { /** @type {Tree} */ this.tree = new Tree(7); /** @type {Tree} */ this.fixed = new Tree(5); }
      /** @returns {int32} */
      run() {
        const own = new Tree(1);
        return this.tree.look() + this.fixed.drop(this) + own.drop(this) + this.fixed.count();
      }
    }
    """;

  private static IrModule Import(string source) {
    if (source.StartsWith("public", StringComparison.Ordinal))
      return ImportCSharp(source);

    var result = JavaScriptFrontend.Import("snippet.js", source);
    Assert.That(result.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return result.Module!;
  }

  private static string Source(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase(Places, 728394655)]
  [TestCase(Ways, 756)]
  [TestCase(Getter, 81)]
  [Category("Slow")]
  public void AMethod_RunsOnItsObjectToTheEnd(string source, int expected) {
    var module = Import(source);
    var function = module.Functions.Single(candidate => candidate.IsPublic && candidate.Parameters.Count == 0 && candidate.Name.Split('.')[^1] is "run" or "Run" && !candidate.Name.Contains("Holder", StringComparison.Ordinal)).Name;
    Assert.That(Convert.ToInt64(Eval(module, function), CultureInfo.InvariantCulture), Is.EqualTo(expected));
    CompileAndRunAllStandards(module, """
      #include "snippet.hpp"
      #include <iostream>
      int main() { std::cout << static_cast<long long>(snippet::run()); }
      """, output => Assert.That(output, Is.EqualTo(expected.ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 1 to 5: the copy that keeps the object, which no run without a sanitizer is sure to miss.</summary>
  [TestCase(Places, "ply_nonnull(std::shared_ptr<Tree>(this->tree))->drop(")]
  // list[0] of a list of objects is read in range or as null since #3372; the receiver is still held.
  [TestCase(Places, "ply_nonnull(std::shared_ptr<Tree>((static_cast<std::uint32_t>(static_cast<std::int32_t>(list.size())) > static_cast<std::uint32_t>(0)) ? ply_at(list, 0) : nullptr))->clear(list)")]
  [TestCase(Places, "ply_nonnull(std::shared_ptr<Tree>(ply_g_root))->retire()")]
  [TestCase(Places, "ply_nonnull(std::shared_ptr<Tree>(*tree))->during(")]
  [TestCase(Places, "ply_nonnull_fn(std::function<double()>(bell->ring))()")]
  [TestCase(Ways, "->leaf))->fall(")]
  [TestCase(Ways, "ply_nonnull(std::shared_ptr<State>(this->state))->next(")]
  [TestCase(Getter, "ply_nonnull(std::shared_ptr<Part>(this->")]
  public void AnObject_IsHeldWhereTheCallMayLetItGo(string source, string call) => Assert.That(Source(Import(source)), Does.Contain(call));

  /// <summary>Test design 6: no copy is made that nobody could see.</summary>
  [TestCase("ply_nonnull(this->tree)->look()")]
  [TestCase("ply_nonnull(this->fixed)->drop(")]
  [TestCase("own->drop(")]
  [TestCase("this->look()")]
  [TestCase("->count)()")]
  public void AnObject_IsCalledThroughItsPlaceWhereNothingReplacesIt(string call)
    => Assert.That(Source(Import(Kept)), Does.Contain(call).And.Not.Contain("ply_nonnull(std::shared_ptr").And.Not.Contain("ply_nonnull_fn(std::function"));

  /// <summary>Test design 8: the null reference is still found, before the method runs.</summary>
  [Test, Category("Slow")]
  public void AHeldObject_IsStillTestedForNull() {
    var module = Import(Getter.Replace("shelf.First = new Part(8, shelf); ", "", StringComparison.Ordinal));
    CompileAndRunAllStandards(module, """
      #include "snippet.hpp"
      #include <iostream>
      #include <stdexcept>
      int main() { try { snippet::run(); } catch (const std::runtime_error& error) { std::cout << error.what(); } }
      """, output => Assert.That(output, Is.EqualTo("null reference")));
  }

}
