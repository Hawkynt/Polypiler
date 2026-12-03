using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>
/// The runtime of the generated LR parsers (#1676), on the classic grammars of the literature: operator
/// precedence and associativity, the dangling else, a lexer that reads a slash by the state, GLR where two
/// tokens of look-ahead decide, where <c>%dprec</c> decides and where nothing decides.
/// </summary>
[TestFixture]
public sealed class LrParserTests {

  /// <summary>Scenario: precedence and associativity give each operator its operands.</summary>
  [TestCase("1+2*3;", "(1+(2*3))")]
  [TestCase("1-2-3;", "((1-2)-3)")]
  [TestCase("2^3^2;", "(2^(3^2))")]
  [TestCase("-2^2;", "(-(2^2))")]
  [TestCase("-a*b;", "((-a)*b)")]
  [TestCase("1+2*3^2^2;", "(1+(2*(3^(2^2))))")]
  [TestCase("(1+2)*3;", "((1+2)*3)")]
  [TestCase("a<b+1;", "(a<(b+1))")]
  public void Precedence_GivesEachOperatorItsOperands(string text, string tree)
    => Assert.That(CalcParser.Run(text), Is.EqualTo(new[] { tree }));

  /// <summary>Boundary: no line, one line and several, with a named reference and a list built by the actions.</summary>
  [TestCase("", new string[0])]
  [TestCase("x;", new[] { "x" })]
  [TestCase("x; y = 2; 3;", new[] { "x", "y=2", "3" })]
  public void Lines_AreCollected(string text, string[] lines) => Assert.That(CalcParser.Run(text), Is.EqualTo(lines));

  /// <summary>Scenario: a production starts where its first symbol starts, an empty one where the symbol before it does.</summary>
  [Test]
  public void Locations_AreTheFirstSymbols() {
    var parser = new CalcParser("x; y = 2;");
    parser.ParseAll();
    Assert.That(parser.Starts, Is.EqualTo(new[] { 0, 0, 5, 7 }));
  }

  /// <summary>Scenario: GLR decides between two empty productions three tokens later; the locations survive the split.</summary>
  [TestCase("a x c", "o@-1xc@0", "o")]
  [TestCase("a x d", "r@-1xd@4", "r")]
  public void Glr_DecidesBetweenEmptyProductions(string text, string result, string log) {
    var (parsed, actions) = GlrParser.Run(GlrParser.Terminals.OPT, text);
    Assert.That((parsed, string.Join(",", actions)), Is.EqualTo((result, log)));
  }

  /// <summary>Error path: %nonassoc makes an operator against itself an error, which no default reduction hides.</summary>
  [Test]
  public void ANonAssociativeChain_IsASyntaxError() {
    var error = Assert.Throws<SyntaxErrorException>(() => CalcParser.Run("a < b < c;"))!.Error;
    Assert.That((error.Message, error.Position.Offset), Is.EqualTo(("syntax error, unexpected '<'", 6)));
  }

  /// <summary>Error path: a token no action takes is reported at itself, with the terminals that would have been taken.</summary>
  [Test]
  public void AnUnexpectedToken_NamesWhatWasExpected() {
    var error = Assert.Throws<SyntaxErrorException>(() => CalcParser.Run("1 + ;"))!.Error;
    Assert.That((error.Message, error.Position.Column), Is.EqualTo(("syntax error, unexpected ';', expecting \"number\" or NAME or '-' or '('", 5)));
  }

  /// <summary>Boundary: four expected terminals are listed, as Bison lists them; the end of the input has no position.</summary>
  [Test]
  public void AnEarlyEnd_ListsFourTerminals() {
    var error = Assert.Throws<SyntaxErrorException>(() => CalcParser.Run("1 +"))!.Error;
    Assert.That((error.Message, error.Position), Is.EqualTo(("syntax error, unexpected end of file, expecting \"number\" or NAME or '-' or '('", default(SourcePosition))));
  }

  /// <summary>Boundary: more than four expected terminals are not listed.</summary>
  [Test]
  public void ATermAfterATerm_ListsNothing() {
    var error = Assert.Throws<SyntaxErrorException>(() => CalcParser.Run("1 1;"))!.Error;
    Assert.That((error.Message, error.Position.Offset), Is.EqualTo(("syntax error, unexpected \"number\"", 2)));
  }

  /// <summary>Error path: a character the grammar does not know is the invalid token.</summary>
  [Test]
  public void AnUnknownCharacter_IsTheInvalidToken()
    => Assert.That(Assert.Throws<SyntaxErrorException>(() => CalcParser.Run("1 ? 2;"))!.Error.Message, Does.StartWith("syntax error, unexpected \"invalid token\""));

  /// <summary>The first state takes what may start a line, and the message there lists them.</summary>
  [Test]
  public void TheFirstState_ExpectsTheStartOfALine() {
    var parser = new CalcParser("");
    Assert.Multiple(() => {
      Assert.That(parser.ExpectedAtStart(), Is.EqualTo(new[] { CalcParser.Terminals.EndOfInput, CalcParser.Terminals.NUM, CalcParser.Terminals.NAME, CalcParser.Terminals.Char_2D, CalcParser.Terminals.Char_28 }));
      Assert.That(parser.MessageAtStart(CalcParser.Terminals.Char_29), Is.EqualTo("syntax error, unexpected ')'"));
    });
  }

  /// <summary>A reduction alone in its state runs before the lexer reads on: the assignment is counted before its value is read.</summary>
  [Test]
  public void AConsistentState_ReducesBeforeTheNextTokenIsRead() {
    var parser = new CalcParser("y = 2;");
    parser.ParseAll();
    Assert.That((parser.Assignments, string.Join(",", parser.AssignmentsAtLex)), Is.EqualTo((1, "0,0,1,1,1")));
  }

  /// <summary>Boundary: a hundred thousand parentheses grow the stack, with no recursion.</summary>
  [Test]
  public void DeepNesting_GrowsTheStack() {
    const int depth = 100_000;
    var text = new string('(', depth) + "1" + new string(')', depth) + ";";
    Assert.That(CalcParser.Run(text), Is.EqualTo(new[] { "1" }));
  }

  /// <summary>Boundary: an empty production reduced where the stack is full grows it (31 ifs fill 64 slots before <c>semi</c>).</summary>
  [TestCase(30)]
  [TestCase(31)]
  [TestCase(32)]
  public void AnEmptyReduction_GrowsTheStack(int depth) {
    var text = string.Concat(Enumerable.Repeat("if e ", depth)) + "x";
    Assert.That(ElseParser.Run(text), Is.EqualTo(string.Concat(Enumerable.Repeat("if(", depth)) + "x" + new string(')', depth)));
  }

  /// <summary>
  /// Scenario: Shifts (LAC) answers from the top state where it shifts or refuses the terminal, and
  /// otherwise after the reductions the terminal causes: after <c>1+2*3</c> a <c>;</c> is shifted once
  /// both operators are reduced, a <c>)</c> never.
  /// </summary>
  [Test]
  public void Shifts_SimulatesTheReductions() {
    var parser = new CalcParser("1+2*3;") { Probes = [] };
    parser.ParseAll();
    Assert.That(parser.Probes, Is.EqualTo(new[] { "False/False", "True/False", "False/False", "True/False", "False/False", "True/False", "False/False" }));
  }

  /// <summary>Scenario: the dangling else belongs to the nearest if.</summary>
  [TestCase("if e x", "if(x)")]
  [TestCase("if e x else x", "if(x,x)")]
  [TestCase("if e if e x else x", "if(if(x,x))")]
  [TestCase("if e if e x else x else x", "if(if(x,x),x)")]
  [TestCase("if e x ; else x", "if(x;,x)")]
  public void TheDanglingElse_BelongsToTheNearestIf(string text, string tree) => Assert.That(ElseParser.Run(text), Is.EqualTo(tree));

  /// <summary>Equivalence: the lexer reads a slash as the state wants it, a division after a term and a pattern before one.</summary>
  [TestCase("a / b / c", "((a div b) div c)")]
  [TestCase("/x/ + a", "(re/x/ plus a)")]
  [TestCase("a + /y/", "(a plus re/y/)")]
  [TestCase("(/x/) / 2", "(re/x/ div 2)")]
  public void TheSlash_IsReadAsTheStateWantsIt(string text, string tree) => Assert.That(SlashParser.Run(text), Is.EqualTo(tree));

  /// <summary>Scenario: an action parses embedded code with the same parser, whose stack the two share.</summary>
  [TestCase("\"a/b\" + 1", "(str((a div b)) plus 1)")]
  [TestCase("1 + \"/r/ + 2\" / 3", "(1 plus (str((re/r/ plus 2)) div 3))")]
  public void AnAction_ParsesEmbeddedCode(string text, string tree) => Assert.That(SlashParser.Run(text), Is.EqualTo(tree));

  /// <summary>Error path: an error inside the embedded code stops the whole parse, and the outer parse can start again.</summary>
  [Test]
  public void AnEmbeddedError_StopsTheParse()
    => Assert.That(Assert.Throws<SyntaxErrorException>(() => SlashParser.Run("1 + \"2 +\""))!.Error.Message, Does.StartWith("syntax error, unexpected end of file"));

  /// <summary>Scenario: GLR decides a reduce/reduce conflict by the second token of look-ahead; only the reduction that lives runs its action.</summary>
  [TestCase("a x c", "pxc", "p")]
  [TestCase("a x d", "qxd", "q")]
  public void Glr_DecidesByTheSecondToken(string text, string result, string log) {
    var (parsed, actions) = GlrParser.Run(GlrParser.Terminals.LOOK, text);
    Assert.That((parsed, string.Join(",", actions)), Is.EqualTo((result, log)));
  }

  /// <summary>
  /// Error path: where every stack dies, the error is the token's, worded for the first stack of the
  /// round: q's, since p's has the chain rule <c>pp: p</c> still to reduce.
  /// </summary>
  [Test]
  public void Glr_WhereEveryStackDies_IsASyntaxError() {
    var error = Assert.Throws<SyntaxErrorException>(() => GlrParser.Run(GlrParser.Terminals.LOOK, "a x x"))!.Error;
    Assert.That((error.Message, error.Position.Offset), Is.EqualTo(("syntax error, unexpected X, expecting D", 4)));
  }

  /// <summary>Scenario: %dprec keeps the declaration of <c>T (x);</c>; an expression that is no declaration stays one.</summary>
  [TestCase("T (v);", "decl(T v)", "decl")]
  [TestCase("T ((v));", "decl(T v)", "decl")]
  [TestCase("T (v) + w;", "expr(T(v)+w)", "expr")]
  [TestCase("v;", "expr(v)", "expr")]
  public void Glr_DynamicPrecedence_PicksTheDeclaration(string text, string result, string log) {
    var (parsed, actions) = GlrParser.Run(GlrParser.Terminals.CPP, text);
    Assert.That((parsed, string.Join(",", actions)), Is.EqualTo((result, log)));
  }

  /// <summary>Error path: two parses that nothing decides are an ambiguity, reported when their value is needed.</summary>
  [Test]
  public void Glr_AnUndecidedAmbiguity_IsAnError() {
    Assert.Multiple(() => {
      Assert.That(GlrParser.Run(GlrParser.Terminals.SUM, "1+2").Result, Is.EqualTo("(1+2)"));
      Assert.That(Assert.Throws<SyntaxErrorException>(() => GlrParser.Run(GlrParser.Terminals.SUM, "1+2+3"))!.Error.Message, Is.EqualTo("syntax is ambiguous"));
    });
  }

  /// <summary>The tables answer for every state: each has a row or a default reduction.</summary>
  [Test]
  public void EveryState_HasAnActionOrADefaultReduction() {
    var parser = new CalcParser("");
    var tables = parser.TheTables;
    Assert.That(Enumerable.Range(0, tables.StateCount).All(state => tables.DefaultReduction[state] >= 0
      || Enumerable.Range(0, tables.TerminalCount).Any(terminal => tables.Action(state, terminal) != 0)), Is.True);
    Assert.That(parser.LexedIn, Is.Empty);
  }

}
