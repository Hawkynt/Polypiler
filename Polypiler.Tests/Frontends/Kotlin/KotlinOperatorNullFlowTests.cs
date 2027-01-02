using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>Operators of a nullable variable: the extension of the nullable type, unless the flow of control casts the variable to a value, which the initializer of a declared type does not (#4853). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinOperatorNullFlowTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("flow: a val of a nullable type that holds a sum", "operator fun Int?.plus(o: Int): Int = -5\nfun f(a: Int): String { val n: Int? = a * 2; val m: Int? = if (a > 1) null else a; var k: Int? = m; val s = \"${n + 1} ${m + 1} ${k + 1}\"; k = a; return \"$s ${k + 1}\" }", [(1, "-5 -5 -5 2"), (2, "-5 -5 -5 3")]),
    ("flow: an operator that may give null", "class P(val n: Int)\noperator fun P?.plus(k: Int): P? = if (this == null || k > 5) null else P(n + k)\nfun f(a: Int): String { var p: P? = P(a); p += 1; val s = \"${p?.n}\"; p += 7; val t = \"${p?.n}\"; p += 1; return \"$s $t ${p == null}\" }", [(1, "2 null true")]),
    ("flow: a step of a nullable var", "class P(val n: Int)\noperator fun P?.inc(): P = if (this == null) P(0) else P(n + 1)\nfun f(a: Int): String { var p: P? = if (a > 1) null else P(a); p++; val s = p.n; ++p; return \"$s ${p.n}\" }", [(1, "2 3"), (2, "0 1")]),
    ("flow: in of a nullable container", "operator fun List<Int>?.contains(k: Int): Boolean = this == null\noperator fun String?.contains(k: Int): Boolean = this == null || length == k\nfun f(a: Int): String { val l: List<Int>? = if (a > 1) null else listOf(5); val t: String? = if (a > 1) null else \"abc\"; return \"${5 in l} ${3 in t} ${4 !in t}\" }", [(1, "false true true"), (2, "true true false")]),
    ("flow: what casts a nullable variable", "operator fun Int?.plus(o: Int): Int = -5\nfun f(a: Int): String { val x: Int? = if (a > 5) null else a; var r: Int? = null; r = a; var s = \"${r + 1} ${x + 1}\"; if (x != null) { val y: Int? = x; val w = x; s += \" ${y + 1} ${w + 1} ${x + 1}\" }; r = x; return s + \" ${r + 1}\" }", [(1, "2 -5 -5 2 2 -5"), (7, "8 -5 -5")]),
    ("flow: a compound assignment casts", "operator fun Int?.plus(o: Int): Int = -5\nfun f(a: Int): String { var r: Int? = null; r += a; r += 2; var q: Int? = a; return \"$r ${r + 1} ${q + 1}\" }", [(1, "-3 -2 -5")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheReceiver_IsCastWhereKotlincCastsIt(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

}
