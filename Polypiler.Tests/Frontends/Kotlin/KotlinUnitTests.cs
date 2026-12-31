using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>Unit</c> where a function or a lambda gives nothing (#4411): the expression body of a function
/// of the result <c>Unit</c>, declared or inferred, <c>return Unit</c>, the statement <c>Unit</c>, a
/// branch of an <c>if</c> of the result <c>Unit</c> and the last expression of a lambda of the result
/// <c>Unit</c>. The expected values are those kotlinc 2.4.21 gives. <c>Unit</c> as a value that is
/// kept - stored, compared, printed, put in a collection - is refused by name.
/// </summary>
[TestFixture]
public sealed class KotlinUnitTests {

  private const string Source = "interface Gl {\n  fun attach(program: Int, shader: Int)\n  fun count(): Int\n}\n\n"
    + "class Recording : Gl {\n  var attached = 0\n  override fun attach(program: Int, shader: Int) = Unit\n  override fun count(): Int = attached\n}\n\n"
    + "fun nothing(): Unit = Unit\n\n"
    + "fun early(a: Int, log: MutableList<Int>) {\n  if (a < 0) return Unit\n  log += a\n}\n\n"
    + "fun branch(a: Int, log: MutableList<Int>) = if (a > 0) log.add(a) else nothing()\n\n"
    + "fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n  val g: Gl = Recording()\n  g.attach(1, 2)\n"
    + "  early(a, log)\n  branch(a, log)\n  listOf(1, 2).forEach { if (it > a) log += it else Unit }\n"
    + "  return \"${g.count()} $log\"\n}\n";

  private const string Nine = "0 [9, 9]";
  private const string MinusOne = "0 [1, 2]";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCase(9, Nine)]
  [TestCase(-1, MinusOne)]
  public void TheUnitForms_GiveWhatKotlincGives(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Source), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  [Test]
  public void TheUnitForms_RunInCSharp() {
    var text = LegalizedCSharp.Emit(Import(Source), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [9]), Is.EqualTo(Nine), text);
      Assert.That(compiled.Method("f").Invoke(null, [-1]), Is.EqualTo(MinusOne), text);
    });
  }

  // The do-nothing override called through the interface: nothing happens and the count stays 0.
  private const string Overridden = "interface Gl {\n  fun attach(program: Int, shader: Int)\n  fun count(): Int\n}\n"
    + "class Recording : Gl {\n  var attached = 0\n  override fun attach(program: Int, shader: Int) = Unit\n  override fun count(): Int = attached\n}\n"
    + "fun f(): Int {\n  val g: Gl = Recording()\n  g.attach(1, 2)\n  g.attach(3, 4)\n  return g.count()\n}";

  [Test]
  public void AnOverrideOfUnit_DoesNothing()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Overridden), new PrototypeCall("f", [])), Is.EqualTo("0"));

  // An expression body of Unit without a declared result type infers it, as kotlinc does.
  [TestCase("fun f() = Unit\nfun g(a: Int): Int {\n  f()\n  return 0\n}", 5, "0")]
  [TestCase("fun f() = Unit\nfun g(a: Int): Int {\n  if (a > 0) f()\n  return a\n}", 9, "9")]
  [TestCase("fun f() = Unit\nfun g(a: Int): Int {\n  if (a > 0) f()\n  return a\n}", -1, "-1")]
  public void AnExpressionBodyOfUnit_InfersUnit(string source, int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("g", [a])), Is.EqualTo(expected));

  // return Unit leaves a function of the result Unit where it stands.
  private const string Early = "fun early(a: Int, log: MutableList<Int>) {\n  if (a < 0) return Unit\n  log += a\n}\n"
    + "fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n  early(a, log)\n  return \"$log\"\n}";

  [TestCase(-1, "[]")]
  [TestCase(9, "[9]")]
  public void ReturnUnit_LeavesTheFunction(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Early), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  // An if of the result Unit as an expression body: the branch runs, the other gives nothing.
  private const string Branch = "fun nothing(): Unit = Unit\n"
    + "fun branch(a: Int, log: MutableList<Int>) = if (a > 0) log.add(a) else nothing()\n"
    + "fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n  branch(a, log)\n  return \"$log\"\n}";

  [TestCase(9, "[9]")]
  [TestCase(-1, "[]")]
  public void BranchesOfAnIfOfTheResultUnit_Run(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Branch), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  // A when of the result Unit as a statement: its branches drop as the if's do.
  private const string WhenBranch = "fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n"
    + "  when (a) {\n    0 -> log.add(9)\n    else -> Unit\n  }\n  return \"$log\"\n}";

  [TestCase(0, "[9]")]
  [TestCase(-1, "[]")]
  public void BranchesOfAWhenOfTheResultUnit_Run(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(WhenBranch), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  // The statement Unit and the else of an inlined lambda of the result Unit drop.
  private const string Statement = "fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n  Unit\n"
    + "  listOf(1, 2).forEach { if (it > a) log += it else Unit }\n  return \"$log\"\n}";

  [TestCase(-1, "[1, 2]")]
  [TestCase(9, "[]")]
  public void TheStatementUnitAndTheLambdaBranch_Drop(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Statement), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  // Unit as a value that is kept is refused by name, not as an undeclared name.
  [TestCase("fun f(): Int {\n  val v: Unit = Unit\n  return 0\n}")]
  [TestCase("fun f(): String = \"$Unit\"")]
  [TestCase("fun f(): Boolean = Unit == Unit")]
  [TestCase("fun f() {\n  println(Unit)\n}")]
  [TestCase("fun f() {\n  println(kotlin.Unit)\n}")]
  [TestCase("fun f() {\n  val xs = listOf(Unit)\n}")]
  [TestCase("fun take(a: Unit) {}\nfun f() {\n  take(Unit)\n}")]
  public void UnitAsAValue_IsRefusedByName(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain("Unit as a value is outside the imported subset"));
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1630"), string.Join("\n", result.Diagnostics));
    });
  }

}
