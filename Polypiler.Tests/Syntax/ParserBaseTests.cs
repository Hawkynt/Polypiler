using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax;

/// <summary>The runtime of the generated parsers (#1605), driven by a parser written by hand over a token source of the test.</summary>
[TestFixture]
public sealed class ParserBaseTests {

  internal enum Kind { Number, Name, Operator, End }

  /// <summary>Numbers, names, one-character operators; <c>!</c> makes the source throw.</summary>
  internal sealed class Source(string text) : ITokenSource<Token<Kind>> {

    private int _offset;

    public int Reads { get; private set; }

    public Token<Kind> Next() {
      this.Reads++;
      while (this._offset < text.Length && text[this._offset] == ' ')
        this._offset++;

      var start = this._offset;
      if (start == text.Length)
        return Make(Kind.End, start, start);

      var c = text[start];
      if (c == '!')
        throw new InvalidOperationException("lexer error at " + start);

      if (char.IsDigit(c)) {
        while (this._offset < text.Length && char.IsDigit(text[this._offset]))
          this._offset++;

        return Make(Kind.Number, start, this._offset);
      }

      if (char.IsLetter(c)) {
        while (this._offset < text.Length && char.IsLetter(text[this._offset]))
          this._offset++;

        return Make(Kind.Name, start, this._offset);
      }

      this._offset++;
      return Make(Kind.Operator, start, this._offset);

      Token<Kind> Make(Kind kind, int from, int to) => new(kind, new(1, from + 1, from), new(1, to + 1, to), text[from..to]);
    }

  }

  /// <summary>
  /// <c>sum: term ('+' term)*</c>, <c>(memo) term: NUMBER | '(' sum ')'</c>, by hand on the runtime, with a
  /// hook state of its own and counters of the bodies that ran.
  /// </summary>
  internal sealed class TestParser : ParserBase<Token<Kind>, Kind> {

    public const int TermRule = 1;

    public TestParser(string text, int nesting = DefaultMaxNesting) : base(new Source(text)) => this.MaxNesting = nesting;

    public int TermBodies { get; private set; }

    public int Position { get => this.Mark; set => this.Mark = value; }

    public int State { get => this.MemoState; set => this.MemoState = value; }

    public bool Invalid => this.CallInvalidRules;

    public int Farthest => this.FarthestFailure;

    public int Tables => this.MemoTables;

    public TokenBuffer<Token<Kind>> Buffer => this.Tokens;

    public GrammarProfile ProfileUsed { get => this.Profile; set => this.Profile = value; }

    public object? Sum() {
      var mark = this.Mark;
      object? result = null;
      if (this.Term() is not null) {
        while (true) {
          var m = this.Mark;
          if (this.ExpectOperator("+") is null || this.Term() is null) {
            this.Mark = m;
            break;
          }
        }

        result = Dummy;
      } else {
        this.Mark = mark;
      }

      return result;
    }

    public object? Term() {
      if (this.IsMemoized(TermRule, out object? memo))
        return memo;

      var mark = this.Mark;
      this.TermBodies++;
      object? result = this.Expect(Kind.Number);
      if (result is null) {
        this.Mark = mark;
        result = this.Parenthesized();
      }

      this.InsertMemo(TermRule, mark, result);
      return result;
    }

    /// <summary>The one rule that nests: the n-th parenthesis is read at level n.</summary>
    private object? Parenthesized() {
      this.EnterRule();
      var mark = this.Mark;
      object? result = null;
      if (this.ExpectOperator("(") is not null && this.Sum() is not null && this.ExpectOperator(")") is not null)
        result = Dummy;
      else
        this.Mark = mark;

      this.LeaveRule();
      return result;
    }

    public Token<Kind>? Keyword(string text) => this.ExpectKeyword(text);

    public Token<Kind>? Soft(string text) => this.ExpectSoftKeyword(text);

    public Token<Kind>? Of(Kind kind) => this.Expect(kind);

    public Token<Kind> Next => this.Peek();

    public Token<Kind> At(int index) => this.TokenAt(index);

    public bool Ahead(Func<object?> item) => this.EndLookahead(this.BeginLookahead(), item() is not null);

    public Token<Kind> Force(string text) => this.Forced(this.ExpectOperator(text), text);

    public object ForceGroup(object? result, string expected) => this.ForcedResult(result, expected);

    public bool Guarded(string axis, GuardOperator op, string value) => this.Guard(axis, op, value);

    public Exception GuardError(string message) => this.GuardFailed(message);

    public object Parse(Func<object?> start, bool secondPass) => this.Run(start, secondPass);

    public SyntaxErrorException OnNext(string message) => this.RaiseSyntaxErrorOnNextToken(message);

    public SyntaxErrorException Last(string message) => this.RaiseSyntaxError(message);

    public static SyntaxErrorException Range(Token<Kind> start, Token<Kind> end, string message) => RaiseSyntaxErrorKnownRange(start, end, message);

    public void Insert(int rule, int mark, object? result) => this.InsertMemo(rule, mark, result);

    public bool Known(int rule, out object? result) => this.IsMemoized(rule, out result);

    public void Enter() => this.EnterRule();

    public void EnterPlain() => this.EnterLevel();

    public T LeftOf<T>(T value, int end) => this.Left(value, end);

    public bool Checks {
      get => this.StartsChecked;
      set => this.StartsChecked = value;
    }

    public T StartedOf<T>(char next, string starts, T value) {
      if (this.ChecksStart(value))
        Started(next, starts, "OP");

      return value;
    }

    public void Leave() => this.LeaveRule();

    public bool Skipped(int mark, int depth) => !this.Unexpected(mark, depth);

  }

  /// <summary>A token that is a value, as a grammar with <c>@token_struct</c> reads.</summary>
  internal readonly record struct ValueToken(Kind Kind, SourcePosition Start, SourcePosition End, string Text) : IToken<Kind>;

  /// <summary>The tokens of <see cref="Source"/> as values.</summary>
  internal sealed class ValueSource(string text) : ITokenSource<ValueToken> {

    private readonly Source _source = new(text);

    public ValueToken Next() {
      var token = this._source.Next();
      return new(token.Kind, token.Start, token.End, token.Text);
    }

  }

  /// <summary>The expectations of the value runtime, by hand, and its memo of value results.</summary>
  internal sealed class ValueParser(string text) : ValueParserBase<ValueToken, Kind>(new ValueSource(text)) {

    public int Position { get => this.Mark; set => this.Mark = value; }

    public int Farthest => this.FarthestFailure;

    public TokenBuffer<ValueToken> Buffer => this.Tokens;

    public ValueToken? Of(Kind kind) => this.Expect(kind);

    public ValueToken? Keyword(string text) => this.ExpectKeyword(text);

    public ValueToken? Soft(string text) => this.ExpectSoftKeyword(text);

    public ValueToken? Operator(string text) => this.ExpectOperator(text);

    public ValueToken Force(string text) => this.Forced(this.ExpectOperator(text), text);

    public int ForceValue(int? result, string expected) => this.ForcedResult(result, expected);

    public void Insert(int rule, int mark, object? result) => this.InsertMemo(rule, mark, result);

    public bool Known(int rule, out int? result) => this.IsMemoized(rule, out result);

  }

  private static SyntaxError ErrorOf(TestDelegate action) => Assert.Throws<SyntaxErrorException>(action)!.Error;

  /// <summary>Happy path and failure: value tokens match and consume as object tokens do, and a mismatch is none, at the farthest failure, with the position kept.</summary>
  [Test]
  public void ValueExpectations_MatchAndConsume() {
    var parser = new ValueParser("if match + 1");
    Assert.That(parser.Keyword("else"), Is.Null);
    Assert.That((parser.Position, parser.Farthest), Is.EqualTo((0, 0)));
    Assert.That(parser.Keyword("if")!.Value.Text, Is.EqualTo("if"));
    Assert.That(parser.Of(Kind.Number), Is.Null);
    Assert.That(parser.Farthest, Is.EqualTo(1));
    Assert.That(parser.Soft("match")!.Value.Kind, Is.EqualTo(Kind.Name));
    Assert.That(parser.Operator("-"), Is.Null);
    Assert.That(parser.Force("+").Text, Is.EqualTo("+"));
    Assert.That(parser.Of(Kind.Number)!.Value.Start, Is.EqualTo(new SourcePosition(1, 12, 11)));
    Assert.That(parser.Position, Is.EqualTo(4));
  }

  /// <summary>Errors: a missing forced value token and a missing forced value group raise as their object forms do; present ones pass.</summary>
  [Test]
  public void ForcedValues_RaiseAtOnce() {
    var parser = new ValueParser("1 2");
    parser.Position = 1;
    var token = ErrorOf(() => parser.Force(":"));
    Assert.That((token.Message, token.Position.Offset), Is.EqualTo(("expected ':'", 2)));
    var group = ErrorOf(() => parser.ForceValue(null, "a | b"));
    Assert.That((group.Message, group.Position.Offset), Is.EqualTo(("expected (a | b)", 2)));
    Assert.That(parser.ForceValue(7, "a | b"), Is.EqualTo(7));
  }

  /// <summary>Equivalence: a memoized result of a value type is known with its value, a memoized failure as none, an unmemoized position not at all.</summary>
  [Test]
  public void AMemoizedValue_IsKnownWithItsValue() {
    var parser = new ValueParser("1 2 3");
    Assert.That(parser.Known(0, out var unknown), Is.False);
    Assert.That(unknown, Is.Null);
    parser.Position = 1;
    parser.Insert(0, 0, 42);
    parser.Insert(1, 0, null);
    parser.Position = 0;
    Assert.That((parser.Known(0, out var value), value, parser.Position), Is.EqualTo((true, (int?)42, 1)));
    parser.Position = 0;
    Assert.That((parser.Known(1, out var failure), failure), Is.EqualTo((true, (int?)null)));
  }

  /// <summary>Boundaries: value tokens are kept across the first chunk's growth and the chunk boundary.</summary>
  [TestCase(16)]
  [TestCase(17)]
  [TestCase(1024)]
  [TestCase(1025)]
  public void TheTokenBuffer_KeepsEveryValueToken(int count) {
    var parser = new ValueParser(string.Join(" ", Enumerable.Range(0, count)));
    Assert.That(parser.Buffer[count - 1].Text, Is.EqualTo((count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    Assert.That(Enumerable.Range(0, count).All(index => parser.Buffer[index].Text == index.ToString(System.Globalization.CultureInfo.InvariantCulture)), Is.True);
    Assert.That(parser.Buffer.Last.Text, Is.EqualTo((count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 1: a memoized rule called twice at token 0 runs its body once.</summary>
  [Test]
  public void AMemoizedRule_RunsOncePerPosition() {
    var parser = new TestParser("1 + 2");
    Assert.That(parser.Term(), Is.Not.Null);
    var end = parser.Position;
    parser.Position = 0;
    Assert.That(parser.Term(), Is.Not.Null);
    Assert.That((parser.TermBodies, parser.Position), Is.EqualTo((1, end)));
  }

  /// <summary>A memoized failure is known as a failure and leaves the position where it was.</summary>
  [Test]
  public void AMemoizedFailure_IsKnownAsAFailure() {
    var parser = new TestParser("+");
    Assert.That(parser.Term(), Is.Null);
    Assert.That(parser.Term(), Is.Null);
    Assert.That((parser.TermBodies, parser.Position), Is.EqualTo((1, 0)));
  }

  /// <summary>Test design 4: the same rule under two hook states has an entry each.</summary>
  [Test]
  public void TheMemo_IsKeyedByHookState() {
    var parser = new TestParser("1");
    Assert.That(parser.Tables, Is.Zero);
    var stateOnly = new TestParser("1") { State = 3 };
    stateOnly.Term();
    Assert.That(stateOnly.Tables, Is.EqualTo(1));
    parser.Term();
    parser.Position = 0;
    parser.State = 1;
    parser.Term();
    Assert.That((parser.TermBodies, parser.Tables), Is.EqualTo((2, 2)));
    parser.Position = 0;
    parser.Term();
    parser.State = 0;
    parser.Position = 0;
    parser.Term();
    Assert.That(parser.TermBodies, Is.EqualTo(2));
  }

  /// <summary>Memo tables grow with the rule number and the position, and a state never seen has no entry.</summary>
  [Test]
  public void MemoTables_GrowOnDemand() {
    var source = string.Join(" ", Enumerable.Repeat("1", 200));
    var parser = new TestParser(source);
    parser.Position = 150;
    parser.Insert(40, 150, "x");
    Assert.That(parser.Known(40, out var hit), Is.True);
    Assert.That(hit, Is.EqualTo("x"));
    parser.State = 7;
    parser.Position = 150;
    Assert.That(parser.Known(40, out _), Is.False);
    parser.Insert(40, 150, "y");
    parser.Insert(40, 190, "z");
    parser.Position = 190;
    Assert.That((parser.Known(40, out var state), state), Is.EqualTo((true, (object)"z")));
    Assert.That(parser.Known(41, out _), Is.False);
    Assert.That(parser.Known(400, out _), Is.False);
    parser.Position = 199;
    Assert.That(parser.Known(40, out _), Is.False);
    parser.State = 0;
    Assert.That(parser.Known(40, out _), Is.False);
  }

  /// <summary>Test design 2: 1000 nested parentheses parse under the limit 1000; 1001 are refused at the 1001st.</summary>
  [TestCase(1000, false)]
  [TestCase(1001, true)]
  public void Nesting_IsLimited(int depth, bool refused) {
    var source = new string('(', depth) + "1" + new string(')', depth);
    var parser = new TestParser(source, 1000);
    if (!refused) {
      Assert.That(parser.Sum(), Is.Not.Null);
      return;
    }

    var error = Assert.Throws<SyntaxNestingException>(() => parser.Sum())!;
    Assert.That((error.Position.Offset, error.Limit), Is.EqualTo((depth - 1, 1000)));
    Assert.That(error.Message, Does.Contain("nesting deeper than 1000"));
  }

  /// <summary>The default limit is pegen's 1000, as <c>GoParser.MaxNesting</c>.</summary>
  [Test]
  public void TheDefaultLimit_Is1000() {
    var parser = new TestParser("1");
    Assert.That(parser.MaxNesting, Is.EqualTo(1000));
    for (var i = 0; i < 1000; i++)
      parser.Enter();

    Assert.Throws<SyntaxNestingException>(parser.Enter);
  }

  /// <summary>Boundaries: a rule of a parser that memoizes nothing nests to the limit as any rule does, and is refused one past it.</summary>
  [TestCase(1)]
  [TestCase(3)]
  public void ARuleWithoutMemo_NestsToTheLimit(int limit) {
    var parser = new TestParser("1", limit);
    for (var i = 0; i < limit; i++)
      parser.EnterPlain();

    Assert.Throws<SyntaxNestingException>(parser.EnterPlain);
    parser.Leave();
    Assert.DoesNotThrow(parser.EnterPlain);
  }

  /// <summary>
  /// The value in hand of a directly left-recursive rule: it is the value given, the position moves to
  /// where it ends, and it nests one level as the call it stands for, to the limit and not past it.
  /// </summary>
  [TestCase(1)]
  [TestCase(3)]
  public void TheLeftValue_NestsAsTheCallItStandsFor(int limit) {
    var parser = new TestParser("1 + 2", limit);
    for (var i = 0; i < limit - 1; i++)
      parser.EnterPlain();

    Assert.That((parser.LeftOf("x", 2), parser.Position), Is.EqualTo(("x", 2)));
    Assert.That(parser.LeftOf<string?>(null, 0), Is.Null);
    parser.EnterPlain();
    Assert.Throws<SyntaxNestingException>(() => parser.LeftOf("x", 1));
  }

  /// <summary>
  /// A token method's read, checked against the characters it declares: the tests run with the switch
  /// on, so a read at a declared character, or none at all, passes; a read at another character throws
  /// and names the token; with the check off nothing is checked.
  /// </summary>
  [TestCase(true, '+', "x", "x")]
  [TestCase(true, '-', "x", "x")]
  [TestCase(true, '*', null, null)]
  [TestCase(true, '*', "x", "throws")]
  [TestCase(false, '*', "x", "x")]
  public void ATokenMethodsRead_IsCheckedAgainstItsStarts(bool checks, char next, string? value, string? expected) {
    var parser = new TestParser("1");
    Assert.That(parser.Checks, Is.True);
    parser.Checks = checks;
    if (expected == "throws")
      Assert.That(Assert.Throws<InvalidOperationException>(() => parser.StartedOf(next, "+-", value))!.Message, Is.EqualTo("OP read a token at '*', which is not among the characters it declares: '+-'"));
    else
      Assert.That(parser.StartedOf(next, "+-", value), Is.EqualTo(expected));
  }

  /// <summary>Test design 3: an empty source is its end token and no error.</summary>
  [Test]
  public void AnEmptySource_IsItsEndToken() {
    var parser = new TestParser("");
    Assert.That(parser.Of(Kind.End), Is.Not.Null);
    Assert.That(parser.Sum(), Is.Null);
    Assert.That((parser.Buffer.Count, parser.Buffer.Last.Kind, parser.Farthest), Is.EqualTo((2, Kind.End, 1)));
  }

  /// <summary>Test design 5: an exception of the token source passes unchanged.</summary>
  [Test]
  public void ATokenSourceError_IsPropagatedUnchanged() {
    var parser = new TestParser("1 + !");
    var error = Assert.Throws<InvalidOperationException>(() => parser.Sum())!;
    Assert.That(error.Message, Is.EqualTo("lexer error at 4"));
  }

  /// <summary>Test design 6: after backtracking from token 9 to an error at token 7, the farthest failure is token 9.</summary>
  [Test]
  public void TheFarthestFailure_SurvivesBacktracking() {
    var parser = new TestParser("a b c d e f g h i j k");
    parser.Position = 9;
    Assert.That(parser.Of(Kind.Number), Is.Null);
    parser.Position = 7;
    Assert.That(parser.Of(Kind.Number), Is.Null);
    Assert.That(parser.Farthest, Is.EqualTo(9));
  }

  /// <summary>A failure inside a lookahead is no failure of the parse.</summary>
  [Test]
  public void ALookahead_LeavesThePositionAndTheFarthestFailure() {
    var parser = new TestParser("1 + x");
    Assert.That(parser.Ahead(() => parser.Sum()), Is.True);
    Assert.That((parser.Position, parser.Farthest), Is.EqualTo((0, 0)));
    parser.Position = 2;
    Assert.That(parser.Ahead(() => parser.Term()), Is.False);
    Assert.That((parser.Position, parser.Farthest), Is.EqualTo((2, 0)));
  }

  /// <summary>
  /// Boundaries of the chunks the buffer keeps its tokens in: the first chunk's first array (16), the
  /// first chunk (1024), the chunks the chunk table has room for (2048) and a slot it made room for
  /// before (3072); each token is the one read at its index.
  /// </summary>
  [TestCase(15)]
  [TestCase(16)]
  [TestCase(17)]
  [TestCase(1023)]
  [TestCase(1024)]
  [TestCase(1025)]
  [TestCase(2049)]
  [TestCase(3073)]
  public void TheTokenBuffer_KeepsEveryToken(int count) {
    static string Text(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    var buffer = new TokenBuffer<Token<Kind>>(new Source(string.Join(" ", Enumerable.Range(0, count))));
    Assert.That(buffer[count - 1].Text, Is.EqualTo(Text(count - 1)));
    Assert.That((buffer.Count, buffer.Last.Text), Is.EqualTo((count, Text(count - 1))));
    Assert.That(Enumerable.Range(0, count).All(index => buffer[index].Text == Text(index)), Is.True);
  }

  /// <summary>The token buffer reads lazily and grows past its first array.</summary>
  [Test]
  public void TheTokenBuffer_ReadsOnlyWhatIsAskedFor() {
    var source = new Source(string.Join(" ", Enumerable.Range(0, 100)));
    var buffer = new TokenBuffer<Token<Kind>>(source);
    Assert.That(buffer.Count, Is.Zero);
    Assert.That(buffer.Last.Text, Is.EqualTo("0"));
    Assert.That(buffer[3].Text, Is.EqualTo("3"));
    Assert.That((buffer.Count, source.Reads), Is.EqualTo((4, 4)));
    Assert.That(buffer[99].Text, Is.EqualTo("99"));
    Assert.That(buffer[100].Kind, Is.EqualTo(Kind.End));
    Assert.That(buffer.Last.Kind, Is.EqualTo(Kind.End));
    Assert.Throws<ArgumentNullException>(() => _ = new TokenBuffer<Token<Kind>>(null!));
  }

  /// <summary>Keywords, soft keywords and operators match by text by default; kinds by kind.</summary>
  [Test]
  public void Expectations_MatchAndConsume() {
    var parser = new TestParser("if match + 1");
    Assert.That(parser.Keyword("else"), Is.Null);
    Assert.That(parser.Keyword("if")!.Text, Is.EqualTo("if"));
    Assert.That(parser.Soft("match")!.Kind, Is.EqualTo(Kind.Name));
    Assert.That(parser.Next.Text, Is.EqualTo("+"));
    Assert.That(parser.Force("+").Text, Is.EqualTo("+"));
    Assert.That(parser.Of(Kind.Number)!.Start, Is.EqualTo(new SourcePosition(1, 12, 11)));
    Assert.That(parser.At(0).Text, Is.EqualTo("if"));
  }

  /// <summary>A missing forced token is <c>expected 'x'</c> at the next token, a missing forced group <c>expected (…)</c> at the last token read.</summary>
  [Test]
  public void ForcedItems_RaiseAtOnce() {
    var parser = new TestParser("1 2");
    parser.Position = 1;
    var token = ErrorOf(() => parser.Force(":"));
    Assert.That((token.Message, token.Position.Offset, token.End!.Value.Offset), Is.EqualTo(("expected ':'", 2, 3)));
    var group = ErrorOf(() => parser.ForceGroup(null, "a | b"));
    Assert.That((group.Message, group.Position.Offset), Is.EqualTo(("expected (a | b)", 2)));
    Assert.That(parser.ForceGroup("x", "a | b"), Is.EqualTo("x"));
  }

  /// <summary>The errors at the next token, at the last token read and over a range.</summary>
  [Test]
  public void RaiseHelpers_PlaceTheirErrors() {
    var parser = new TestParser("a b c");
    parser.At(2);
    Assert.That(parser.OnNext("next").Error.Position.Offset, Is.Zero);
    Assert.That(parser.Last("last").Error.Position.Offset, Is.EqualTo(4));
    var range = TestParser.Range(parser.At(0), parser.At(1), "range").Error;
    Assert.That((range.Position.Offset, range.End!.Value.Offset, range.ToString()), Is.EqualTo((0, 3, "1:1: range")));
    Assert.Throws<ArgumentNullException>(() => TestParser.Range(null!, parser.At(0), "x"));
    Assert.Throws<ArgumentNullException>(() => TestParser.Range(parser.At(0), null!, "x"));
    Assert.Throws<ArgumentNullException>(() => _ = new SyntaxErrorException(null!));
  }

  /// <summary>
  /// Boundaries of first-token dispatch: an alternative whose attempt stays within the nesting limit
  /// (on it, below it) is skipped with its failure recorded; one that would pass it (just past) is
  /// tried, to raise the error, and records nothing.
  /// </summary>
  [TestCase(0, 3, true)]
  [TestCase(1, 2, true)]
  [TestCase(1, 3, false)]
  public void AnAlternativeTheTokenCannotStart_IsSkippedWithinTheLimit(int entered, int depth, bool skipped) {
    var parser = new TestParser("a b c", nesting: 3);
    for (var level = 0; level < entered; level++)
      parser.Enter();

    Assert.That((parser.Skipped(2, depth), parser.Farthest), Is.EqualTo((skipped, skipped ? 2 : 0)));
  }

  /// <summary>A successful first pass never runs the second.</summary>
  [Test]
  public void Run_ReturnsTheFirstPassesResult() {
    var parser = new TestParser("1 + 2");
    Assert.That(parser.Parse(parser.Sum, true), Is.SameAs(ParserBase<Token<Kind>, Kind>.Dummy));
    Assert.That((parser.SecondPasses, parser.Invalid), Is.EqualTo((0, false)));
  }

  /// <summary>A failed first pass runs the second with the invalid rules, and reports what neither explains at the farthest failure.</summary>
  [Test]
  public void Run_ReportsTheUnexplainedAtTheFarthestFailure() {
    var parser = new TestParser("1 + + 2");
    var seen = new List<bool>();
    var error = ErrorOf(() => parser.Parse(() => {
      seen.Add(parser.Invalid);
      return parser.Sum() is not null && parser.Of(Kind.End) is not null ? "ok" : null;
    }, true));
    Assert.That(seen, Is.EqualTo(new[] { false, true }));
    Assert.That((parser.SecondPasses, error.Message, error.Position.Offset), Is.EqualTo((1, "invalid syntax", 4)));
    Assert.Throws<ArgumentNullException>(() => parser.Parse(null!, false));
  }

  /// <summary>Without invalid rules, a failed parse runs one pass.</summary>
  [Test]
  public void Run_WithoutInvalidRules_RunsOnePass() {
    var parser = new TestParser("+");
    Assert.Throws<SyntaxErrorException>(() => parser.Parse(parser.Sum, false));
    Assert.That(parser.SecondPasses, Is.Zero);
  }

  /// <summary>Guards check the profile; the failed guard's message is raised at the last token read.</summary>
  [Test]
  public void Guards_CheckTheProfile() {
    var parser = new TestParser("x");
    Assert.That(parser.ProfileUsed, Is.SameAs(GrammarProfile.None));
    Assert.That(parser.Guarded("version", GuardOperator.GreaterOrEqual, "3.10"), Is.False);
    parser.ProfileUsed = new GrammarProfile(new Dictionary<string, string> { ["version"] = "3.10" });
    Assert.That(parser.Guarded("version", GuardOperator.GreaterOrEqual, "3.10"), Is.True);
    parser.Next.ToString();
    Assert.That(((SyntaxErrorException)parser.GuardError("too new")).Error.Message, Is.EqualTo("too new"));
  }

  /// <summary>Every comparison of a guard, on versions and on text.</summary>
  [TestCase("version", "3.9", GuardOperator.GreaterOrEqual, "3.10", false)]
  [TestCase("version", "3.10", GuardOperator.GreaterOrEqual, "3.10", true)]
  [TestCase("version", "3.10", GuardOperator.Greater, "3.9", true)]
  [TestCase("version", "3.10", GuardOperator.Greater, "3.10", false)]
  [TestCase("version", "3.9", GuardOperator.Less, "3.10", true)]
  [TestCase("version", "3.10", GuardOperator.Less, "3.10", false)]
  [TestCase("version", "3.10", GuardOperator.LessOrEqual, "3.10", true)]
  [TestCase("version", "3.11", GuardOperator.LessOrEqual, "3.10", false)]
  [TestCase("version", "3.10.0", GuardOperator.Equal, "3.10", true)]
  [TestCase("version", "3", GuardOperator.Equal, "3.1", false)]
  [TestCase("version", "3.10", GuardOperator.NotEqual, "3.10", false)]
  [TestCase("dialect", "vbscript", GuardOperator.Equal, "vbscript", true)]
  [TestCase("dialect", "vba7", GuardOperator.Equal, "vbscript", false)]
  [TestCase("dialect", "vba7", GuardOperator.NotEqual, "vbscript", true)]
  public void Guards_Compare(string axis, string actual, GuardOperator op, string value, bool satisfied) {
    var profile = new GrammarProfile(new Dictionary<string, string> { [axis] = actual });
    Assert.That(profile.Satisfies(axis, op, value), Is.EqualTo(satisfied));
    Assert.That(profile.Values[axis], Is.EqualTo(actual));
  }

  /// <summary>A profile refuses what it cannot compare.</summary>
  [Test]
  public void Profiles_RefuseBadArguments() {
    Assert.Throws<ArgumentNullException>(() => _ = new GrammarProfile(null!));
    Assert.Throws<ArgumentNullException>(() => GrammarProfile.None.Satisfies(null!, GuardOperator.Equal, "1"));
    Assert.Throws<ArgumentNullException>(() => GrammarProfile.None.Satisfies("version", GuardOperator.Equal, null!));
    Assert.Throws<ArgumentNullException>(() => GrammarProfile.CompareVersions(null!, "1"));
    Assert.Throws<ArgumentNullException>(() => GrammarProfile.CompareVersions("1", null!));
    Assert.Throws<FormatException>(() => GrammarProfile.CompareVersions("3.x", "3.1"));
  }

  /// <summary>The value types print as their positions.</summary>
  [Test]
  public void Values_Print() {
    var position = new SourcePosition(3, 7, 40);
    Assert.That(position.ToString(), Is.EqualTo("3:7"));
    Assert.That(new SyntaxError(position, "boom").ToString(), Is.EqualTo("3:7: boom"));
    Assert.That(new Token<Kind>(Kind.Name, position, position, "x").Text, Is.EqualTo("x"));
  }

  // ---------------------------------------------------------------------------------------------
  // The mode-keyed read seam (#1647)

  /// <summary>Two tokenizations of the same text: letters as runs, or one letter per token.</summary>
  private static List<Token<Kind>> Lex(string text, bool runs) {
    var tokens = new List<Token<Kind>>();
    var at = 0;
    while (at < text.Length) {
      if (text[at] == ' ') {
        at++;
        continue;
      }

      var end = at + 1;
      if (runs && char.IsLetter(text[at]))
        while (end < text.Length && char.IsLetter(text[end]))
          end++;

      tokens.Add(new(Kind.Name, new(1, at + 1, at), new(1, end + 1, end), text[at..end]));
      at = end;
    }

    tokens.Add(new(Kind.End, new(1, text.Length + 1, text.Length), new(1, text.Length + 1, text.Length), ""));
    return tokens;
  }

  /// <summary>
  /// A parser over the two journals of <see cref="Lex"/>: mode 0 reads a run of letters as one token,
  /// mode 1 one letter per token - two tokenizations with different index spaces, as the Perl lexer
  /// gives. <see cref="Mark"/> translates a mark between them by the raw position of its token, so a
  /// rewind across a mode change lands on the same raw position, and <see cref="ReadAt"/> serves the
  /// active mode's journal.
  /// </summary>
  internal sealed class ModefulParser(string text) : ParserBase<Token<Kind>, Kind>(new Source("")) {

    private readonly List<Token<Kind>>[] _journal = [Lex(text, runs: true), Lex(text, runs: false)];
    private int _markMode;

    /// <summary>The lexing mode of the reads.</summary>
    public int JournalMode {
      get => this.Mode;
      set => this.Mode = value;
    }

    /// <summary>The mode the stored mark is expressed in.</summary>
    public int MarkMode => this._markMode;

    /// <summary>The token at an index of a mode, read as if the mode were active.</summary>
    public Token<Kind> TokenIn(int mode, int index) {
      var saved = this.Mode;
      this.Mode = mode;
      var token = this.ReadAt(index);
      this.Mode = saved;
      return token;
    }

    /// <summary>The translated position.</summary>
    public int Position {
      get => this.Mark;
      set => this.Mark = value;
    }

    protected override Token<Kind> ReadAt(int index) => this._journal[this.Mode][index];

    protected override int Mark {
      get {
        this.Translate();
        return base.Mark;
      }
      set {
        if (this._markMode != this.Mode)
          (base.Mark, this._markMode) = (this.Translate(value, this._markMode), this.Mode);
        else
          base.Mark = value;
      }
    }

    /// <summary>Brings the stored mark into the active mode's index space.</summary>
    private void Translate() {
      if (this._markMode == this.Mode)
        return;

      base.Mark = this.Translate(base.Mark, this._markMode);
      this._markMode = this.Mode;
    }

    /// <summary>The index in the active mode of the raw position of a mark expressed in another: the last token that starts at or before it.</summary>
    private int Translate(int mark, int from) {
      var source = this._journal[from];
      var raw = mark < source.Count ? source[mark].Start.Offset : source[^1].Start.Offset;
      var target = this._journal[this.Mode];
      var index = 0;
      for (var i = 0; i < target.Count && target[i].Start.Offset <= raw; i++)
        index = i;

      return index;
    }
  }

  /// <summary>Test design 1: the same index of the two journals is the other mode's token.</summary>
  [Test]
  public void ReadAt_ServesTheActiveMode() {
    var parser = new ModefulParser("ab c");
    Assert.That((parser.TokenIn(0, 1).Text, parser.TokenIn(1, 1).Text, parser.TokenIn(1, 2).Text), Is.EqualTo(("c", "b", "c")));
  }

  /// <summary>Test design 1: a mark captured in one mode rewinds to the same raw position in the other.</summary>
  [Test]
  public void TheMark_TranslatesAcrossAModeChange() {
    var parser = new ModefulParser("ab c") { Position = 2 };
    Assert.That((parser.MarkMode, parser.Position), Is.EqualTo((0, 2)));
    parser.JournalMode = 1;
    Assert.That(parser.Position, Is.EqualTo(3));
    Assert.That(parser.MarkMode, Is.EqualTo(1));
    parser.Position = 1;
    parser.JournalMode = 0;
    Assert.That(parser.Position, Is.Zero);
    Assert.That(parser.MarkMode, Is.Zero);
    Assert.That(parser.TokenIn(0, parser.Position).Text, Is.EqualTo("ab"));
    parser.JournalMode = 1;
    Assert.That((parser.Position, parser.TokenIn(1, parser.Position).Text), Is.EqualTo((0, "a")));
  }

  /// <summary>Numbers as tokens that hold no reference, read from 0 up.</summary>
  private sealed class Counter : ITokenSource<int> {

    private int _next;

    public int Next() => this._next++;

  }

  /// <summary>Runs a test on a thread of its own, whose pool of chunks starts empty.</summary>
  private static void OnAFreshThread(Action test) {
    Exception? failure = null;
    var thread = new System.Threading.Thread(() => {
      try {
        test();
      } catch (Exception exception) {
        failure = exception;
      }
    });
    thread.Start();
    thread.Join();
    if (failure is not null)
      System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
  }

  private static string Text(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);

  /// <summary>
  /// Boundaries of what a buffer released at its last token leaves for the next parse: the chunks
  /// before the last token's - none within the first chunk (16, 1024 tokens), one past it (1025) -
  /// up to the limit of chunks a thread keeps (256 of 256, 256 of 257).
  /// </summary>
  [TestCase(16, 0)]
  [TestCase(1024, 0)]
  [TestCase(1025, 1)]
  [TestCase(2049, 2)]
  [TestCase(256 * 1024 + 1, 256)]
  [TestCase(257 * 1024 + 1, 256)]
  public void AReleasedBuffer_LeavesTheChunksBeforeItsLastToken(int count, int pooled) => OnAFreshThread(() => {
    var buffer = new TokenBuffer<int>(new Counter());
    Assert.That(buffer[count - 1], Is.EqualTo(count - 1));
    buffer.Release(count);
    Assert.That((TokenBuffer<int>.Pooled, buffer.Count, buffer.Last), Is.EqualTo((pooled, count, count - 1)));
    Assert.That(TokenBuffer<int>.PooledChunks, Is.EqualTo(256));
  });

  /// <summary>
  /// Boundaries of the index a release keeps from: the chunk that holds it stays (1023 and 1024 keep
  /// the first or the second chunk), and nothing is kept past the last token (an index past it, or
  /// an empty buffer, releases what precedes the last token or nothing).
  /// </summary>
  [TestCase(3000, 0, 0)]
  [TestCase(3000, 1023, 0)]
  [TestCase(3000, 1024, 1)]
  [TestCase(3000, 2048, 2)]
  [TestCase(3000, 9999, 2)]
  [TestCase(0, 5, 0)]
  public void ARelease_KeepsTheChunkOfItsIndex(int count, int keepFrom, int pooled) => OnAFreshThread(() => {
    var buffer = new TokenBuffer<int>(new Counter());
    if (count > 0)
      _ = buffer[count - 1];

    buffer.Release(keepFrom);
    Assert.That(TokenBuffer<int>.Pooled, Is.EqualTo(pooled));
  });

  /// <summary>
  /// Errors: a token below what a release kept is not read; the tokens it kept are, and reading goes
  /// on from the source past them; a second release at the same index changes nothing, a later one
  /// releases the chunks between.
  /// </summary>
  [Test]
  public void AReleasedBuffer_ReadsWhatItKeptAndOn() => OnAFreshThread(() => {
    var buffer = new TokenBuffer<int>(new Counter());
    _ = buffer[1500];
    buffer.Release(1500);
    buffer.Release(1500);
    Assert.That(TokenBuffer<int>.Pooled, Is.EqualTo(1));
    Assert.Throws<InvalidOperationException>(() => _ = buffer[1023]);
    Assert.Throws<InvalidOperationException>(() => _ = buffer[-1]);
    Assert.That((buffer[1024], buffer[1500], buffer[4000], buffer.Count), Is.EqualTo((1024, 1500, 4000, 4001)));
    // Reading on took the pooled chunk back for the third chunk; the later release leaves the second and third.
    buffer.Release(4000);
    Assert.That(TokenBuffer<int>.Pooled, Is.EqualTo(2));
    Assert.Throws<InvalidOperationException>(() => _ = buffer[3071]);
    Assert.That(buffer[3072], Is.EqualTo(3072));
  });

  /// <summary>The next buffer on the thread takes the released chunks, and reads into them what it reads.</summary>
  [Test]
  public void TheNextBuffer_TakesTheReleasedChunks() => OnAFreshThread(() => {
    var first = new TokenBuffer<Token<Kind>>(new Source(string.Join(" ", Enumerable.Range(0, 3000))));
    _ = first[2999];
    first.Release(2999);
    Assert.That(TokenBuffer<Token<Kind>>.Pooled, Is.EqualTo(2));
    var next = new TokenBuffer<Token<Kind>>(new Source(string.Join(" ", Enumerable.Range(5000, 1500))));
    Assert.That(Enumerable.Range(0, 1500).All(index => next[index].Text == Text(5000 + index)), Is.True);
    Assert.That((TokenBuffer<Token<Kind>>.Pooled, next.Last.Text), Is.EqualTo((0, "6499")));
  });

  /// <summary>A released chunk keeps none of the tokens it held: they are collected with the parse.</summary>
  [Test]
  public void AReleasedChunk_KeepsNoToken() => OnAFreshThread(() => {
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (TokenBuffer<Token<Kind>> Buffer, WeakReference Token) Read() {
      var buffer = new TokenBuffer<Token<Kind>>(new Source(string.Join(" ", Enumerable.Range(0, 1025))));
      _ = buffer[1024];
      return (buffer, new WeakReference(buffer[1023]));
    }

    var (buffer, token) = Read();
    buffer.Release(1024);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    Assert.That((TokenBuffer<Token<Kind>>.Pooled, token.IsAlive, buffer[1024].Text), Is.EqualTo((1, false, "1024")));
  });

  /// <summary>
  /// A parse releases the tokens before the position it ends at: a sum over two chunks leaves the
  /// first; a failed parse, back at the start, keeps them all.
  /// </summary>
  [TestCase(700, true, 1)]
  [TestCase(1, false, 0)]
  public void Run_ReleasesTheTokensBeforeItsEnd(int terms, bool succeeds, int pooled) => OnAFreshThread(() => {
    var parser = new TestParser(succeeds ? string.Join(" + ", Enumerable.Repeat("1", terms)) : "+");
    var parsed = false;
    try {
      parser.Parse(parser.Sum, false);
      parsed = true;
    } catch (SyntaxErrorException) {
    }

    Assert.That((parsed, TokenBuffer<Token<Kind>>.Pooled), Is.EqualTo((succeeds, pooled)));
    Assert.That(parser.Buffer.Last.Text, Is.EqualTo(succeeds ? "" : "+"));
  });

}
