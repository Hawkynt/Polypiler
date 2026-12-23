using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The probe corpus of the JavaScript grammar: the shapes the fixtures hold too thin - every literal
/// form, the regex-versus-divide decision, the automatic semicolon insertion, the arrow and
/// destructuring corners, the ES2022 class members, the script-versus-module rule and the message of
/// every syntax error - against the outcome recorded from the parser as it stands. The trees of the
/// fixtures (<see cref="JsGrammarTests"/>) pin the rest.
/// </summary>
[TestFixture]
public sealed class JsProbeTests {

  private static readonly string Golden = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "javascript", "golden", "probes.golden");

  /// <summary>A probe: the source and the outcome the parser gives it, as the golden holds them.</summary>
  /// <param name="Source">The source.</param>
  /// <param name="Outcome">The tree on text form, or the refusal.</param>
  public sealed record Probe(string Source, string Outcome) {

    /// <summary>The first line of the source, so the test names the probe without printing its whole text.</summary>
    public override string ToString() {
      var end = this.Source.IndexOf('\n');
      var first = end < 0 ? this.Source : this.Source[..end];
      return first.Length > 60 ? first[..60] + "…" : first;
    }

  }

  /// <summary>The corpus of the probes: one entry per decision the parser takes.</summary>
  private static readonly string[] Sources = [
    // literals: the forms the tokenizer must tell apart
    """var a = "str\té";""",
    """var a = 'sq\'ote';""",
    """var a = `tpl ${x} tail`;""",
    """var a = `outer ${`inner ${y}`}`;""",
    """tag`x${a}`;""",
    """var a = 0xDE_beef;""",
    """var a = 0b1010_0101;""",
    """var a = 0o17;""",
    """var a = 0777;""",
    """var a = 1_0.0_1e1_0;""",
    """var a = .5; var b = 1.;""",
    """var a = 10n; var b = 0x1Fn;""",
    """var big = 123456789012345678901234567890;""",
    // regex against divide: the decision the lexer takes from the preceding token
    """var r = /ab+c/gi;""",
    """var r = /[\/]x/;""",
    """var r = /re[/]/;""",
    """var q = a / b / c;""",
    """var q = (a + b) / 2;""",
    """var q = a++ / b;""",
    """var q = x[y] / 2;""",
    """var r = typeof /re/;""",
    """function f(){ return /re/; }""",
    """var r = (0, /re/.test("x"));""",
    """if (a) /re/.test(b);""",
    // identifiers: the escapes and the context-dependent names
    """var $x_1 = 1, é = 2;""",
    """var \u0069d = 3;""",
    """var let = 1;""",
    """var undefined = 1;""",
    // automatic semicolon insertion: where a newline ends a statement and where it does not
    """
    function f(){
    return
    1;
    }
    """,
    """
    a = b
    (c)();
    """,
    """
    a = b;
    (c)();
    """,
    """
    function g(){
    throw
    new Error();
    }
    """,
    """
    let x =
    ()=>1;
    """,
    """
    a++
    ++b;
    """,
    // statements: labels, loops, the sloppy-mode corners
    """outer: for(;;) { for(;;) { continue outer; } }""",
    """if (a) b; else ;""",
    """do x(); while (a)""",
    """for (var i = 0, j = 1; i < 10; ++i, --j) {}""",
    """for (var x in a) ;""",
    """for (var x = 1 in a) ;""",
    """for (var x = (1 in a); ;) ;""",
    """for (const v of list) ;""",
    """async function f(){ for await (const v of list) ; }""",
    """if (a) { function m(){} }""",
    // expressions: arrows, optional chains, destructuring, spread, exponent
    """var f = () => {}""",
    """var f = ({a, b}) => 1""",
    """var f = (a, b) => ({ c: a })""",
    """var f = a => a; var g = (a) => a;""",
    """var v = a?.b?.[c]?.(d);""",
    """a?.b = c;""",
    """var v = a ?? b;""",
    """var w = a ?? b || c;""",
    """var [a, , b = 2, ...rest] = arr;""",
    """var {p, q: [r], ...others} = obj;""",
    """var o = {...src, k: 1, m() {}, get n(){ return 1; }, set n(v) {}, __proto__: 1};""",
    """function p(a = 1, b = a, ...args) {}""",
    """var t = a ? b : c ? d : e;""",
    """var u = a ** b ** c;""",
    """var u = -a ** 2;""",
    """new new C(1)(2);""",
    """import("m").then(x => x);""",
    // classes: members, private names, static blocks
    """class A extends B { constructor(x){ super(x); } static s = 1; #p = 2; #m(){ return this.#p; } get y(){ return 0; } set y(v) {} [computed](){ return 3; } static { A.i = 0; } }""",
    """var k = class {};""",
    """class C { #x; access(){ return this.#x; } }""",
    """function f(){ return new.target; }""",
    """class C extends (mixin(B)) { }""",
    // script against module: what only one of the two goal symbols takes
    """export const x = 1;""",
    """import def, {a as b, c} from "m";""",
    """import * as ns from "m"; import "side";""",
    """export {q as default};""",
    """export default function n(){}""",
    """export default class {}""",
    """import.meta.url;""",
    """await f();""",
    """var await = 1;""",
    """export var a = 010;""",
    """with (o) x;""",
    // syntax errors: the message of every expectation
    """var a = "unterminated;""",
    """var a = `unterminated;""",
    """var a = /unterminated;""",
    """/* unterminated""",
    """let 1 = 2;""",
    """function f(1) {}""",
    """a = ;""",
    """if a ;""",
    """class {}""",
    """var = 2;""",
  ];

  /// <summary>The probes, read from the golden: the pairs of <c>@@@ source</c> and <c>@@@ outcome</c> sections.</summary>
  private static IEnumerable<Probe> Probes() {
    var lines = File.ReadAllLines(Golden);
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after, "@@@ source");
      var outcome = ReadSection(lines, after + 1, out after, "@@@ outcome");
      yield return new Probe(source, outcome);
      index = after;
    }
  }

  private static string ReadSection(string[] lines, int from, out int next, string marker) {
    Assert.That(lines[from - 1], Is.EqualTo(marker), $"section at line {from}");
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  /// <summary>Scenario: every probe parses, or refuses, as recorded.</summary>
  [TestCaseSource(nameof(Probes))]
  public void EveryProbe_ReadsAsRecorded(Probe probe)
    => Assert.That(JsGrammarTests.Outcome(probe.Source), Is.EqualTo(probe.Outcome));

  /// <summary>The corpus holds every probe and none of them is empty.</summary>
  [Test]
  public void TheCorpus_IsComplete()
    => Assert.That(Probes().ToList(), Has.Count.EqualTo(Sources.Length).And.All.Property("Outcome").Not.Empty);

  /// <summary>Records the probe golden from the parser as it stands - the recording step of #1679, never the gate.</summary>
  [Test, Explicit("records the probe golden")]
  public void Record() {
    var text = new StringBuilder();
    foreach (var raw in Sources.Select(s => s.ReplaceLineEndings("\n"))) {
      var source = raw.EndsWith('\n') ? raw : raw + "\n";
      text.Append("@@@ source\n").Append(source);
      text.Append("@@@ outcome\n").Append(JsGrammarTests.Outcome(source));
    }

    Directory.CreateDirectory(Path.GetDirectoryName(Golden)!);
    File.WriteAllText(Golden, text.ToString());
  }

}
