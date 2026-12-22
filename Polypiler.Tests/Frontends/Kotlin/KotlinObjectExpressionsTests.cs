using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Object expressions in the Kotlin frontend (#2368): what a snippet computes in the interpreter, and
/// the uses outside the subset refused with the code of their family. The fixture
/// <c>ObjectExpressions.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinObjectExpressionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Shape = "interface Shape {\n  val name: String\n  fun area(): Int\n  fun describe(): String = \"$name ${area()}\"\n}\n";

  // An interface implemented where the value is made: members, a default, the values of the function it reads.
  [TestCase(Shape + "fun f(a: Int): Int { val s = object : Shape {\n  override val name = \"sq\"\n  override fun area(): Int = a * a\n}\n  return s.area() }", 3, "9")]
  [TestCase(Shape + "fun f(a: Int): String { val s: Shape = object : Shape {\n  override val name: String get() = \"r\"\n  override fun area(): Int = a + 1\n}\n  return s.describe() }", 3, "r 4")]
  [TestCase(Shape + "fun make(w: Int, h: Int): Shape = object : Shape {\n  override val name = \"rect\"\n  override fun area(): Int = w * h\n  override fun describe(): String = \"big \" + area()\n}\nfun f(a: Int): String = make(a, 2).describe()", 5, "big 10")]
  [TestCase(Shape + "fun f(a: Int): Int = listOf(1, 2, 3).sumOf { k -> object : Shape {\n  override val name = \"n\"\n  override fun area(): Int = k * a\n}.area() }", 2, "12")]
  [TestCase(Shape + "fun f(a: Int): Int { val b = a * 10\n  val s = object : Shape {\n  private var calls = 0\n  override val name = \"c\"\n  override fun area(): Int { calls += 1\n  return b + calls }\n}\n  s.area()\n  return s.area() }", 1, "12")]
  // A class derived from, with the base constructor's arguments, and a helper of the enclosing object.
  [TestCase("abstract class Counter(val start: Int) {\n  abstract fun step(): Int\n  fun next(): Int = start + step()\n}\nfun f(a: Int): Int = object : Counter(a) {\n  override fun step(): Int = 5\n}.next()", 1, "6")]
  [TestCase(Shape + "object Factory {\n  private fun twice(x: Int): Int = x * 2\n  fun make(a: Int): Shape = object : Shape {\n    override val name = \"t\"\n    override fun area(): Int = twice(a)\n  }\n}\nfun f(a: Int): Int = Factory.make(a).area()", 4, "8")]
  [TestCase("fun interface Op {\n  fun apply(x: Int): Int\n}\nfun run(op: Op, x: Int): Int = op.apply(x)\nfun f(a: Int): Int = run(object : Op {\n  override fun apply(x: Int): Int = x + a\n}, 10)", 5, "15")]
  // An object of a top-level property, with an init block, capturing a Char, made in a class from a function of the file.
  [TestCase(Shape + "class Box(val k: Int) {\n  val inner: Shape = object : Shape {\n    override val name = \"b\"\n    override fun area(): Int = 3\n  }\n}\nfun f(a: Int): Int = Box(a).inner.area() + a", 1, "4")]
  [TestCase(Shape + "fun f(a: Int): Int { val s = object : Shape {\n  private var calls = 0\n  init { calls = a }\n  override val name = \"i\"\n  override fun area(): Int = calls\n}\n  return s.area() }", 6, "6")]
  [TestCase(Shape + "fun f(a: Int): String { val c = 'x'\n  val s = object : Shape {\n  override val name = \"$c\"\n  override fun area(): Int = a\n}\n  return s.describe() }", 1, "x 1")]
  [TestCase(Shape + "fun twice(x: Int): Int = x * 2\nclass C {\n  fun make(a: Int): Shape = object : Shape {\n    override val name = \"c\"\n    override fun area(): Int = twice(a)\n  }\n}\nfun f(a: Int): Int = C().make(a).area()", 4, "8")]
  [TestCase(Shape + "fun f(a: Int): String { val s = object : Shape {\n  override val name: String get() = \"g$a\"\n  override fun area(): Int = 1\n}\n  return s.describe() }", 5, "g5 1")]
  [TestCase(Shape + "class f_object1(val k: Int)\nfun f(a: Int): Int = object : Shape {\n  override val name = \"n\"\n  override fun area(): Int = a + f_object1(1).k\n}.area()", 2, "3")]
  public void ObjectExpressions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f() { val x = object {\n  val a = 1\n} }", "PLY1640")]
  [TestCase(Shape + "fun f(a: Int): Int { var b = a\n  val s = object : Shape {\n  override val name = \"x\"\n  override fun area(): Int = b\n}\n  b = 2\n  return s.area() }", "PLY1640")]
  [TestCase(Shape + "class C(val k: Int) {\n  fun make(): Shape = object : Shape {\n    override val name = \"x\"\n    override fun area(): Int = k\n  }\n}", "PLY1640")]
  [TestCase("fun f() { val x = object : Runnable {\n  override fun run() { }\n} }", "PLY1640")]
  [TestCase(Shape + "fun f(): Shape = object : Shape {\n  override val name = \"x\"\n}", "PLY1640")]
  [TestCase(Shape + "val shared: Shape = object : Shape {\n  override val name = \"s\"\n  override fun area(): Int = 7\n}", "PLY1640")]
  [TestCase(Shape + "object Holder {\n  val kept: Shape = object : Shape {\n    override val name = \"h\"\n    override fun area(): Int = 2\n  }\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void AnObjectExpression_IsAClassOfTheModuleThatTakesWhatItReads() {
    var module = Import(Shape + "fun make(w: Int): Shape = object : Shape {\n  override val name = \"x\"\n  override fun area(): Int = w\n}");
    var type = module.Types.OfType<IrClassType>().Single(declared => declared.Name.Contains("object"));
    var constructor = module.Functions.Single(function => function.Name == type.Constructors.Single().Function);
    Assert.That(constructor.Parameters.Skip(1).Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I32 }));
  }

  // The object expression's class is one of the module's own, so the private members of the object
  // around it that it reads are the module's; an object without one keeps them private to itself.
  [TestCase("object Factory {\n  private fun twice(x: Int): Int = x * 2\n  private val base = 1\n  fun make(a: Int): Shape = object : Shape {\n    override val name = \"t\"\n    override fun area(): Int = twice(a) + base\n  }\n}", IrVisibility.Internal)]
  [TestCase("object Factory {\n  private fun twice(x: Int): Int = x * 2\n  private val base = 1\n  fun make(a: Int): Int = twice(a) + base\n}", IrVisibility.Private)]
  public void ThePrivateMembersAnObjectExpressionReads_AreTheModules(string declarations, IrVisibility expected) {
    var module = Import(Shape + declarations);
    var factory = module.Types.OfType<IrClassType>().Single(declared => declared.Name == "Factory");
    var hidden = module.Types.OfType<IrClassType>().Where(declared => declared.Name.Contains("object")).Select(declared => declared.Visibility);
    Assert.Multiple(() => {
      Assert.That(factory.Methods.Single(method => method.Name == "twice").Visibility, Is.EqualTo(expected));
      Assert.That(hidden, Is.All.EqualTo(IrVisibility.Internal));
    });
  }

}
