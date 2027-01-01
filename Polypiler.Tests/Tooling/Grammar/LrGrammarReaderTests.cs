using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Syntax.Generator;
using Polypiler.Core.Syntax.Generator.Lr;

namespace Polypiler.Tests.Tooling.Grammar;

/// <summary>The reader of Bison's grammar format (#1676): the subset it takes and every refusal by name and line.</summary>
[TestFixture]
public sealed class LrGrammarReaderTests {

  /// <summary>Scenario: the declarations, the rules and the options of a grammar are read.</summary>
  [Test]
  public void AGrammar_IsRead() {
    var grammar = LrGrammarReader.Read("""
      /* a comment */ // and another
      %define api.parser.class {P}
      %define api.namespace "N.M"
      %define lr.type canonical-lr
      %code imports { using System.Text; }
      %token <T> NUM "number" <U> ID
      %token PLUS "+"
      %left "+" '-'
      %right <R> '^'
      %nonassoc '<'
      %precedence NEG
      %type <E> e <F> x
      %type <C> ';'
      %expect 0
      %expect-rr 0
      %glr-parser
      %start s
      %%
      s: e ';' | %empty ;
      e: e[lhs] "+" e { $$ = $lhs; }
       | e '-' e
       | '-' e %prec NEG %dprec 2
       | NUM { a(); } ID { b(); }
       | e '\n' e
       | e '\\' e
       | e '\'' e
      x
      : e '\t' e
      e: '(' e ')'
      %%
      """);
    Assert.Multiple(() => {
      Assert.That((grammar.ClassName, grammar.Namespace, grammar.Type, grammar.Glr), Is.EqualTo(("P", "N.M", LrType.Canonical, true)));
      Assert.That((grammar.ExpectedShiftReduce, grammar.ExpectedReduceReduce), Is.EqualTo(((int?)0, (int?)0)));
      Assert.That(grammar.Imports, Is.EqualTo(new[] { "using System.Text;" }));
      Assert.That(grammar.Start.Name, Is.EqualTo("s"));
      Assert.That(grammar.Symbols.Take(grammar.TerminalCount).Select(symbol => symbol.Name), Is.EqualTo(new[] {
        "$end", "NUM", "ID", "PLUS", "'-'", "'^'", "'<'", "NEG", "';'", "'\\n'", "'\\\\'", "'\\''", "'\\t'", "'('", "')'" }));
      Assert.That(grammar.Symbols[1].Alias, Is.EqualTo("number"));
      Assert.That(grammar.Symbols[3].Precedence, Is.EqualTo(1));
      Assert.That((grammar.Symbols[5].Type, grammar.Symbols[5].Associativity), Is.EqualTo(("R", LrAssociativity.Right)));
      Assert.That((grammar.Symbols[8].Type, grammar.Symbols[2].Type), Is.EqualTo(("C", "U")));
      Assert.That(grammar.Nonterminals.Select(symbol => symbol.Type), Is.EqualTo(new string?[] { null, null, "E", "F", null }));
      Assert.That(grammar.Nonterminals.Select(symbol => symbol.Name), Is.EqualTo(new[] { "$accept", "s", "e", "x", "$@1" }));
      Assert.That(grammar.Productions.Select(production => production.ToString()), Is.EqualTo(new[] {
        "$accept: s $end", "s: e ';'", "s: %empty", "e: e PLUS e", "e: e '-' e", "e: '-' e", "$@1: %empty", "e: NUM $@1 ID",
        "e: e '\\n' e", "e: e '\\\\' e", "e: e '\\'' e", "e: '(' e ')'", "x: e '\\t' e" }));
      var negative = grammar.Productions[5];
      Assert.That((negative.PrecedenceSymbol!.Name, negative.DynamicPrecedence), Is.EqualTo(("NEG", 2)));
      Assert.That(grammar.Productions[6].Before.Select(symbol => symbol.Name), Is.EqualTo(new[] { "NUM" }));
      Assert.That(grammar.Productions[3].Aliases, Is.EqualTo(new string?[] { "lhs", null, null }));
    });
  }

  /// <summary>Equivalence: the kinds of tables are named as Bison names two of them.</summary>
  [TestCase("lalr", LrType.Lalr)]
  [TestCase("pager", LrType.Pager)]
  [TestCase("canonical-lr", LrType.Canonical)]
  public void TheTableKind_IsRead(string name, LrType type)
    => Assert.That(LrGrammarReader.Read($"%define lr.type {name}\n%%\ns: 'x' ;\n").Type, Is.EqualTo(type));

  /// <summary>Boundary: without %start the first rule starts; the default kind is Pager's.</summary>
  [Test]
  public void TheDefaults_AreTheFirstRuleAndPager() {
    var grammar = LrGrammarReader.Read("%%\nfirst: 'x' ;\nsecond: first ;\n");
    Assert.That((grammar.Start.Name, grammar.Type, grammar.ClassName, grammar.Namespace), Is.EqualTo(("first", LrType.Pager, (string?)null, (string?)null)));
  }

  /// <summary>Error path: what the subset does not take, and what is no grammar, is refused with its line.</summary>
  [TestCase("/* open", "line 1: unterminated comment")]
  [TestCase("%{ int x; %}\n%%\ns: 'x';", "line 1: a prologue '%{ … %}' is not supported: write the code in the hand-written half")]
  [TestCase("% x", "line 1: a '%' that starts no directive")]
  [TestCase("%%\ns: 'ab' ;", "line 2: the character literal 'ab' is not one character")]
  [TestCase("%%\ns: 'a", "line 2: unterminated literal '…'")]
  [TestCase("%token X \"a\n", "line 1: unterminated literal \"…\"")]
  [TestCase("%token X \"a\\", "line 1: unterminated literal \"…\"")]
  [TestCase("%token <A\n", "line 1: unterminated type tag '<…>'")]
  [TestCase("%token <A", "line 1: unterminated type tag '<…>'")]
  [TestCase("%%\ns: 'x' /", "line 2: unexpected character '/'")]
  [TestCase("%%\ns: 'x' { @\"abc", "line 2: unterminated action '{ … }'")]
  [TestCase("%%\ns: 'x' { // c", "line 2: unterminated action '{ … }'")]
  [TestCase("%%\ns: 'x' { f(\"}\");", "line 2: unterminated action '{ … }'")]
  [TestCase("%%\ns: 'x'[1] ;", "line 2: a named reference '[name]' needs an identifier and its ']'")]
  [TestCase("%%\ns: 'x'[a ;", "line 2: a named reference '[name]' needs an identifier and its ']'")]
  [TestCase("%%\ns: 'x' # ;", "line 2: unexpected character '#'")]
  [TestCase("%token X\n", "line 2: the grammar has no '%%' and no rules")]
  [TestCase("x\n%%\ns: 'x';", "line 1: 'x' outside a declaration")]
  [TestCase("%start 'x'\n%%\ns: 'x';", "line 1: %start needs a nonterminal")]
  [TestCase("%start s\n%start s\n%%\ns: 'x';", "line 2: %start is given twice")]
  [TestCase("%expect x\n%%\ns: 'x';", "line 1: %expect needs a count")]
  [TestCase("%code requires { }\n%%\ns: 'x';", "line 1: only '%code imports { … }' is supported")]
  [TestCase("%code imports x\n%%\ns: 'x';", "line 1: only '%code imports { … }' is supported")]
  [TestCase("%union { int x; }\n%%\ns: 'x';", "line 1: the directive %union is not supported")]
  [TestCase("%define \"x\"\n%%\ns: 'x';", "line 1: %define needs a key")]
  [TestCase("%define api.pure full\n%%\ns: 'x';", "line 1: %define api.pure is not supported: one of api.namespace, api.parser.class, lr.type")]
  [TestCase("%define lr.type ;\n%%\ns: 'x';", "line 1: %define lr.type needs a value")]
  [TestCase("%define lr.type lalr\n%define lr.type lalr\n%%\ns: 'x';", "line 2: %define lr.type is given twice")]
  [TestCase("%define lr.type ielr\n%%\ns: 'x';", "line 1: lr.type 'ielr' is not lalr, pager or canonical-lr")]
  [TestCase("%token \"x\"\n%%\ns: 'x';", "line 1: %token declares names, not 'x'")]
  [TestCase("%token A \"x\" B \"x\"\n%%\ns: 'x';", "line 1: the alias \"x\" is given twice")]
  [TestCase("%token\n%%\ns: 'x';", "line 1: %token declares nothing")]
  [TestCase("%token <T>\n%%\ns: 'x';", "line 1: %token declares nothing")]
  [TestCase("%left \"x\"\n%%\ns: 'x';", "line 1: the alias \"x\" names no token")]
  [TestCase("%left :\n%%\ns: 'x';", "line 1: %left declares tokens, not ':'")]
  [TestCase("%left 'x'\n%right 'x'\n%%\ns: 'x';", "line 2: the precedence of 'x' is given twice")]
  [TestCase("%nonassoc\n%%\ns: 'x';", "line 1: %nonassoc declares nothing")]
  [TestCase("%type s\n%%\ns: 'x';", "line 1: %type needs a <type>")]
  [TestCase("%type <A> s\n%type <B> s\n%%\ns: 'x';", "line 2: the type of s is given twice")]
  [TestCase("%type <A> :\n%%\ns: 'x';", "line 1: %type names symbols, not ':'")]
  [TestCase("%type <A>\n%%\ns: 'x';", "line 1: %type names nothing")]
  [TestCase("%type <A> t\n%%\ns: 'x';", "line 1: %type names t, which has no rules and is no token")]
  [TestCase("%%\n", "line 2: the grammar has no rules")]
  [TestCase("%%\ns: 'x';\n%%\nint x;", "line 3: an epilogue after the second '%%' is not supported: write the code in the hand-written half")]
  [TestCase("%%\n'x': 'y';", "line 2: a rule must start with 'name:', not 'x'")]
  [TestCase("%token T\n%%\nT: 'y';", "line 3: the token T cannot have rules")]
  [TestCase("%%\ns: [a] 'x';", "line 2: the reference [a] names no symbol")]
  [TestCase("%%\ns: 'x'[a][b];", "line 2: the reference [b] names no symbol")]
  [TestCase("%%\ns: 'x' : ;", "line 2: ':' inside a rule")]
  [TestCase("%%\ns: 'x' %merge ;", "line 2: %merge inside a rule is not supported")]
  [TestCase("%%\ns: 'x' %prec ;", "line 2: %prec needs a token")]
  [TestCase("%%\ns: 'x' %dprec x ;", "line 2: %dprec needs a number")]
  [TestCase("%%\ns: \"x\" ;", "line 2: the alias \"x\" names no token")]
  [TestCase("%%\ns: 'x' { a(); }[n] ;", "line 2: the final action cannot be named [n]")]
  [TestCase("%%\ns: %empty 'x' ;", "line 2: %empty in a rule of s that is not empty")]
  [TestCase("%%\ns: 'x' %prec s ;", "line 2: %prec s names no token")]
  [TestCase("%%\ns: 'x' y ;", "line 2: the symbol y is no token and has no rules")]
  [TestCase("%start t\n%%\ns: 'x';", "line 1: the start symbol t has no rules")]
  public void AnInvalidGrammar_IsRefused(string text, string message)
    => Assert.That(Assert.Throws<GrammarException>(() => LrGrammarReader.Read(text))!.Message, Is.EqualTo(message));

  /// <summary>Boundary: an action keeps strings, characters, verbatim strings and comments with braces in them whole.</summary>
  [Test]
  public void AnAction_KeepsItsLiteralsWhole() {
    var grammar = LrGrammarReader.Read("%%\ns: 'x' { a(\"}\\\"\", '}', '\\'', @\"}\"\"\", /* } */ 1); // }\n } ;\n");
    Assert.That(grammar.Productions[1].Action, Is.EqualTo(" a(\"}\\\"\", '}', '\\'', @\"}\"\"\", /* } */ 1); // }\n "));
  }

  /// <summary>Boundary: a comment or a number may end the text; every escape names its character.</summary>
  [Test]
  public void TheEndOfTheText_EndsAToken() {
    var grammar = LrGrammarReader.Read("%token NUM\n%type <N> NUM\n%left <L> '+' <M> '-'\n%%\ns: '\\r' '\\0' NUM '+' '-' %prec '+' %dprec 2 // end");
    Assert.Multiple(() => {
      Assert.That(grammar.Productions[1].ToString(), Is.EqualTo("s: '\\r' '\\0' NUM '+' '-'"));
      Assert.That((grammar.Productions[1].PrecedenceSymbol!.Name, grammar.Productions[1].DynamicPrecedence), Is.EqualTo(("'+'", 2)));
      Assert.That((grammar.Symbols[1].Type, grammar.Symbols[2].Type, grammar.Symbols[3].Type), Is.EqualTo(("N", "L", "M")));
      Assert.That(LrGrammarReader.Read("%%\ns: 'x' %dprec 2").Productions[1].DynamicPrecedence, Is.EqualTo(2));
    });
  }

  /// <summary>Boundary: an unterminated comment inside an action runs to the end of the text.</summary>
  [Test]
  public void AnActionWithAnOpenComment_IsUnterminated()
    => Assert.That(Assert.Throws<GrammarException>(() => LrGrammarReader.Read("%%\ns: 'x' { /* }"))!.Message, Is.EqualTo("line 2: unterminated action '{ … }'"));

}
