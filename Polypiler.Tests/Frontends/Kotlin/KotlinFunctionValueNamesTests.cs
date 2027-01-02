using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A function value where the library takes a lambda: the variables of the lambda made for it have names every target can write (#4971). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinFunctionValueNamesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _values = [
    ("filter", "fun keep(l: List<Int>, g: (Int) -> Boolean): List<Int> = l.filter(g)\nfun f(a: Int): String = \"${keep(listOf(1, 2, 3)) { it > a }}\"", [(1, "[2, 3]"), (2, "[3]")]),
    ("fold of two parameters", "fun add(l: List<Int>, g: (Int, Int) -> Int): Int = l.fold(7, g)\nfun f(a: Int): String = \"${add(listOf(1, 2, 3)) { x, y -> x * a - y }}\"", [(1, "1"), (2, "45")]),
    ("two in one function", "fun two(l: List<Int>, g: (Int) -> Boolean, h: (Int) -> Int): String = \"${l.filter(g).map(h)} ${l.map(h).filter(g)}\"\nfun f(a: Int): String = two(listOf(1, 2, 3), { it > a }, { it * 2 })", [(1, "[4, 6] [2, 4, 6]"), (2, "[6] [4, 6]")]),
    ("beside a variable argument", "fun keep(l: List<Int>, g: (Int) -> Boolean): String { val argument = 5; val argument_2 = 6; val r = l.filter(g); return \"$r $argument $argument_2\" }\nfun f(a: Int): String = keep(listOf(1, 2, 3)) { it > a }", [(1, "[2, 3] 5 6"), (2, "[3] 5 6")]),
    ("one inside another", "fun m(l: List<List<Int>>, g: (Int) -> Int, h: (List<Int>) -> Int): String = \"${l.map { it.map(g) }} ${l.map(h)}\"\nfun f(a: Int): String = m(listOf(listOf(1, 2), listOf(3)), { it + a }, { it.size })", [(1, "[[2, 3], [4]] [2, 1]"), (2, "[[3, 4], [5]] [2, 1]")]),
    ("sortedBy, any, associate", "fun m(l: List<Int>, g: (Int) -> Int, t: (Int) -> Boolean): String = \"${l.sortedBy(g)} ${l.any(t)} ${l.groupBy(g)} ${l.indexOfFirst(t)}\"\nfun f(a: Int): String = m(listOf(1, 2, 3), { -it % 2 }, { it == a })", [(1, "[1, 3, 2] true {-1=[1, 3], 0=[2]} 0"), (2, "[1, 3, 2] true {-1=[1, 3], 0=[2]} 1")]),
    ("let and also", "fun m(x: Int, g: (Int) -> Int): String = \"${x.let(g)} ${x.let(g) + x.let(g)}\"\nfun f(a: Int): String = m(a) { it * 3 }", [(1, "3 6"), (2, "6 12")]),
    ("an evaluated one", "fun mk(n: Int): (Int) -> Int = { it * n }\nfun f(a: Int): String = \"${listOf(1, 2).map(mk(a))} ${listOf(1, 2).map(mk(a + 1))}\"", [(1, "[1, 2] [2, 4]"), (2, "[2, 4] [3, 6]")]),
    ("chars", "fun m(s: String, g: (Char) -> Boolean): String = \"${s.filter(g)} ${s.count(g)}\"\nfun f(a: Int): String = m(\"banana\") { it == 'a' }", [(1, "aaa 3"), (2, "aaa 3")])
  ];

  private static IEnumerable<TestCaseData> Values() => KotlinOutcomes.Cases(_values);

  [TestCaseSource(nameof(Values))]
  public void AFunctionValue_StandsForTheLambda(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  /// <summary>Every local and parameter of a module is an identifier of each target.</summary>
  [TestCaseSource(nameof(Values))]
  public void TheVariables_AreIdentifiers(string source, int argument, string expected)
    => Assert.That(KotlinOutcomes.Import(source).Functions.SelectMany(function => function.Locals).Select(local => local.Name), Has.All.Match("^[A-Za-z_][A-Za-z_0-9]*$"));

}
