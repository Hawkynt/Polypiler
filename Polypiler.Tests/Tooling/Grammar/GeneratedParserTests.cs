using System;
using System.Collections.Generic;
using NUnit.Framework;
using GrammarProfile = Polypiler.Core.Syntax.Generator.GrammarProfile;

namespace Polypiler.Tests.Tooling.Grammar;

/// <summary>
/// The parsers <c>polypiler-tooling grammar generate</c> makes, compiled and run: every construct of
/// the format (#1606), the second pass of the invalid rules (#1609) and the guards of the profile
/// evaluated at run time and at generation (#1608).
/// </summary>
[TestFixture, Category("Slow")]
public sealed class GeneratedParserTests {

  private static readonly Dictionary<string, string> _grammars = new() {
    ["Arith"] = """
      start[string]: e=expr ENDMARKER { e }
      expr[string]:
          | a=expr '+' b=term { "(" + a + "+" + b + ")" }
          | a=expr '-' b=term { "(" + a + "-" + b + ")" }
          | term
      term[string] (memo): a=term '*' b=atom { "(" + a + "*" + b + ")" } | atom
      atom[string]: n=NUMBER { n.Text } | '(' e=expr ')' { e } | n=NAME { n.Text }

      """,
    ["Order"] = """
      start[string]: x=e $ { x }
      e[string]: 'k' { "k" } | a=e '!' { a + "!" } | a=e '#' &&'#' { a + "#" } | n=NAME { n.Text } | a=e '?' { a + "?" }

      """,
    ["Indirect"] = """
      start[string]: x=a $ { x }
      a[string]: x=b 'x' { x + "x" } | 'y' { "y" }
      b[string]: x=a 'z' { x + "z" } | 'w' { "w" }

      """,
    ["Constructs"] = """
      @hooks quiet
      start: x=thing $ { x }
      thing:
          | 'opt' a=NAME? { "opt:" + (a?.Text ?? "-") }
          | 'brk' a=[NAME NUMBER] { "brk:" + P.Render(a) }
          | 'star' a=NAME* { "star:" + a.Count }
          | 'plus' a=NAME+ { "plus:" + a.Count }
          | 'gather' a=','.NAME+ { "gather:" + string.Join("|", a.Select(t => t.Text)) }
          | 'pos' &NUMBER n=NUMBER { "pos:" + n.Text }
          | 'neg' !NUMBER n=NAME { "neg:" + n.Text }
          | 'grp' a=('a' | 'b') { "grp:" + a.Text }
          | 'soft' "match" { "soft" }
          | 'seq' NAME NUMBER
          | 'one' n=NUMBER
          | 'tmp' a=(x=NAME '=' { x })+ { "tmp:" + P.Render(a) }
          | 'new' a=(x=NAME { new List<string> { x.Text } }) { "new:" + a.Count }
          | 'cast' a=(x=NAME { (object)x.Text }) { "cast:" + a }
          | 'typed' a[List<Token<Kind>>]=NAME+ { "typed:" + a.Count }
          | 'hook' x=quiet(y=NAME { Quiet }) ?loud { "hook:" + x }
          | 'pred' ?loud n=NAME { "pred:" + n.Text }
          | 'mixed' a=(NAME | NUMBER '!') { P.Render(a) }
          | 'empty' a=NUMBER* b=NAME* { "empty:" + a.Count + b.Count }
          | 'throw' NUMBER { throw RaiseSyntaxError("thrown") }
          | 'brk2' a=[NAME NUMBER] { a }
          | 'gat2' a=','.NAME+ { a }
          | 'inl' a=(NAME) { a }
          | 'hopt' x=quiet(NAME?) { x }
          | 'desc' a=(&NAME !NUMBER b[Token<Kind>]=NAME &&'.' { b }) { a }
          | 'cast2' a=typedfrom { a }
          | 'otyped' a[Token<Kind>]=NAME? { a?.Text ?? "-" }
          | 'word' a=WORD+ { a.Count + ":" + a[0] }
          | 'word2' b=TOKEN2 { b.Text }
          | 'kws' a=','* { a.Count }
          | 'sk' a="match"+ { a.Count }
          | 'optg' a=(x=NAME? { x }) NUMBER { P.Render(a) }
          | 'fg' a=(&&'.')+ { a.Count }
          | 'hk' a=quiet(NAME)* { a.Count }
          | 'cg' a=(~ &NAME) NAME { P.Render(a) }
      typedfrom[string]: plain
      plain: n=NAME { n.Text }

      """,
    ["Cut"] = """
      start: 'c' ~ NAME $ { "cut" } | 'c' NUMBER $ { "after" } | 'd' NUMBER $ { "d" }

      """,
    ["Forced"] = """
      start: 'f' &&':' NAME $ { "f" } | 'g' &&('a' | 'b') $ { "g" } | 'h' x=&&(NAME) y=&&':' $ { x.Text + y.Text } | 'p' a=NAME+ $ { a.Count.ToString() } | 'p' $ { "none" }

      """,
    ["Invalid"] = """
      start: a=assignment $ { a } | invalid_assignment | invalid_quiet | !('a' 'b' 'c' 'd') NAME NUMBER $ { "pair" } | x=inner_without_invalid $ { x }
      assignment[string]: n=NAME '=' v=NUMBER { n.Text + "=" + v.Text }
      invalid_assignment: a=NUMBER '=' NAME { throw RaiseSyntaxErrorKnownLocation(a, "cannot assign to literal") }
      inner_without_invalid: invalid_inner | 'w' NAME { "inner" }
      invalid_quiet: 'q' NAME { "quiet" }
      invalid_inner: 'w' NUMBER { throw RaiseSyntaxError("never: the rule turns the invalid rules off") }

      """,
    ["Dedupe"] = """
      @dummy "DummyText string"
      start: x=thing $ { x }
      thing: 'd' a=NAME a=NAME { a.Text + a_1.Text } | 'm' NAME NAME | 'n' n=typed { n } | 'l' l=listed { l }
      typed[string]: 'x' NAME
      listed[List<string>]: 'y' NAME

      """,
    ["Soft"] = """
      @soft_keyword 'SoftWord string'
      start: a="match" NAME $ { a } | b="case"+ $ { b.Count }

      """,
    ["Dispatch"] = """
      @literals_by_text
      start: x=stmt $ { x }
      stmt[string]: a=named { "named:" + a } | b=numbered { "num:" + b } | c=kw { "kw:" + c } | m=mix '.' { "mix:" + m } | NAME '!' { "bang" }
      named[string]: n=NAME '=' { n.Text }
      numbered[string]: n=NUMBER+ { n.Count.ToString() }
      kw[string]: 'let' n=NAME { n.Text } | ',' n=NUMBER { n.Text }
      mix[string]: n=NUMBER { n.Text } | 'go' { "go" }

      """,
    ["Starts"] = """
      @start_char Next
      start: x=stmt $ { x }
      stmt[string]: s=sum { "sum:" + s } | n=NAME { "name:" + n.Text } | b=BAD n=NUMBER { "bad:" + n.Text } | &NUMBER n=NUMBER { "number:" + n.Text }
      sum[string]: PLUS n=NUMBER { n.Text }

      """,
    ["ReadOnly"] = """
      @readonly_loops
      start: x=thing $ { x }
      thing[string]:
          | 'star' a=NAME* b=NUMBER* { "star:" + (a is Token<Kind>[] ? "empty" : "list") + a.Count + (b is Token<Kind>[] ? "empty" : "list") + b.Count }
          | 'plus' a=NAME+ { "plus:" + a.Capacity.CompareTo(a.Count - 1) + a.Count }
          | 'gather' a=','.NAME+ { "gather:" + string.Join("|", a.Select(t => t.Text)) }

      """,
    ["Missed"] = """
      @start_char Next
      @missed_literal Missed
      @hooks quiet
      start: x=stmt $ { x }
      stmt[string]: s=signed { s } | n=NAME { "name:" + n.Text + "/" + LastMissed } | n=NUMBER { "number:" + n.Text + "/" + LastMissed }
      signed[string]: '+' n=NUMBER { "plus:" + n.Text } | 'go' n=NAME { "go:" + n.Text } | quiet('-') n=NUMBER { "minus:" + n.Text }

      """,
    ["Attempted"] = """
      @start_char Next
      @hooks quiet
      start: x=stmt $ { x }
      stmt[string]: s=signed { s } | n=NAME { "name:" + n.Text + "/" + LastMissed } | n=NUMBER { "number:" + n.Text + "/" + LastMissed }
      signed[string]: '+' n=NUMBER { "plus:" + n.Text } | 'go' n=NAME { "go:" + n.Text } | quiet('-') n=NUMBER { "minus:" + n.Text }

      """,
    ["Skips"] = """
      @literals_by_text
      start: x=stmt $ { x }
      stmt[string]: n=NAME t=[tail] u=more* w=last? { n.Text + ":" + (t ?? "-") + ":" + u.Count + ":" + (w ?? "-") }
      tail[string]: '=' v=NUMBER { v.Text } | ':' v=NAME { v.Text }
      more[string]: ',' v=NAME { v.Text }
      last[string]: ';' { ";" }

      """,
    ["SkipsAttempted"] = """
      start: x=stmt $ { x }
      stmt[string]: n=NAME t=[tail] u=more* w=last? { n.Text + ":" + (t ?? "-") + ":" + u.Count + ":" + (w ?? "-") }
      tail[string]: '=' v=NUMBER { v.Text } | ':' v=NAME { v.Text }
      more[string]: ',' v=NAME { v.Text }
      last[string]: ';' { ";" }

      """,
    ["InPlace"] = """
      @inline_total
      @literals_by_text
      start: x=a $ { x }
      a[string]: n=&&(b) { "a(" + n + ")" }
      b[string]: n=NAME? m=c* d=&&(e) { n is null ? null : n.Text + ":" + m.Count + d }
      c[string]: '+' { "+" }
      e[string]: '!'? { "'" }

      """,
    ["Called"] = """
      @literals_by_text
      start: x=a $ { x }
      a[string]: n=&&(b) { "a(" + n + ")" }
      b[string]: n=NAME? m=c* d=&&(e) { n is null ? null : n.Text + ":" + m.Count + d }
      c[string]: '+' { "+" }
      e[string]: '!'? { "'" }

      """,
    ["Runtime"] = """
      @axis version
      start: m=match_stmt $ { m } | @version < 3.9 'old' $ { "old" } | n=NUMBER $ { n.Text }
      match_stmt: @version >= 3.10 @message "Pattern matching is only supported in Python 3.10 and greater" "match" NAME ':' { "match" }

      """,
  };

  private static readonly Dictionary<string, string> _generate = new() {
    ["GenNest"] = """
      @axis version
      @guards generate
      @hooks quiet
      start: 'nest' (@version >= 3.10 'new' | 'old') [NAME] (NUMBER)? NAME* ','.NUMBER+ &'x' 'x' &&'y' quiet('z') $ { "nest" }

      """,
    ["Gen39"] = _grammars["Runtime"].Replace("@axis version", "@axis version\n@guards generate", System.StringComparison.Ordinal),
    ["Gen310"] = _grammars["Runtime"].Replace("@axis version", "@axis version\n@guards generate", System.StringComparison.Ordinal),
    ["Gen38"] = _grammars["Runtime"].Replace("@axis version", "@axis version\n@guards generate", System.StringComparison.Ordinal),
  };

  private static IReadOnlyDictionary<string, GrammarHarness.Parse> _parsers = null!;

  /// <summary>The grammars of direct left recursion again, with a memo keyed by a hook's state: they grow their seed as pegen does, through the memo.</summary>
  private static readonly string[] _seedGrowing = ["Arith", "Order"];

  [OneTimeSetUp]
  public static void Generate() {
    var all = new Dictionary<string, string>(_grammars);
    foreach (var (name, text) in _generate)
      all[name] = text;

    foreach (var name in _seedGrowing)
      all[name + "Pegen"] = "@state \"s\"\n" + _grammars[name];

    static GrammarProfile Version(string version) => new(new Dictionary<string, string> { ["version"] = version });
    _parsers = GrammarHarness.Build(all, new Dictionary<string, GrammarProfile> { ["Gen39"] = Version("3.9"), ["Gen310"] = Version("3.10"), ["Gen38"] = Version("3.8"), ["GenNest"] = Version("3.10") });
  }

  private static string Run(string grammar, string text, string? version = null) => _parsers[grammar](text, version, out _);

  /// <summary>
  /// First-token dispatch keeps ordered choice and the farthest failure: each alternative is reached
  /// past the ones the next token cannot start, by kind and by text; a token none can start fails
  /// where the attempts would have, and so does one an alternative starts but does not finish.
  /// </summary>
  [TestCase("a =", "named:a")]
  [TestCase("1 2", "num:2")]
  [TestCase("let x", "kw:x")]
  [TestCase(", 7", "kw:7")]
  [TestCase("go .", "mix:go")]
  [TestCase("x !", "bang")]
  [TestCase("?", "error: invalid syntax @0")]
  [TestCase("let 5", "error: invalid syntax @4")]
  [TestCase("go", "error: invalid syntax @2")]
  public void Dispatch_KeepsOrderedChoice(string text, string expected) => Assert.That(Run("Dispatch", text), Is.EqualTo(expected));

  /// <summary>
  /// First-character dispatch keeps ordered choice: an alternative behind a token method that declares
  /// its first characters is skipped at another character and taken at its own; a method that reads a
  /// token at a character it does not declare is caught by the check the tests run with (the lookahead
  /// leaves the rule's start unknown, so the rule is always tried and the method reached).
  /// </summary>
  [TestCase("+ 1", "sum:1")]
  [TestCase("x", "name:x")]
  [TestCase("1", "number:1")]
  [TestCase("", "error: invalid syntax @0")]
  [TestCase("- 1", "BAD read a token at '-', which is not among the characters it declares: '+'")]
  public void StartCharacters_KeepOrderedChoice(string text, string expected) {
    if (expected.StartsWith("BAD", StringComparison.Ordinal))
      Assert.That(Assert.Throws<InvalidOperationException>(() => Run("Starts", text))!.Message, Is.EqualTo(expected));
    else
      Assert.That(Run("Starts", text), Is.EqualTo(expected));
  }

  /// <summary>
  /// Under <c>@readonly_loops</c>, a loop of zero or more gives the shared empty array where nothing
  /// matches and a list where something does; a loop of one or more and a gathered loop stay lists.
  /// </summary>
  [TestCase("star", "star:empty0empty0")]
  [TestCase("star x y", "star:list2empty0")]
  [TestCase("star 1", "star:empty0list1")]
  [TestCase("plus x y", "plus:12")]
  [TestCase("gather a , b , c", "gather:a|b|c")]
  [TestCase("plus", "error: invalid syntax @4")]
  public void ReadOnlyLoops_ShareTheEmptyArray(string text, string expected) => Assert.That(Run("ReadOnly", text), Is.EqualTo(expected));

  /// <summary>
  /// Under <c>@missed_literal</c>, an alternative that starts with a literal is skipped at another first
  /// character, and the skip records the literal its attempt would have missed, the last of a rule's,
  /// through a hook too: the parse gives what the same grammar that attempts every literal gives.
  /// </summary>
  [TestCase("x", "name:x/-")]
  [TestCase("g", "name:g/-")]
  [TestCase("1", "number:1/-")]
  [TestCase("+ 1", "plus:1")]
  [TestCase("go x", "go:x")]
  [TestCase("- 1", "minus:1")]
  [TestCase("go 1", "error: invalid syntax @3")]
  [TestCase("*", "error: invalid syntax @0")]
  public void MissedLiterals_AreRecordedWhereSkipped(string text, string expected) {
    Assert.That(Run("Missed", text), Is.EqualTo(expected));
    Assert.That(Run("Attempted", text), Is.EqualTo(expected));
  }

  /// <summary>
  /// An optional item and a loop of none or more whose start is known are called only where the next
  /// token may start them; skipped, they give nothing and the empty list, with the failure their call
  /// would have recorded: the parse gives what the same grammar that calls them always gives.
  /// </summary>
  [TestCase("x", "x:-:0:-")]
  [TestCase("x = 1", "x:1:0:-")]
  [TestCase("x : y , a , b ;", "x:y:2:;")]
  [TestCase("x , a", "x:-:1:-")]
  [TestCase("x = y", "error: invalid syntax @4")]
  [TestCase("x ?", "error: invalid syntax @2")]
  [TestCase("x , 1", "error: invalid syntax @4")]
  public void SkippedItems_FailAsTheirCallsWould(string text, string expected) {
    Assert.That(Run("Skips", text), Is.EqualTo(expected));
    Assert.That(Run("SkipsAttempted", text), Is.EqualTo(expected));
  }

  /// <summary>
  /// Under <c>@inline_total</c>, a forced call of a rule whose one alternative cannot fail is that
  /// alternative in place, through two rules, with its own names: the parse gives the value, the forced
  /// error of a null value and the failures of the same grammar that calls the rules.
  /// </summary>
  [TestCase("x", "a(x:0')")]
  [TestCase("x + + !", "a(x:2')")]
  [TestCase("", "error: expected (b) @0")]
  [TestCase("x 1", "error: invalid syntax @2")]
  public void TotalRules_AreInlinedWhereForced(string text, string expected) {
    Assert.That(Run("InPlace", text), Is.EqualTo(expected));
    Assert.That(Run("Called", text), Is.EqualTo(expected));
  }

  /// <summary>Test design 5: left recursion grows a left-associative tree; a memoized left-recursive rule still grows.</summary>
  [TestCase("1 - 2 - 3", "((1-2)-3)")]
  [TestCase("1 + 2 * 3 * 4", "(1+((2*3)*4))")]
  [TestCase("(1 + 2) * x", "((1+2)*x)")]
  [TestCase("7", "7")]
  [TestCase("1 +", "error: invalid syntax @3")]
  public void LeftRecursion_IsLeftAssociative(string text, string expected) => Assert.That(Run("Arith", text), Is.EqualTo(expected));

  /// <summary>
  /// Direct left recursion, grown with the value in hand, gives what pegen's growth through the memo
  /// gives: the same trees, the same errors at the same places - an alternative before the recursive
  /// ones ends the growth, one after an alternative that matches is never reached, a forced token
  /// past the value raises - and the same nesting limit.
  /// </summary>
  [TestCase("Arith", "1 - 2 - 3", "((1-2)-3)")]
  [TestCase("Arith", "1 + 2 * 3 * 4 - x", "((1+((2*3)*4))-x)")]
  [TestCase("Arith", "1 * (2 + 3 *", "error: invalid syntax @12")]
  [TestCase("Order", "k", "k")]
  [TestCase("Order", "k !", "error: invalid syntax @2")]
  [TestCase("Order", "a ! !", "a!!")]
  [TestCase("Order", "a ! ?", "error: invalid syntax @4")]
  [TestCase("Order", "a #", "error: expected '#' @3")]
  [TestCase("Order", "a # #", "a#")]
  public void DirectLeftRecursion_GrowsAsPegenDoes(string grammar, string text, string expected) {
    Assert.That(Run(grammar, text), Is.EqualTo(expected));
    Assert.That(Run(grammar + "Pegen", text), Is.EqualTo(expected));
  }

  /// <summary>Boundaries of the nesting limit: the deepest input pegen's growth reads, the direct growth reads too, and one level deeper it refuses where pegen does.</summary>
  [Test]
  public void DirectLeftRecursion_NestsAsPegenDoes() {
    static string Nested(int depth) => new string('(', depth) + "1 + 2" + new string(')', depth);
    static string Parse(string grammar, int depth) {
      try {
        return Run(grammar, Nested(depth));
      } catch (Polypiler.Core.Syntax.SyntaxNestingException error) {
        return "nesting: " + error.Message;
      }
    }

    var deepest = 0;
    while (!Parse("ArithPegen", deepest + 1).StartsWith("nesting", System.StringComparison.Ordinal))
      deepest++;

    Assert.That(deepest, Is.InRange(10, 1000));
    Assert.That(Parse("Arith", deepest), Is.EqualTo(Parse("ArithPegen", deepest)).And.Not.StartWith("nesting"));
    Assert.That(Parse("Arith", deepest + 1), Is.EqualTo(Parse("ArithPegen", deepest + 1)).And.StartWith("nesting"));
  }

  /// <summary>Indirect left recursion grows through its leader.</summary>
  [TestCase("y", "y")]
  [TestCase("y z x z x", "yzxzx")]
  [TestCase("w x", "wx")]
  [TestCase("y z", "error: invalid syntax @3")]
  public void IndirectLeftRecursion_Grows(string text, string expected) => Assert.That(Run("Indirect", text), Is.EqualTo(expected));

  /// <summary>Test design 3: every construct of the format, one alternative each.</summary>
  [TestCase("opt", "opt:-")]
  [TestCase("opt x", "opt:x")]
  [TestCase("brk", "brk:null")]
  [TestCase("brk x 1", "brk:dummy")]
  [TestCase("star", "star:0")]
  [TestCase("star a b c", "star:3")]
  [TestCase("plus", "error: invalid syntax @4")]
  [TestCase("plus a b", "plus:2")]
  [TestCase("gather a , b , c", "gather:a|b|c")]
  [TestCase("gather a ,", "error: invalid syntax @10")]
  [TestCase("pos 5", "pos:5")]
  [TestCase("pos x", "error: invalid syntax @0")]
  [TestCase("neg x", "neg:x")]
  [TestCase("neg 5", "error: invalid syntax @0")]
  [TestCase("grp b", "grp:b")]
  [TestCase("grp c", "error: invalid syntax @4")]
  [TestCase("soft match", "soft")]
  [TestCase("seq a 1", "dummy")]
  [TestCase("one 1", "dummy")]
  [TestCase("tmp a = b =", "tmp:[a,b]")]
  [TestCase("new a", "new:1")]
  [TestCase("cast a", "cast:a")]
  [TestCase("typed a b c", "typed:3")]
  [TestCase("hook x", "hook:1")]
  [TestCase("pred x", "pred:x")]
  [TestCase("mixed x", "x")]
  [TestCase("mixed 1 !", "dummy")]
  [TestCase("empty", "empty:00")]
  [TestCase("throw 1", "error: thrown @6")]
  [TestCase("brk2 x 1", "dummy")]
  [TestCase("gat2 a , b", "[a,b]")]
  [TestCase("inl x", "x")]
  [TestCase("hopt y", "y")]
  [TestCase("hopt", "error: invalid syntax @4")]
  [TestCase("desc x .", "x")]
  [TestCase("desc x", "error: expected '.' @6")]
  [TestCase("cast2 x", "x")]
  [TestCase("otyped", "-")]
  [TestCase("word x y", "2:x")]
  [TestCase("word2 z", "z")]
  [TestCase("kws , ,", "2")]
  [TestCase("sk match match", "2")]
  [TestCase("optg y 1", "y")]
  [TestCase("fg .", "error: expected '.' @4")]
  [TestCase("hk a b", "2")]
  [TestCase("cg x", "dummy")]
  public void EveryConstruct_ParsesAsSpecified(string text, string expected) => Assert.That(Run("Constructs", text), Is.EqualTo(expected));

  /// <summary>A soft keyword read by the method <c>@soft_keyword</c> names; guards inside every kind of item, evaluated at generation.</summary>
  [TestCase("Soft", "match x", "match")]
  [TestCase("Soft", "x x", "error: invalid syntax @0")]
  [TestCase("Soft", "case case", "2")]
  [TestCase("GenNest", "nest new a 1 b 2 , 3 x y z", "nest")]
  [TestCase("GenNest", "nest old 1 2 x y z", "nest")]
  [TestCase("GenNest", "nest new 1 2 x z", "error: expected 'y' @15")]
  public void SoftKeywordsAndNestedGuards_Work(string grammar, string text, string expected) => Assert.That(Run(grammar, text), Is.EqualTo(expected));

  /// <summary>A name given twice reads as name_1 the second time; the dummy of several items is @dummy's, cast to a rule of another type.</summary>
  [TestCase("d a b", "ab")]
  [TestCase("m a b", "dum")]
  [TestCase("n x y", "dum")]
  public void DedupeAndDummy_AreTheGrammars(string text, string expected) => Assert.That(Run("Dedupe", text), Is.EqualTo(expected));

  /// <summary>The dummy cannot be the value of a rule of another type: the cast fails as the alternative matches.</summary>
  [Test]
  public void TheDummy_OfAnotherType_FailsItsCast() => Assert.Throws<System.InvalidCastException>(() => Run("Dedupe", "l y z"));

  /// <summary>After a cut, the rule's later alternatives are not tried.</summary>
  [TestCase("c x", "cut")]
  [TestCase("c 1", "error: invalid syntax @2")]
  [TestCase("d 1", "d")]
  public void ACut_CommitsToItsAlternative(string text, string expected) => Assert.That(Run("Cut", text), Is.EqualTo(expected));

  /// <summary>A missing forced token or group is an error at once, with pegen's messages.</summary>
  [TestCase("f : x", "f")]
  [TestCase("f x", "error: expected ':' @2")]
  [TestCase("g b", "g")]
  [TestCase("g c", "error: expected ('a' | 'b') @2")]
  [TestCase("h x :", "x:")]
  [TestCase("h :", "error: expected (NAME) @2")]
  [TestCase("h x", "error: expected ':' @3")]
  [TestCase("p a b", "2")]
  [TestCase("p", "none")]
  public void ForcedItems_AreErrorsAtOnce(string text, string expected) => Assert.That(Run("Forced", text), Is.EqualTo(expected));

  /// <summary>#1609: the invalid rules give their message in the second pass, which a valid source never runs.</summary>
  [TestCase("x = 1", "x=1", 0)]
  [TestCase("1 = x", "error: cannot assign to literal @0", 1)]
  [TestCase("a b c d e +", "error: invalid syntax @2", 1)]
  [TestCase("w x", "inner", 0)]
  [TestCase("w 1 2", "error: invalid syntax @4", 1)]
  [TestCase("+", "error: invalid syntax @0", 1)]
  [TestCase("x 1 +", "error: invalid syntax @4", 1)]
  [TestCase("q x", "error: invalid syntax @2", 1)]
  public void TheSecondPass_GivesTheInvalidRulesMessages(string text, string expected, int passes) {
    Assert.That(_parsers["Invalid"](text, null, out var secondPasses), Is.EqualTo(expected));
    Assert.That(secondPasses, Is.EqualTo(passes));
  }

  /// <summary>#1608: a guard with a message refuses with it after its alternative matched; one without skips its alternative.</summary>
  [TestCase("match x :", "3.9", "error: Pattern matching is only supported in Python 3.10 and greater @8")]
  [TestCase("match x :", "3.10", "match")]
  [TestCase("old", "3.8", "old")]
  [TestCase("old", "3.9", "error: invalid syntax @0")]
  [TestCase("5", null, "5")]
  public void RuntimeGuards_CheckTheProfile(string text, string? version, string expected) => Assert.That(Run("Runtime", text, version), Is.EqualTo(expected));

  /// <summary>#1608 test design 2: guards evaluated at generation give the verdicts of the same guards at run time.</summary>
  [TestCase("match x :", "Gen39", "3.9")]
  [TestCase("match x :", "Gen310", "3.10")]
  [TestCase("old", "Gen38", "3.8")]
  [TestCase("old", "Gen39", "3.9")]
  [TestCase("5", "Gen310", "3.10")]
  public void GeneratedGuards_AgreeWithRuntimeGuards(string text, string grammar, string version)
    => Assert.That(Run(grammar, text), Is.EqualTo(Run("Runtime", text, version)));

}
