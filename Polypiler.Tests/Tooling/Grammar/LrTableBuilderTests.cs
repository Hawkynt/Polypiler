using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Syntax.Generator;
using Polypiler.Core.Syntax.Generator.Lr;

namespace Polypiler.Tests.Tooling.Grammar;

/// <summary>
/// The LR table builder (#1676) on the classic grammars: the state counts and conflicts of LALR(1),
/// Pager's minimal LR(1) and canonical LR(1) against GNU Bison 3.8.2's, captured with
/// <c>bison -Dlr.type=lalr|ielr|canonical-lr -v</c> (IELR(1) and Pager's method give the same automaton
/// on these grammars), and Bison's rules of precedence and associativity.
/// </summary>
[TestFixture]
public sealed class LrTableBuilderTests {

  /// <summary>The LR(1) grammar that is not LALR(1) (Aho, Sethi and Ullman, example 4.44).</summary>
  private const string NotLalr = "%%\nS: 'a' A 'd' | 'b' B 'd' | 'a' B 'e' | 'b' A 'e' ;\nA: 'c' ;\nB: 'c' ;\n";

  /// <summary>The grammar of the dragon book's example 4.42, whose canonical LR(1) automaton has three states more than its LALR(1) one.</summary>
  private const string Cc = "%%\nS: C C ;\nC: 'c' C | 'd' ;\n";

  /// <summary>The expression grammar of the dragon book (4.1), left-recursive, without precedence.</summary>
  private const string Etf = "%%\nE: E '+' T | T ;\nT: T '*' F | F ;\nF: '(' E ')' | 'i' ;\n";

  private static LrAutomaton Build(string text, string? type = null)
    => LrTableBuilder.Build(LrGrammarReader.Read((type is null ? "" : $"%define lr.type {type}\n") + text));

  /// <summary>The state that reduces by a production on some terminal: where its item is complete.</summary>
  private static int Reducing(LrAutomaton automaton, int production)
    => Enumerable.Range(0, automaton.StateCount).Single(state => automaton.Actions[state].Values.Any(actions => actions.Contains(new LrAction(false, production))));

  /// <summary>The number of a terminal.</summary>
  private static int Terminal(LrAutomaton automaton, string name) => automaton.Grammar.Symbols.Single(symbol => symbol.Name == name).Index;

  /// <summary>Equivalence: each kind of table has the number of states Bison's has.</summary>
  [TestCase(Cc, "lalr", 8)]
  [TestCase(Cc, "pager", 8)]
  [TestCase(Cc, "canonical-lr", 11)]
  [TestCase(Etf, "lalr", 13)]
  [TestCase(Etf, "pager", 13)]
  [TestCase(Etf, "canonical-lr", 23)]
  [TestCase(NotLalr, "pager", 15)]
  [TestCase(NotLalr, "canonical-lr", 15)]
  public void TheStates_AreBisons(string grammar, string type, int states) {
    var automaton = Build(grammar, type);
    Assert.That((automaton.StateCount, automaton.Conflicts.Count), Is.EqualTo((states, 0)));
  }

  /// <summary>Scenario: LALR's merge makes a reduce/reduce conflict out of the grammar that is LR(1); Pager's splitting keeps the states apart.</summary>
  [Test]
  public void LalrMerging_ConflictsWherePagerSplits() {
    var error = Assert.Throws<GrammarException>(() => Build(NotLalr, "lalr"))!;
    Assert.That(error.Message, Does.StartWith("0 shift/reduce, 2 reduce/reduce conflicts, expected 0 and 0"));
    var lalr = Build("%expect-rr 2\n" + NotLalr, "lalr");
    Assert.Multiple(() => {
      Assert.That((lalr.StateCount, lalr.ReduceReduce, lalr.ShiftReduce), Is.EqualTo((14, 2, 0)));
      Assert.That(lalr.Conflicts.Select(conflict => conflict.Actions.Count), Is.All.EqualTo(2));
      Assert.That(Build(NotLalr).Conflicts, Is.Empty);
    });
  }

  /// <summary>Error path: a conflict precedence leaves open refuses the grammar and names each conflict with its productions.</summary>
  [Test]
  public void AnUnresolvedConflict_IsRefused() {
    var error = Assert.Throws<GrammarException>(() => Build("%token N\n%%\ne: e '+' e | N ;\n"))!;
    Assert.That(error.Message, Is.EqualTo("1 shift/reduce, 0 reduce/reduce conflicts, expected 0 and 0: declare precedence, %expect them, or use %glr-parser\n"
      + "  state 5 on '+': shift to 4; reduce by e: e '+' e (line 3)"));
  }

  /// <summary>An expected conflict is taken by Bison's default, the shift; with GLR both actions stay.</summary>
  [Test]
  public void AnExpectedConflict_ShiftsAndGlrKeepsBoth() {
    var expected = Build("%expect 1\n%token N\n%%\ne: e '+' e | N ;\n");
    var glr = Build("%glr-parser\n%token N\n%%\ne: e '+' e | N ;\n");
    Assert.Multiple(() => {
      Assert.That(expected.Actions[5][Terminal(expected, "'+'")], Is.EqualTo(new[] { new LrAction(true, 4) }));
      Assert.That(glr.Conflicts.Single().Actions, Is.EqualTo(new[] { new LrAction(true, 4), new LrAction(false, 1) }));
      Assert.That(glr.Conflicts.Single().IsShiftReduce, Is.True);
      Assert.That(new LrAction(false, 1).ToString(), Is.EqualTo("reduce 1"));
      Assert.That(new LrAction(true, 3).ToString(), Is.EqualTo("shift 3"));
    });
  }

  /// <summary>Equivalence: the precedence of the rule against the token's decides, and on one level its associativity.</summary>
  [TestCase("%left '+'", "reduce")]
  [TestCase("%right '+'", "shift")]
  [TestCase("%nonassoc '+'", "error")]
  [TestCase("%precedence '+'", "conflict")]
  [TestCase("%left '+'\n%left '*'", "reduce")]
  public void Associativity_DecidesOnOneLevel(string declarations, string decision) {
    var text = "%glr-parser\n%token N\n" + declarations + "\n%%\ne: e '+' e | N ;\n";
    var automaton = Build(text);
    var state = Reducing(automaton, 1);
    var actions = automaton.Actions[state].TryGetValue(Terminal(automaton, "'+'"), out var row) ? row : null;
    var found = actions switch {
      null => "error",
      [{ IsShift: true }] => "shift",
      [{ IsShift: false }] => "reduce",
      _ => "conflict"
    };
    Assert.That(found, Is.EqualTo(decision));
    Assert.That(automaton.DefaultReductions[state], Is.EqualTo(decision == "reduce" ? 1 : -1), "only a state that does nothing but reduce reduces by default");
  }

  /// <summary>Equivalence: a higher level wins either way; a rule takes its %prec, or else its last terminal.</summary>
  [TestCase("%left '+'\n%left '*'", "e: e '+' e | e '*' e | N ;", 1, "'*'", "shift")]
  [TestCase("%left '*'\n%left '+'", "e: e '+' e | e '*' e | N ;", 1, "'*'", "reduce")]
  [TestCase("%left '+'\n%left '*'\n%left NEG", "e: e '+' e | '-' e %prec NEG | N ;", 2, "'+'", "reduce")]
  [TestCase("%left '+'\n%left '*'", "e: e '+' e | '-' e | N ;", 2, "'+'", "conflict")]
  public void Levels_Decide(string declarations, string rules, int production, string token, string decision) {
    var automaton = Build("%glr-parser\n%token N NEG '-'\n" + declarations + "\n%%\n" + rules + "\n");
    var terminal = automaton.Grammar.Symbols.Single(symbol => symbol.Name == token).Index;
    var reductions = automaton.Actions.Where(row => row.TryGetValue(terminal, out var actions) && actions.Contains(new LrAction(false, production))).ToList();
    var decided = reductions.Count == 0 ? "shift" : reductions.Any(row => row[terminal].Count > 1) ? "conflict" : "reduce";
    Assert.That(decided, Is.EqualTo(decision));
  }

  /// <summary>A state whose only action is one reduction reduces without a token; the final state accepts.</summary>
  [Test]
  public void ConsistentStates_HaveADefaultReduction() {
    var automaton = Build(Cc);
    var accepting = automaton.DefaultReductions.Count(production => production == 0);
    var reducing = automaton.DefaultReductions.Count(production => production > 0);
    Assert.That((accepting, reducing), Is.EqualTo((1, 3)));
  }

  /// <summary>Error path: a nonterminal that derives no string of tokens, or that the start symbol never reaches, is refused.</summary>
  [TestCase("%%\ns: 'x' | a ;\na: a 'y' ;\n", "line 3: the nonterminal a derives no string of tokens")]
  [TestCase("%%\ns: 'x' ;\nb: 'y' ;\n", "line 3: the nonterminal b cannot be reached from the start symbol s")]
  public void AUselessNonterminal_IsRefused(string text, string message)
    => Assert.That(Assert.Throws<GrammarException>(() => Build(text))!.Message, Is.EqualTo(message));

  /// <summary>Boundary: a grammar of one empty production, and a nullable symbol inside a rule, build.</summary>
  [TestCase("%%\ns: %empty ;\n", 3)]
  [TestCase("%%\ns: a 'x' a ;\na: %empty | 'y' ;\n", 7)]
  public void EmptyProductions_Build(string text, int states) => Assert.That(Build(text).StateCount, Is.EqualTo(states));

  /// <summary>A described conflict names the state, the token and every action with its production and line.</summary>
  [Test]
  public void AConflict_IsDescribed() {
    var automaton = Build("%glr-parser\n%%\ns: a 'x' | b 'x' ;\na: 'y' ;\nb: 'y' ;\n");
    Assert.That(LrTableBuilder.Describe(automaton.Grammar, automaton.Conflicts.Single()), Is.EqualTo("  state 1 on 'x': reduce by a: 'y' (line 4); reduce by b: 'y' (line 5)"));
    Assert.That(automaton.Conflicts.Single().IsShiftReduce, Is.False);
  }

  /// <summary>
  /// Boundaries of the lookahead sets, 64 terminals to a word: an empty production reduces on the
  /// terminal after it at the first and the last bit of a word's halves and at the first bit of the next word.
  /// </summary>
  [TestCase(28)]
  [TestCase(29)]
  [TestCase(30)]
  [TestCase(60)]
  [TestCase(61)]
  [TestCase(62)]
  [TestCase(100)]
  public void Lookaheads_ReachEveryWord(int tokens) {
    var names = Enumerable.Range(0, tokens).Select(index => $"T{index}").ToList();
    var automaton = Build($"%token {string.Join(" ", names)}\n%%\ns: a {names[^1]} | {names[0]} ;\na: %empty ;\n");
    var terminal = Terminal(automaton, names[^1]);
    var action = automaton.Actions[0][terminal].Single();
    Assert.That((action.IsShift, automaton.Grammar.Productions[action.Target].Lhs.Name), Is.EqualTo((false, "a")), $"terminal {terminal}");
  }

}
