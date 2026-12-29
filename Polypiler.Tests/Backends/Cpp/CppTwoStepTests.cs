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
/// Classes whose constructors need an object that is owned and of its own class (#3281): C++ runs a constructor
/// before a <c>std::shared_ptr</c> owns the object and before it is one of the derived class.
/// </summary>
[TestFixture]
public sealed class CppTwoStepTests {

  /// <summary>Test design 1 and 2: an object handed on by its constructor and by the methods it calls, those that call each other included.</summary>
  private const string HandedOn = """
    /** @param {Tree} tree @param {int32} by @returns {int32} */
    function grown(tree, by) { tree.next = tree.next + by; return tree.next; }
    export class Leaf {
      /** @param {Tree} tree @param {int32} id */
      constructor(tree, id) { /** @type {Tree} */ this.tree = tree; /** @type {int32} */ this.id = id; }
    }
    export class Tree {
      /** @param {int32} next @param {string} name @param {int32[]} made */
      constructor(next, name, made) {
        /** @type {int32} */ this.next = next;
        /** @type {string} */ this.name = name;
        /** @type {int32[]} */ this.sizes = made;
        /** @type {int32} */ this.first = grown(this, 2);
        /** @type {Leaf} */ this.leaf = this.grow(1);
      }
      /** @param {int32} depth @returns {Leaf} */
      grow(depth) { return depth > 0 ? this.again(depth) : new Leaf(this, this.next); }
      /** @param {int32} depth @returns {Leaf} */
      again(depth) { this.next = this.next + 1; return this.grow(depth - 1); }
    }
    /** @returns {int32} */
    export function run() {
      const tree = new Tree(4, "oak", [7, 8]);
      return tree.leaf.tree.next * 1000 + tree.leaf.id * 100 + tree.first * 10 + tree.name.length + tree.sizes.length;
    }
    """;

  /// <summary>Test design 3 and 8: the derived class hands its object on, the base class takes an argument, and the source has members of the names C++ needs.</summary>
  private const string Derived = """
    /** @param {Item} item @returns {int32} */
    function look(item) { return item.size; }
    export class Item {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; /** @type {int32} */ this.make = 1; }
      /** @param {int32} by @returns {int32} */
      construct(by) { return this.size + by; }
    }
    export class Big extends Item {
      /** @param {int32} made */
      constructor(made) { super(made + 1); /** @type {int32} */ this.seen = look(this); }
    }
    /** @returns {int32} */
    export function run() { const big = new Big(6); return big.seen * 100 + big.construct(3) * 10 + big.make + new Item(2).size; }
    """;

  /// <summary>Test design 4: a constructor calls a method the derived class overrides.</summary>
  private const string Overridden = """
    export class Shape {
      constructor() { /** @type {int32} */ this.area = 0; this.setup(); }
      /** @returns {void} */
      setup() { this.area = this.area + 1; }
    }
    export class Square extends Shape {
      constructor() { super(); }
      /** @returns {void} */
      setup() { super.setup(); this.area = this.area + 8; }
    }
    /** @returns {int32} */
    export function run() { return new Square().area * 10 + new Shape().area; }
    """;

  /// <summary>Test design 6: an object literal among the objects of a class made in two steps runs no constructor.</summary>
  private const string Skipping = """
    let made = 0;
    /** @param {Part} part @returns {int32} */
    function look(part) { made = made + 1; return part.size; }
    export class Part {
      constructor() { /** @type {int32} */ this.size = 7; /** @type {int32} */ this.seen = look(this); }
    }
    export class Holder {
      constructor() { /** @type {Part[]} */ this.parts = [new Part(), { size: 2, seen: 3 }]; }
    }
    /** @returns {int32} */
    export function run() {
      let total = made;
      for (const part of new Holder().parts)
        total = total * 100 + part.size * 10 + part.seen;
      return total * 10 + made;
    }
    """;

  /// <summary>Test design 2: a closure of the constructor hands the object on, and a base method the derived constructor calls.</summary>
  private const string Closure = """
    /** @param {Counter} counter @returns {int32} */
    function step(counter) { counter.at = counter.at + 1; return counter.at; }
    export class Counter {
      constructor() {
        /** @type {int32} */ this.at = 3;
        const next = () => step(this);
        /** @type {int32} */ this.first = next() + next();
      }
    }
    /** @returns {int32} */
    export function run() { return new Counter().first; }
    """;

  /// <summary>Test design 5 and 7: a constructor that calls another one of its class, over an abstract root.</summary>
  private const string Chained = """
    public abstract class Root {
      public int Seen;
      protected Root(int seen) { Seen = Snippet.At(this, seen); }
    }
    public sealed class Node : Root {
      public int Size;
      public Node(int size) : base(size + 1) { Size = size; }
      public Node() : this(5) { Size = Size * 2; }
    }
    public static class Snippet {
      public static int At(Root root, int seen) { root.Seen = seen; return root.Seen * 2; }
      public static int Run() { var node = new Node(); return node.Seen * 100 + node.Size; }
    }
    """;

  /// <summary>Test design 1: the parameters of a constructor by the way the factory hands them on - an object, a truth value, a number of floating point and a text the constructor gives another value.</summary>
  private const string Parameters = """
    /** @param {Link} link @returns {int32} */
    function look(link) { return link.size; }
    export class Seed {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; }
    }
    export class Link {
      /** @param {Seed} seed @param {boolean} doubled @param {number} part @param {string} name */
      constructor(seed, doubled, part, name) {
        name = name + "!";
        /** @type {int32} */ this.size = doubled ? seed.size * 2 : seed.size;
        /** @type {number} */ this.part = part;
        /** @type {string} */ this.name = name;
        /** @type {int32} */ this.seen = look(this);
      }
    }
    /** @returns {int32} */
    export function run() {
      const link = new Link(new Seed(4), true, 0.5, "ab");
      return link.seen * 100 + link.name.length * 10 + (link.part === 0.5 ? 1 : 0);
    }
    """;

  /// <summary>Test design 2: the object is handed on by the method of an interface and by one of the base class the constructor calls.</summary>
  private const string Called = """
    public interface IGrown { int Grow(int by); }
    public class Plant : IGrown {
      public int Size;
      public int First;
      public Plant(int size) { Size = size; First = ((IGrown)this).Grow(1); }
      public int Grow(int by) { Size += by; return Snippet.Look(this); }
      public virtual int Twice() { return Snippet.Look(this) * 2; }
    }
    public class Bush : Plant {
      public int Second;
      public Bush() : base(3) { Second = base.Twice(); }
    }
    public static class Snippet {
      public static int Look(Plant plant) { return plant.Size; }
      public static int Run() { var bush = new Bush(); return bush.First * 10 + bush.Second; }
    }
    """;

  /// <summary>The arguments of the base constructor run left to right (#3262) in a class made in two steps, too.</summary>
  private const string Ordered = """
    let at = 0;
    /** @returns {int32} */
    function next() { at = at + 1; return at; }
    /** @param {Pair} pair @returns {int32} */
    function look(pair) { return pair.first * 10 + pair.second; }
    export class Pair {
      /** @param {int32} first @param {int32} second */
      constructor(first, second) { /** @type {int32} */ this.first = first; /** @type {int32} */ this.second = second; }
    }
    export class Seen extends Pair {
      constructor() { super(next(), next()); /** @type {int32} */ this.seen = look(this); }
    }
    /** @returns {int32} */
    export function run() { return new Seen().seen; }
    """;

  /// <summary>Test design 9: a constructor that reads and writes fields and calls its own methods, in one class of a derived one.</summary>
  private const string Plain = """
    export class Shape {
      /** @param {int32} side */
      constructor(side) { /** @type {int32} */ this.side = side; /** @type {int32} */ this.area = 0; this.measure(2); }
      /** @param {int32} depth @returns {void} */
      measure(depth) { this.area = this.area + this.side; if (depth > 0) this.measure(depth - 1); }
      /** @returns {Shape} */
      self() { return this; }
    }
    export class Square extends Shape {
      constructor() { super(3); this.area = this.area + 1; }
    }
    /** @returns {int32} */
    export function run() { return new Square().self().area; }
    """;

  private static IrModule Import(string source) {
    if (source.StartsWith("public", StringComparison.Ordinal))
      return ImportCSharp(source);

    var result = JavaScriptFrontend.Import("snippet.js", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Header(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;

  /// <summary>The program gives what the interpreter gives and the source says, in every standard.</summary>
  [TestCase(HandedOn, 7765, true)]
  [TestCase(Derived, 803, true)]
  [TestCase(Overridden, 91, true)]
  [TestCase(Skipping, 77231, true)]
  [TestCase(Closure, 9, true)]
  [TestCase(Chained, 1210, true)]
  [TestCase(Parameters, 831, true)]
  [TestCase(Called, 48, true)]
  [TestCase(Ordered, 12, true)]
  [TestCase(Plain, 10, false)]
  [Category("Slow")]
  public void Construction_RunsAsTheSourceDoes(string source, int expected, bool inTwoSteps) {
    var module = Import(source);
    var function = module.Functions.Single(candidate => candidate.IsPublic && candidate.Parameters.Count == 0 && candidate.Name.EndsWith("run", StringComparison.OrdinalIgnoreCase)).Name;
    Assert.That(Convert.ToInt32(Eval(module, function), CultureInfo.InvariantCulture), Is.EqualTo(expected));
    var header = Header(module);
    Assert.That(header.Contains("ply_unmade", StringComparison.Ordinal), Is.EqualTo(inTwoSteps), header);
    CompileAndRunAllStandards(module, """
      #include "snippet.hpp"
      #include <iostream>
      int main() { std::cout << snippet::run(); }
      """, output => Assert.That(output, Is.EqualTo(expected.ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 7 and 8: the members of the header.</summary>
  [Test]
  public void Header_NamesTheFactories() {
    var chained = Header(Import(Chained));
    Assert.That(chained, Does.Contain("static std::shared_ptr<Node> make(std::int32_t size);").And.Contain("static std::shared_ptr<Node> make();"));
    Assert.That(chained, Does.Not.Contain("std::shared_ptr<Root> make"));
    var derived = Header(Import(Derived));
    Assert.That(derived, Does.Contain("static std::shared_ptr<Item> make_").And.Contain("  void construct_"));
  }

  /// <summary>Test design 2: the statements of a value count as the constructor's own; that the backend refuses such a value (#3241) is all it says.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void ABlockValueOfAConstructor_IsLookedInto(bool inItsBody) {
    var (type, size) = (new IrClassType("Part"), new IrField("size", IrType.I32, false));
    type.Define([size]);
    var constructor = new IrConstructor("Part.ctor");
    type.DefineMembers([constructor], [], [], []);
    var (self, part) = (L("this", IrType.Object(type)), L("part", IrType.Object(type)));
    var look = new IrCall("look", IrType.I32, [R(self)]);
    var value = inItsBody ? new IrBlockValue(Block(new IrExprStmt(look)), I(1)) : new IrBlockValue(Block(new IrFieldStore(R(self), size, I(2))), look);
    var module = new IrModule("Snippet", [
      Function("look", IrType.I32, [part], new IrReturn(new IrFieldLoad(R(part), size))),
      Function("Part.ctor", false, IrType.Void, [self], new IrFieldStore(R(self), size, value))
    ]) { Types = [type] };
    Assert.That(CppEmitter.Check(module).Select(problem => problem.Message), Has.All.Contain(nameof(IrBlockValue)).And.Not.Empty);
  }

}
