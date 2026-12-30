using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The syntax MediaDroyd uses that the parser read no further than (#2684): calls with type arguments
/// before a trailing lambda, strings nested in the templates of strings, labels on trailing lambdas,
/// <c>where</c> clauses, annotations on the parameter of a setter, jumps as operands, <c>as</c> at the
/// start of a line and local delegated properties. What a snippet computes in the interpreter, what
/// the parser reads, and what is refused. The fixture <c>SyntaxGaps.kt</c> holds the behavior
/// against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinSyntaxGapsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A string nested in a template, a template in it, to any depth; braces and quotes inside the nested
  // strings, a character literal of a brace, a raw string with a nested template.
  [TestCase("fun f(a: Int): String {\n  val n: Int? = if (a > 0) a else null\n  return \"<${n?.let { \"[$it]\" } ?: \"\"}>\"\n}", 3, "<[3]>")]
  [TestCase("fun f(a: Int): String {\n  val n: Int? = if (a > 0) a else null\n  return \"<${n?.let { \"[$it]\" } ?: \"\"}>\"\n}", 0, "<>")]
  [TestCase("fun f(a: Int): String = \"${\"a${\"b${a + 1}\"}\"}!\"", 3, "ab4!")]
  [TestCase("fun f(a: Int): String = \"${if (a > 0) \"}\" else \"{\"}\"", 1, "}")]
  [TestCase("fun f(a: Int): String = \"${if (a > 0) \"\\\"\" else \"'\"}\"", 1, "\"")]
  [TestCase("fun f(a: Int): String = \"x${'}'}${a}\"", 2, "x}2")]
  [TestCase("fun f(a: Int): String = \"x${'\\''}${a}\"", 2, "x'2")]
  [TestCase("fun f(a: Int): String = \"\"\"r${\"n$a\"}\"\"\"", 5, "rn5")]
  // Type arguments before a trailing lambda: one, nested generics, nullable, qualified; and before
  // parentheses with a lambda inside or after them.
  [TestCase("fun <T> make(g: () -> T): T = g()\nfun f(a: Int): Int = make<Int> { a + 1 }", 2, "3")]
  [TestCase("fun <T> make(g: () -> T): T = g()\nfun f(a: Int): Int = make<List<Int>> { listOf(a, a) }.size", 2, "2")]
  [TestCase("fun <T> make(g: () -> T): T = g()\nfun f(a: Int): Int = make<Int?> { if (a > 0) a else null } ?: -1", 0, "-1")]
  [TestCase("fun <T> make(g: () -> T): T = g()\nfun f(a: Int): Int = make<kotlin.Int> { a * 3 }", 2, "6")]
  [TestCase("fun <T> make(g: () -> T): T = g()\nfun f(a: Int): Int = make<Int>({ a - 1 })", 2, "1")]
  [TestCase("fun <T> twice(x: T, g: (T) -> T): T = g(g(x))\nfun f(a: Int): Int = twice<Int>(a) { it * 2 }", 3, "12")]
  // Labels on trailing lambdas, after arguments and without them, returned to; on loops.
  [TestCase("fun f(a: Int): Int {\n  var s = 0\n  listOf(1, 2, a).forEach each@{\n    if (it == 2) return@each\n    s += it\n  }\n  return s\n}", 5, "6")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).fold(0) acc@{ x, y -> if (y == 2) return@acc x\n  x + y }", 5, "6")]
  [TestCase("fun apply(g: () -> Int): Int = g()\nfun f(a: Int): Int = apply outer@{ if (a > 0) return@outer 10\n  -1 }", 1, "10")]
  [TestCase("fun f(a: Int): Int {\n  var t = 0\n  outer@ for (i in 0 until a) {\n    for (k in 0 until a) {\n      if (k > i) continue@outer\n      if (i == 3) break@outer\n      t += 1\n    }\n  }\n  return t\n}", 5, "6")]
  // where clauses of functions, on the line of the signature and on one of their own.
  [TestCase("fun <T> same(x: T): T where T : Comparable<T> = x\nfun f(a: Int): Int = same(a)", 4, "4")]
  [TestCase("fun <T> same(x: T): T\n    where T : Comparable<T>, T : Any {\n  return x\n}\nfun f(a: Int): Int = same(a) + 1", 4, "5")]
  // return, throw, break and continue as operands: of an elvis in an argument, in an index, before else.
  [TestCase("fun f(a: Int): Int {\n  val n: Int? = if (a > 0) a else null\n  return maxOf(n ?: return -1, 2)\n}", 3, "3")]
  [TestCase("fun f(a: Int): Int {\n  val n: Int? = if (a > 0) a else null\n  return maxOf(n ?: return -1, 2)\n}", 0, "-1")]
  [TestCase("fun f(a: Int): Int {\n  val n: Int? = if (a > 0) 1 else null\n  return intArrayOf(7, 8)[n ?: return 5]\n}", 0, "5")]
  [TestCase("fun f(a: Int): Int {\n  val n: Int? = if (a > 0) 1 else null\n  return intArrayOf(7, 8)[n ?: return 5]\n}", 1, "8")]
  [TestCase("fun f(a: Int): Int {\n  val x = if (a > 0) return 1 else 2\n  return x\n}", 0, "2")]
  [TestCase("fun f(a: Int): Int {\n  var s = 0\n  for (i in 0 until a) {\n    val k = if (i == 3) break else i\n    s += k\n  }\n  return s\n}", 9, "3")]
  [TestCase("fun f(a: Int): Int {\n  var s = 0\n  for (i in 0 until a) {\n    val k = if (i % 2 == 0) continue else i\n    s += k\n  }\n  return s\n}", 5, "4")]
  [TestCase("fun f(a: Int): Int {\n  val n: Int? = if (a > 0) a else null\n  return maxOf(n ?: throw IllegalStateException(\"none\"), 1)\n}", 3, "3")]
  // as at the start of a line continues the expression before it.
  [TestCase("open class B\nclass C(val v: Int) : B()\nfun f(a: Int): Int {\n  val b: B = C(a)\n  val c = b\n    as C\n  return c.v\n}", 6, "6")]
  // A comparison is no call: a < b alone, and a chain of two, which compare.
  [TestCase("fun f(a: Int): Boolean = a < 3", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = a < 3 && 3 > a", 4, "false")]
  public void Snippet_HasKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Syntax the parser now reads whose lowering stays outside the subset.
  [TestCase("class Box<T>(val v: T) where T : Any", "PLY1640")]
  [TestCase("object O {\n  var x: Int = 0\n    set(@Suppress(\"UNUSED_PARAMETER\") value) = Unit\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  val x by lazy { a }\n  return x\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  var x: Int by lazy { a }\n  return x\n}", "PLY1630")]
  // a < b > c is no call, and compares a truth value with a number, which kotlinc refuses as well.
  [TestCase("fun f(a: Int, b: Int, c: Int): Boolean = a < b > c", "PLY1601")]
  // An unterminated template nested in one, an unterminated nested string, a nested raw string.
  [TestCase("fun f() = \"${ \"a }\"", "PLY1600")]
  [TestCase("fun f() = \"${ \"${ \"x\" }\"", "PLY1600")]
  [TestCase("fun f() = \"\"\"${ \"\"\"a }\"\"\"", "PLY1600")]
  [TestCase("fun f() = \"${ 'a }\"", "PLY1600")]
  [TestCase("fun f() = \"${ \"\"\"abc }\"", "PLY1600")]
  [TestCase("fun f() = \"${ \"\n\" }\"", "PLY1600")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>The type arguments before a trailing lambda are those of the call, and the label of a trailing lambda is the lambda's.</summary>
  [Test]
  public void TypeArgumentsAndLabels_AreTheCallsAndTheLambdas() {
    var file = KotlinParser.Parse("fun f() {\n  g<Pair<String, Int>?> { it }\n  h(1) done@{ 2 }\n}");
    var statements = ((KFunction)file.Declarations[0]).Body!.Statements;
    var typed = (KCall)((KExpressionStatement)statements[0]).Expression;
    var labelled = (KCall)((KExpressionStatement)statements[1]).Expression;
    Assert.Multiple(() => {
      Assert.That(typed.TypeArguments.Select(type => (type.Name, type.Nullable)), Is.EqualTo(new[] { ("Pair", true) }));
      Assert.That(typed.TypeArguments[0].Arguments.Select(type => type.Name), Is.EqualTo(new[] { "String", "Int" }));
      Assert.That(typed.Trailing, Is.Not.Null);
      Assert.That(labelled.Arguments, Has.Count.EqualTo(1));
      Assert.That(labelled.Trailing!.Label, Is.EqualTo("done"));
    });
  }

  /// <summary>A where clause and the annotations of a setter's parameter are read.</summary>
  [TestCase("class Box<T>(val v: T) : Any() where T : Comparable<T>, T : Any {\n}")]
  [TestCase("interface I<T> where T : Any")]
  [TestCase("var x: Int = 0\n  set(@Suppress(\"A\") @B value) { field = value }")]
  [TestCase("fun <T> f(x: T) where T : Any {}")]
  [TestCase("fun <T> f(x: T): Int where T : Any")]
  public void Declarations_Parse(string source)
    => Assert.That(() => KotlinParser.Parse(source), Throws.Nothing);

  /// <summary>
  /// A class's where clause bounds its type parameters as a bound written in them does (#2728): the
  /// first bound of each parameter, none for a parameter it does not name, and a bound written in the
  /// parameter itself kept.
  /// </summary>
  [TestCase("class Box<T>(val v: T) where T : Any", "T:Any")]
  [TestCase("class Box<T, U>(val v: T, val u: U) where U : Number", "T:-,U:Number")]
  [TestCase("class Box<T : Comparable<T>>(val v: T) where T : Any", "T:Comparable")]
  [TestCase("class Box<T>(val v: T) where T : Number, T : Any", "T:Number")]
  [TestCase("interface I<T> where T : Any", "T:Any")]
  [TestCase("class Box<T>(val v: T)", "T:-")]
  public void AWhereClause_BoundsTheClassesTypeParameters(string source, string expected) {
    var type = (KClass)KotlinParser.Parse(source).Declarations[0];
    Assert.That(string.Join(",", type.TypeParameterDeclarations.Select(parameter => parameter.Name + ":" + (parameter.Bound?.Name ?? "-"))), Is.EqualTo(expected));
  }

  /// <summary>A bound in a where clause is refused where a bound is (#2728), also of the second parameter.</summary>
  [TestCase("class Box<T, U>(val v: T, val u: U) where U : Number")]
  [TestCase("class Box<T>(val v: T) where T : Comparable<T>, T : Any")]
  public void AWhereClausesBound_IsRefused(string source)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source + "\nfun f() = 1").Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY1640"));

  /// <summary>Where a word where names a variable it is no clause: nothing follows it as a constraint does.</summary>
  [Test]
  public void AWhereWithoutAConstraint_IsNoClause()
    => Assert.That(Run("fun f(a: Int): Int {\n  val where = a\n  return where + 1\n}", 2), Is.EqualTo("3"));

}
