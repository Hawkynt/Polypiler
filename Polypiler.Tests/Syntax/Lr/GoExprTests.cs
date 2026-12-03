using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>
/// The LR spike's second comparison (#1676): Go's expressions parsed by the generated LR parser
/// (<c>goexpr.y</c>), the generated committed PEG parser (<c>goexpr.pgram</c>) and a precedence-climbing
/// parser written by hand, over the same scanner and into the same nodes.
/// </summary>
[TestFixture]
public sealed class GoExprTests {

  private static string Trees(List<GoExprNode> lines) => string.Join("\n", lines);

  /// <summary>Scenario: the three parsers build the same tree of every construct.</summary>
  [TestCase("1 + 2 * 3", "(+ 1 (* 2 3))")]
  [TestCase("a || b && c == d + e * f", "(|| a (&& b (== c (+ d (* e f)))))")]
  [TestCase("a - b - c", "(- (- a b) c)")]
  [TestCase("a << b & c &^ d % e", "(% (&^ (& (<< a b) c) d) e)")]
  [TestCase("-a * ^b + !c - *d | &e ^ <-f", "(^ (| (- (+ (* (- a) (^ b)) (! c)) (* d)) (& e)) (<- f))")]
  [TestCase("a != b < c <= d > e >= f", "(>= (> (<= (< (!= a b) c) d) e) f)")]
  [TestCase("x.y[i](1, 2,)(z).w", "(. (call (call (index (. x y) i) 1 2) z) w)")]
  [TestCase("f() + (a + b) / c", "(+ (call f) (/ (+ a b) c))")]
  [TestCase("a\nb", "a\nb")]
  public void TheThreeParsers_Agree(string text, string tree) {
    Assert.Multiple(() => {
      Assert.That(Trees(GoExprLrParser.Run(text)), Is.EqualTo(tree));
      Assert.That(Trees(GoExprPegParser.Run(text)), Is.EqualTo(tree));
      Assert.That(Trees(GoExprHandParser.Run(text)), Is.EqualTo(tree));
    });
  }

  /// <summary>Error path: each parser refuses what is no expression at the token where it stops.</summary>
  [TestCase("1 +\n", 2)]
  [TestCase("(1\n", 1)]
  [TestCase("f(1 2)\n", 1)]
  [TestCase("a.(b)\n", 1)]
  [TestCase("a[1\n", 1)]
  [TestCase("1 2\n", 1)]
  public void TheThreeParsers_Refuse(string text, int line) {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<SyntaxErrorException>(() => GoExprLrParser.Run(text))!.Error.Position.Line, Is.EqualTo(line));
      Assert.That(() => GoExprPegParser.Run(text), Throws.InstanceOf<SyntaxErrorException>());
      Assert.That(() => GoExprHandParser.Run(text), Throws.InstanceOf<SyntaxErrorException>());
    });
  }

  /// <summary>A deterministic corpus of expressions: every operator, unary chains, calls, indexes, selectors and parentheses.</summary>
  internal static string Corpus(int lines, int seed) {
    var random = new Random(seed);
    string[] binary = ["||", "&&", "==", "!=", "<", "<=", ">", ">=", "+", "-", "|", "^", "*", "/", "%", "<<", ">>", "&", "&^"];
    string[] unary = ["-", "+", "!", "^", "*", "&", "<-"];
    var text = new StringBuilder();

    string Expression(int depth) {
      var pick = depth > 4 ? random.Next(2) : random.Next(9);
      return pick switch {
        0 => random.Next(1000).ToString(System.Globalization.CultureInfo.InvariantCulture),
        1 => "v" + random.Next(50).ToString(System.Globalization.CultureInfo.InvariantCulture),
        2 => unary[random.Next(unary.Length)] + " " + Expression(depth + 1),
        3 => "(" + Expression(depth + 1) + ")",
        4 => "f" + random.Next(9).ToString(System.Globalization.CultureInfo.InvariantCulture) + "(" + string.Join(", ", Enumerable.Range(0, random.Next(4)).Select(_ => Expression(depth + 1))) + ")",
        5 => "a[" + Expression(depth + 1) + "].b",
        _ => Expression(depth + 1) + " " + binary[random.Next(binary.Length)] + " " + Expression(depth + 1)
      };
    }

    for (var i = 0; i < lines; i++)
      text.Append(Expression(0)).Append('\n');

    return text.ToString();
  }

  /// <summary>Scenario: on a corpus of a thousand random expressions the three parsers build the same trees.</summary>
  [Test]
  public void OnACorpus_TheThreeParsersAgree() {
    var text = Corpus(1000, 1676);
    var lr = Trees(GoExprLrParser.Run(text));
    Assert.Multiple(() => {
      Assert.That(Trees(GoExprPegParser.Run(text)), Is.EqualTo(lr));
      Assert.That(Trees(GoExprHandParser.Run(text)), Is.EqualTo(lr));
    });
  }

  /// <summary>
  /// The measurement of ADR 1001: each parser on the same corpus, a cold round and warm rounds, the time
  /// and the bytes allocated per parser written to the test output. Asserts only that the trees agree.
  /// </summary>
  [Test]
  [Category("Performance")]
  public void TheParsers_AreMeasured() {
    var text = Corpus(40_000, 1676);
    var parsers = new (string Name, Func<string, List<GoExprNode>> Parse)[] {
      ("hand", GoExprHandParser.Run), ("lr", GoExprLrParser.Run), ("peg", GoExprPegParser.Run)
    };
    var trees = new HashSet<string>(StringComparer.Ordinal);
    var times = parsers.ToDictionary(parser => parser.Name, _ => new List<double>());
    for (var round = 0; round < 12; round++) {
      foreach (var (name, parse) in parsers) {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        var result = parse(text);
        clock.Stop();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (round == 0)
          trees.Add(Trees(result));

        times[name].Add(clock.Elapsed.TotalMilliseconds);
        TestContext.Out.WriteLine($"round {round} {name}: {clock.Elapsed.TotalMilliseconds:F1} ms, {allocated / 1048576.0:F1} MiB");
      }
    }

    foreach (var (name, list) in times) {
      var warm = list.Skip(1).Order().ToList();
      TestContext.Out.WriteLine($"{name}: cold {list[0]:F1} ms, warm min {warm[0]:F1} ms, median {warm[warm.Count / 2]:F1} ms");
    }

    Assert.That(trees, Has.Count.EqualTo(1), "the three parsers built different trees");
  }

}
