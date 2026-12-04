using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Syntax.Generator;

/// <summary>What a grammar is generated with.</summary>
/// <param name="GrammarName">The grammar's file name, for the header.</param>
/// <param name="Sha256">The SHA-256 of the grammar's text, for the header.</param>
/// <param name="ClassName">The class of the parser.</param>
public sealed record GeneratorOptions(string GrammarName, string Sha256, string ClassName) {

  /// <summary>The namespace; <c>@namespace</c> of the grammar where not given.</summary>
  public string? Namespace { get; init; }

  /// <summary>The profile the guards of a grammar with <c>@guards generate</c> are evaluated against.</summary>
  public GrammarProfile? Profile { get; init; }

}

/// <summary>
/// Turns a checked grammar into the generated half of a C# parser on <see cref="ParserBase{TToken, TKind}"/>,
/// shaped as pegen's C generator (<c>pegen/c_generator.py</c>, PSF-2.0) shapes its output: one method
/// per rule; artificial rules for groups (<c>_tmp_</c>), repetitions (<c>_loop0_</c>, <c>_loop1_</c>)
/// and gathers (<c>_gather_</c>), shared by structure; alternatives tried in order with the position
/// given back after each failure; the alternatives of an <c>invalid_*</c> rule only in the second pass;
/// memoization of the rules marked <c>(memo)</c>; seed growing for the leaders of left recursion; cuts,
/// lookaheads and forced items. Every rule call counts one level of nesting, as pegen's do.
/// </summary>
public sealed class ParserEmitter {

  private enum ArtificialKind { Tmp, Loop0, Loop1, Gather, Hook }

  private sealed record Method(string Name, string Type, Rhs Rhs, ArtificialKind? Kind, GrammarRule? Rule, string? HookName = null, string Parameters = "");

  private static readonly Regex _identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
  private static readonly Regex _construction = new(@"^new\s+([A-Za-z_][\w.]*(?:<[^()]*>)?)\s*[({]", RegexOptions.CultureInvariant);
  private static readonly Regex _cast = new(@"^\(\s*([A-Za-z_][\w.]*(?:<[^()]*>)?\??)\s*\)\s*[A-Za-z_@(""]", RegexOptions.CultureInvariant);

  private readonly ParserGrammar _grammar;
  private readonly GeneratorOptions _options;
  private readonly IReadOnlyDictionary<string, GrammarToken> _tokens;
  private readonly Dictionary<string, string> _literals = new(StringComparer.Ordinal);
  private readonly Dictionary<string, Method> _artificial = new(StringComparer.Ordinal);
  private readonly Dictionary<string, Method> _artificialByName = new(StringComparer.Ordinal);
  private readonly List<Method> _methods = [];
  private readonly Dictionary<string, int> _ruleIds = new(StringComparer.Ordinal);
  private readonly HashSet<string> _empty = new(StringComparer.Ordinal);
  private readonly HashSet<string> _read = new(StringComparer.Ordinal);
  private readonly HashSet<string> _keywords = new(StringComparer.Ordinal);
  private readonly HashSet<string> _softKeywords = new(StringComparer.Ordinal);
  private readonly string _tokenType;
  private readonly string _kindType;
  private readonly string _base;
  private readonly bool _literalsByText;
  private readonly string? _startChar;

  /// <summary>Whether a forced call of a rule whose one alternative cannot fail is inlined (<c>@inline_total</c>).</summary>
  private readonly bool _inlineTotal;

  /// <summary>Whether the parser counts no nesting (<c>@no_nesting_limit</c>): its rules enter and leave no level.</summary>
  private readonly bool _unnested;

  /// <summary>The rules' code without the statements that enter and leave a level.</summary>
  private static string Unnested(string bodies)
    => string.Join("\n", bodies.Split('\n').Where(line => line.Trim() is not ("this.EnterLevel();" or "this.LeaveRule();")));

  /// <summary>The method of the hand-written half that records a literal an attempt missed (<c>@missed_literal</c>): literals are then starts by their first character.</summary>
  private readonly string? _missedLiteral;
  private readonly (string Method, string Type)? _softKeyword;
  private readonly bool _generateGuards;
  private readonly string _enter;
  private readonly (string Expression, string Type) _dummy = ("Dummy", "object");
  private int _counter;
  private int _variables;

  /// <summary>The calls of a directly left-recursive rule at the start of its alternatives, while its body is emitted: each reads the value in hand.</summary>
  private readonly HashSet<GrammarItem> _leftCalls = new(ReferenceEqualityComparer.Instance);

  private ParserEmitter(ParserGrammar grammar, GeneratorOptions options) {
    this._grammar = grammar;
    this._options = options;
    this._tokens = GrammarTokens.Of(grammar);
    this._tokenType = grammar.Meta("token_type") ?? throw new GrammarException("the grammar names no token type: @token_type");
    this._kindType = grammar.Meta("token_kind") ?? throw new GrammarException("the grammar names no token kind: @token_kind");
    this._base = grammar.HasMeta("token_struct") ? "ValueParserBase" : "ParserBase";
    this._literalsByText = grammar.HasMeta("literals_by_text");
    this._startChar = grammar.Meta("start_char");
    this._missedLiteral = grammar.Meta("missed_literal");
    this._unnested = grammar.HasMeta("no_nesting_limit");
    this._inlineTotal = grammar.HasMeta("inline_total");
    if (this._unnested && grammar.Rules.Any(rule => rule.Memo || rule.LeftRecursive))
      throw new GrammarException("@no_nesting_limit: a grammar that memoizes a rule or has left recursion enters its rules with the state it records");
    foreach (var line in (grammar.Meta("literals") ?? "").Split('\n')) {
      var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
      if (words.Length == 0)
        continue;

      if (words.Length != 2)
        throw new GrammarException($"@literals: '{line.Trim()}' is not 'spelling Kind'");

      this._literals[words[0]] = words[1];
    }

    if (grammar.Meta("soft_keyword") is { } soft) {
      var words = soft.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
      if (words.Length != 2)
        throw new GrammarException($"@soft_keyword: '{soft}' is not 'Method Type'");

      this._softKeyword = (words[0], words[1]);
    }

    this._generateGuards = grammar.Meta("guards") == "generate";
    if (grammar.Meta("dummy") is { } dummy) {
      var words = dummy.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
      if (words.Length != 2)
        throw new GrammarException($"@dummy: '{dummy}' is not 'Expression Type'");

      this._dummy = (words[0], words[1]);
    }

    if (this._generateGuards && options.Profile is null)
      throw new GrammarException("the grammar's guards are evaluated at generation (@guards generate): give a profile");

    var id = 0;
    foreach (var rule in grammar.Rules)
      this._ruleIds[rule.Name] = id++;

    // The state a rule entered with is read only where a result is memoized: a grammar that memoizes
    // nothing enters its rules counting the level alone.
    this._enter = grammar.Rules.Any(rule => rule.Memo || rule.LeftRecursive) ? "this.EnterRule();" : "this.EnterLevel();";

    // The rules whose value is read - by a start rule's caller, an action, or a caller that passes it
    // on as its own value and is read itself - to a fixed point.
    this._read.UnionWith(StartRules(grammar));
    for (var changed = true; changed;) {
      var before = this._read.Count;
      foreach (var rule in grammar.Rules)
        foreach (var alt in rule.Rhs.Alts)
          this.MarkRead(alt, this._read.Contains(rule.Name));

      changed = this._read.Count != before;
    }

    // The rules that may match without consuming a token, to a fixed point.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var rule in grammar.Rules)
        if (!this._empty.Contains(rule.Name) && this.MayBeEmpty(rule.Rhs) && this._empty.Add(rule.Name))
          changed = true;
    }
  }

  /// <summary>
  /// Whether an item may match without consuming a token: a lookahead, a predicate, a cut, an optional item
  /// and a loop of none or more do; a token or a literal does not, but a token declared <c>NAME ~ Method Type</c>.
  /// </summary>
  private bool MayBeEmpty(GrammarItem item) => item switch {
    NamedItem named => this.MayBeEmpty(named.Item),
    NameLeaf leaf when this._grammar.Rules.Contains(leaf.Value) => this._empty.Contains(leaf.Value),
    NameLeaf leaf => this._tokens.TryGetValue(leaf.Value, out var token) && !token.Consumes,
    StringLeaf => false,
    Group group => this.MayBeEmpty(group.Rhs),
    Rhs rhs => rhs.Alts.Any(this.MayBeEmpty),
    Alt alt => alt.Items.All(this.MayBeEmpty),
    Repeat { Minimum: > 0 } repeat => this.MayBeEmpty(repeat.Node),
    Gather gather => this.MayBeEmpty(gather.Node),
    Forced forced => this.MayBeEmpty(forced.Node),
    Hook hook => this.MayBeEmpty(hook.Node),
    _ => true
  };

  private static IReadOnlyList<string> StartRules(ParserGrammar grammar) => grammar.Words("start") is { Count: > 0 } named ? named : ["start"];

  /// <summary>
  /// Marks the rules an alternative reads the value of: a named item's, which its action may read, and
  /// the one value of an alternative without action where the method's own value is read. A lookahead
  /// reads none; a loop, a gather, a hook and a group of its own are taken as reading theirs.
  /// </summary>
  private void MarkRead(Alt alt, bool methodRead) {
    var values = ValueItems(alt).ToList();
    foreach (var item in alt.Items)
      this.MarkRead(item.Item, item.Name is not null || (methodRead && alt.Action is null && values.Count == 1 && values[0] == item));
  }

  private void MarkRead(GrammarItem item, bool read) {
    switch (item) {
      case NameLeaf leaf when read && this._grammar.Rules.Contains(leaf.Value):
        this._read.Add(leaf.Value);
        break;
      case Lookahead lookahead:
        this.MarkRead(lookahead.Node, false);
        break;
      case Forced forced:
        this.MarkRead(forced.Node, read);
        break;
      case Opt opt:
        this.MarkRead(opt.Node, read);
        break;
      case Group { Rhs.CanBeInlined: true } group:
        this.MarkRead(group.Rhs.Alts[0].Items[0].Item, read);
        break;
      case Group group:
        foreach (var alt in group.Rhs.Alts)
          this.MarkRead(alt, true);

        break;
      case Repeat repeat:
        this.MarkRead(repeat.Node, true);
        break;
      case Gather gather:
        this.MarkRead(gather.Node, true);
        break;
      case Hook hook:
        this.MarkRead(hook.Node, true);
        break;
    }
  }

  // ---------------------------------------------------------------------------------------------
  // First tokens

  /// <summary>
  /// The kinds and the texts a match of an item must start with - its first token is of one of the
  /// kinds or spelled as one of the texts - or the characters, where a method reads its first token
  /// and declares them, and the levels of nesting an attempt that fails at its first token enters: a
  /// rule call is one, and the attempt tries every alternative of each rule it calls. Under
  /// <c>@missed_literal</c>, <see cref="Miss"/> is what a failed attempt leaves behind: the statements
  /// that record the last literal it would have missed, in the hooks it would have missed it in.
  /// </summary>
  private sealed record Start(SortedSet<string> Kinds, SortedSet<string> Texts, SortedSet<char> Chars, int Depth, string? Miss = null) {

    public Start(string? kind, string? text) : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal), [], 0) {
      if (kind is not null)
        this.Kinds.Add(kind);
      if (text is not null)
        this.Texts.Add(text);
    }

    public Start(IEnumerable<char> chars) : this(null, null) => this.Chars.UnionWith(chars);

  }

  /// <summary>The most kinds and texts an alternative is dispatched on; past it the test costs more than the call it saves.</summary>
  private const int MaxDispatchTokens = 32;

  private const string ReadOnlyList = "IReadOnlyList<";

  /// <summary>The list type of a loop: a read-only list for one of zero or more under <c>@readonly_loops</c>, which then gives the empty array where nothing matches; otherwise a list.</summary>
  private string RepeatType(Repeat repeat)
    => repeat.Minimum == 0 && this._grammar.HasMeta("readonly_loops") ? $"{ReadOnlyList}{this.TypeOf(repeat.Node)}>" : $"List<{this.TypeOf(repeat.Node)}>";

  /// <summary>The element type of a loop's list type.</summary>
  private static string ListElement(string type) {
    var open = type.IndexOf('<');
    return type.Substring(open + 1, type.Length - open - 2);
  }

  /// <summary>The most characters an alternative is dispatched on.</summary>
  private const int MaxDispatchChars = 64;

  private static string CharLiteral(char c) => c switch {
    '\'' => @"'\''",
    '\\' => @"'\\'",
    _ => $"'{c}'"
  };

  private readonly Dictionary<string, Start?> _ruleStarts = new(StringComparer.Ordinal);

  /// <summary>
  /// The start of a rule: <see langword="null"/> where it is not known - a left-recursive rule, or one
  /// with an alternative whose start is not known - or not to be trusted: a memoized rule, whose entry may stand for a token another mode of a
  /// modeful source read at the position.
  /// </summary>
  private Start? RuleStart(string name) {
    if (this._ruleStarts.TryGetValue(name, out var known))
      return known;

    // A rule that reaches itself through the items this follows is on a cycle of the checker's first
    // graph, and so left-recursive: the recursion ends there.
    var rule = this._grammar.Rules[name];
    var start = rule.LeftRecursive || rule.Memo ? null : this.RhsStart(rule.Rhs, 1);
    this._ruleStarts[name] = start;
    return start;
  }

  /// <summary>The start of a choice tried in a method of its own, which enters <paramref name="levels"/> levels.</summary>
  private Start? RhsStart(Rhs rhs, int levels) {
    var union = new Start(null, null);
    var depth = 0;
    string? miss = null;
    foreach (var alt in rhs.Alts) {
      if (this.AltStart(alt) is not { } start)
        return null;

      union.Kinds.UnionWith(start.Kinds);
      union.Texts.UnionWith(start.Texts);
      union.Chars.UnionWith(start.Chars);
      depth = Math.Max(depth, start.Depth);
      // The alternatives are tried in order, each failing at its first token: the last literal missed stays.
      miss = start.Miss ?? miss;
    }

    return union with { Depth = depth + levels, Miss = miss };
  }

  /// <summary>
  /// The start of an alternative: its first item's, where that item must consume a token of a kind the
  /// grammar names, or a keyword or an operator of a grammar that declares <c>@literals_by_text</c>
  /// (its hand-written half matches them by their text alone). An alternative of the second pass, with guards, or whose first item may match
  /// nothing, run a hook or a predicate, or throw, has none: it is always tried.
  /// </summary>
  private Start? AltStart(Alt alt) => alt.IsInvalid || alt.Guards.Count > 0 || alt.Items.Count == 0 ? null : this.ItemStart(alt.Items[0].Item);

  private Start? ItemStart(GrammarItem item) {
    switch (item) {
      case NameLeaf leaf when this._grammar.Rules.Contains(leaf.Value):
        return this.RuleStart(leaf.Value);
      case NameLeaf leaf when this._tokens.TryGetValue(leaf.Value, out var token) && token is { Method: null, Kind: { } tokenKind }:
        return new(tokenKind, null);
      case NameLeaf leaf when this._startChar is not null && this._tokens.TryGetValue(leaf.Value, out var token) && token is { Method: not null, Starts: { } chars }:
        return new(chars);
      case StringLeaf literal when this._literals.TryGetValue(literal.Text, out var kind):
        return new(kind, null);
      case StringLeaf { Kind: not LiteralKind.SoftKeyword } literal when this._literalsByText:
        return new(null, literal.Text);
      // A literal starts with its first character; skipped, it records the miss its attempt would have.
      case StringLeaf { Kind: not LiteralKind.SoftKeyword, Text.Length: > 0 } literal when this._missedLiteral is not null && this._startChar is not null:
        return new Start([literal.Text[0]]) with { Miss = $"this.{this._missedLiteral}({Quote(literal.Text)});" };
      case Group group:
        return this.ItemStart(group.Rhs);
      // The choice of an optional item in brackets, as a group's.
      case Rhs rhs:
        return rhs.CanBeInlined ? this.ItemStart(rhs.Alts[0].Items[0].Item) : this.RhsStart(rhs, 1);
      case Repeat { Minimum: > 0 } repeat when this.ItemStart(repeat.Node) is { } element:
        return element with { Depth = element.Depth + 1 };
      case Gather gather when this.ItemStart(gather.Node) is { } element:
        return element with { Depth = element.Depth + 1 };
      // A hook may change how the next token reads (a mode of the lexer), but not the characters it starts with.
      case Hook hook when this.ItemStart(hook.Node) is { Kinds.Count: 0, Texts.Count: 0 } inner:
        return inner.Miss is { } miss ? inner with { Miss = $"this.Enter{GrammarText.Pascal(hook.Name)}();\n{miss}\nthis.Leave{GrammarText.Pascal(hook.Name)}();" } : inner;
      default:
        return null;
    }
  }

  /// <summary>
  /// The test an alternative is dispatched on: true where the next token may start it, or where an
  /// attempt would nest past the limit and must raise that error; otherwise the attempt's failure is
  /// recorded and the alternative is not tried. An alternative whose first item is a token reads that
  /// token at once, and one whose start is not known is always tried: both have none.
  /// </summary>
  private string? Dispatch(Alt alt) {
    // A token read through a hook is tested too: the test saves the hook's call.
    if (this.AltStart(alt) is not { } start || (start.Depth == 0 && alt.Items[0].Item is not Hook))
      return null;

    return this.StartTest(start, "_mark");
  }

  /// <summary>
  /// The test of an optional item or a loop of none or more at the position: true where the next token
  /// may start its item, which is then called; otherwise what the call's failure would record is
  /// recorded, and the item gives nothing. <see langword="null"/> where it is always called: its start is
  /// not known, or it is a token read at once.
  /// </summary>
  private string? ItemTest(GrammarItem node) {
    if (this.ItemStart(node) is not { } start || (start.Depth == 0 && node is not Hook))
      return null;

    return this.StartTest(start, "this.Mark");
  }

  /// <summary>The test of a start at the position <paramref name="mark"/> names; <see langword="null"/> where it has too many kinds, texts or characters.</summary>
  private string? StartTest(Start start, string mark) {
    if (start.Kinds.Count + start.Texts.Count > MaxDispatchTokens || start.Chars.Count > MaxDispatchChars)
      return null;

    // Each test reads without a branch: a branch per kind, text or character would be one more the
    // parser's tests must reach, at every place it tests.
    var token = $"this.ReadAt({mark})";
    var tests = new List<string>();
    if (start.Kinds.Count > 0)
      tests.Add(start.Kinds.Count == 1 ? $"{token}.Kind == {this._kindType}.{start.Kinds.Min}"
        : $"{this.StartSet("bool[]", "KindSet(" + string.Join(", ", start.Kinds.Select(kind => $"{this._kindType}.{kind}")) + ")")}[(int){token}.Kind]");
    if (start.Texts.Count > 0)
      tests.Add(start.Texts.Count == 1 ? $"{token}.Text == {Quote(start.Texts.Min!)}"
        : $"{this.StartSet("global::System.Collections.Frozen.FrozenSet<string>", "global::System.Collections.Frozen.FrozenSet.ToFrozenSet(new[] { " + string.Join(", ", start.Texts.Select(Quote)) + " }, global::System.StringComparer.Ordinal)")}.Contains({token}.Text)");
    if (start.Chars.Count > 0)
      tests.Add(start.Chars.Count == 1 ? $"this.{this._startChar}() == {CharLiteral(start.Chars.Min)}"
        : $"{this.StartSet("global::System.Buffers.SearchValues<char>", "global::System.Buffers.SearchValues.Create(" + Quote(new string([.. start.Chars])) + ")")}.Contains(this.{this._startChar}())");

    // A token read and a character read are pure: both are read, which takes no branch either.
    var started = string.Join(" | ", tests);
    var depth = start.Depth.ToString(CultureInfo.InvariantCulture);
    return start.Miss is null ? $"this.Start({started}, {mark}, {depth})" : $"this.{this.MissMethod(start.Miss)}({started}, {mark}, {depth})";
  }

  private readonly Dictionary<string, (string Name, string Type)> _sets = new(StringComparer.Ordinal);

  /// <summary>The static field that holds a set of starts: one per set, emitted with the rules.</summary>
  private string StartSet(string type, string initializer) {
    if (!this._sets.TryGetValue(initializer, out var set))
      this._sets[initializer] = set = ($"_starts_{this._sets.Count + 1}", type);

    return set.Name;
  }

  private readonly Dictionary<string, string> _misses = new(StringComparer.Ordinal);

  /// <summary>The read of a literal that is a start by its first character (<c>@missed_literal</c>), checked as a token method's is; otherwise the read.</summary>
  private string StartedLiteral(StringLeaf literal, string read)
    => this._missedLiteral is not null && this._startChar is not null && literal.Text.Length > 0
      ? $"this.StartedAt(this.Mark, {Quote(literal.Text.Substring(0, 1))}, {Quote("'" + literal.Text + "'")}, {read})"
      : read;

  /// <summary>The method that tests a start and records what a skipped attempt would have missed: one per miss, emitted with the rules.</summary>
  private string MissMethod(string statements) {
    if (!this._misses.TryGetValue(statements, out var name))
      this._misses[statements] = name = $"_miss_{this._misses.Count + 1}";

    return name;
  }

  /// <summary>Generates the C# of a grammar that <see cref="GrammarChecker.Check"/> found valid.</summary>
  /// <param name="grammar">The checked grammar.</param>
  /// <param name="options">The names and the profile.</param>
  /// <exception cref="GrammarException">The grammar lacks a meta the C# needs, or uses an item no C# can be made of.</exception>
  public static string Emit(ParserGrammar grammar, GeneratorOptions options) {
    ArgumentNullException.ThrowIfNull(grammar);
    ArgumentNullException.ThrowIfNull(options);
    return new ParserEmitter(grammar, options).Emit();
  }

  private string Emit() {
    var ns = this._options.Namespace ?? this._grammar.Meta("namespace") ?? throw new GrammarException("the grammar names no namespace: @namespace or --namespace");
    var name = this._options.ClassName;
    var starts = StartRules(this._grammar);
    foreach (var rule in this._grammar.Rules)
      this._methods.Add(new(RuleMethod(rule.Name), RuleType(rule), this.Guarded(rule.Rhs), null, rule));

    var bodies = new StringBuilder();
    for (var i = 0; i < this._methods.Count; i++)
      this.EmitMethod(bodies, this._methods[i]);

    var hasInvalid = this._grammar.Rules.Any(rule => rule.Name.StartsWith("invalid_", StringComparison.Ordinal));
    var text = new StringBuilder();
    text.Append("// <auto-generated>\n");
    text.Append(CultureInfo.InvariantCulture, $"// Generated by polypiler-tooling grammar generate from {this._options.GrammarName}; edit the grammar, not this file.\n");
    text.Append(CultureInfo.InvariantCulture, $"// grammar sha256: {this._options.Sha256}\n");
    if (this._options.Profile is { } profile && this._generateGuards)
      text.Append(CultureInfo.InvariantCulture, $"// profile: {string.Join(" ", profile.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"))}\n");

    text.Append("// </auto-generated>\n");
    text.Append("#nullable enable\n");
    var usings = new SortedSet<string>(StringComparer.Ordinal) { "System.Collections.Generic", "Polypiler.Core.Syntax" };
    usings.UnionWith(this._grammar.Words("using"));
    foreach (var item in usings)
      text.Append(CultureInfo.InvariantCulture, $"using {item};\n");

    text.Append(CultureInfo.InvariantCulture, $"\nnamespace {ns};\n\n");
    text.Append(CultureInfo.InvariantCulture, $"partial class {name} : {this._base}<{this._tokenType}, {this._kindType}> {{\n\n");
    text.Append("  /// <summary>The keywords of the grammar: its literals in single quotes that are identifiers.</summary>\n");
    text.Append(CultureInfo.InvariantCulture, $"  public static IReadOnlyList<string> Keywords {{ get; }} = [{string.Join(", ", this._keywords.Order(StringComparer.Ordinal).Select(Quote))}];\n\n");
    text.Append("  /// <summary>The soft keywords of the grammar: its literals in double quotes that are identifiers.</summary>\n");
    text.Append(CultureInfo.InvariantCulture, $"  public static IReadOnlyList<string> SoftKeywords {{ get; }} = [{string.Join(", ", this._softKeywords.Order(StringComparer.Ordinal).Select(Quote))}];\n");
    foreach (var start in starts) {
      var rule = this._grammar.Rules[start];
      text.Append(CultureInfo.InvariantCulture, $"\n  /// <summary>Parses with the start rule <c>{start}</c>; throws the syntax error where the source does not parse.</summary>\n");
      text.Append(CultureInfo.InvariantCulture, $"  public {RuleType(rule)} Parse{GrammarText.Pascal(start)}() => this.Run(this.{RuleMethod(start)}, {(hasInvalid ? "true" : "false")});\n");
    }

    text.Append("\n  /// <summary>\n");
    text.Append("  /// The token of a kind, consumed; null where another is next. The expectation of the runtime over\n");
    text.Append("  /// the grammar's own token type, so that its kind is read without an interface call.\n");
    text.Append("  /// </summary>\n");
    text.Append(CultureInfo.InvariantCulture, $"  private new {this._tokenType}? Expect({this._kindType} kind) {{\n");
    text.Append("    var mark = this.Mark;\n    var token = this.ReadAt(mark);\n    if (token.Kind != kind) {\n      this.FailAt(mark);\n      return null;\n    }\n\n");
    text.Append("    this.Mark = mark + 1;\n    return token;\n  }\n");
    if (this._grammar.Meta("unexplained") is { } unexplained) {
      text.Append("\n  /// <inheritdoc />\n");
      text.Append(CultureInfo.InvariantCulture, $"  protected override string UnexplainedMessage({this._tokenType} token) => {Quote(unexplained)}.Replace(\"{{token}}\", token.Text, System.StringComparison.Ordinal);\n");
    }

    if (this._startChar is { } next && (this._missedLiteral is not null || this._tokens.Values.Any(token => token is { Method: not null, Starts: not null }))) {
      text.Append("\n  /// <summary>\n");
      text.Append("  /// What a token method that declares its first characters read, checked where the parse checks\n");
      text.Append("  /// them: the next character at the mark it read from must be one it declares.\n");
      text.Append("  /// </summary>\n");
      text.Append("  private T StartedAt<T>(int mark, string starts, string name, T value) {\n");
      text.Append("    if (this.ChecksStart(value)) {\n      var end = this.Mark;\n      this.Mark = mark;\n");
      text.Append(CultureInfo.InvariantCulture, $"      var first = this.{next}();\n");
      text.Append("      this.Mark = end;\n      Started(first, starts, name);\n    }\n\n    return value;\n  }\n");
    }

    text.Append(this._unnested ? Unnested(bodies.ToString()) : bodies.ToString());
    foreach (var (statements, method) in this._misses) {
      text.Append(CultureInfo.InvariantCulture, $"\n  // The test of a start whose skipped attempt records the literal it would have missed.\n  private bool {method}(bool started, int mark, int depth) {{\n");
      text.Append("    if (this.Start(started, mark, depth))\n      return true;\n\n");
      text.Append(Indent(statements, 4));
      text.Append("    return false;\n  }\n");
    }

    foreach (var (initializer, (field, type)) in this._sets)
      text.Append(CultureInfo.InvariantCulture, $"\n  private static readonly {type} {field} = {initializer};\n");

    text.Append("}\n");
    return text.ToString();
  }

  // ---------------------------------------------------------------------------------------------
  // Guards evaluated at generation

  private Rhs Guarded(Rhs rhs) {
    if (!this._generateGuards)
      return rhs;

    var alts = new List<Alt>();
    foreach (var alt in rhs.Alts) {
      var failed = alt.Guards.Where(guard => !this._options.Profile!.Satisfies(guard.Axis, guard.Operator, guard.Value)).ToList();
      if (failed.Any(guard => guard.Message is null))
        continue;

      var items = alt.Items.Select(item => new NamedItem(item.Name, this.GuardedItem(item.Item), item.Type)).ToList();
      var action = failed.Count > 0 ? $"throw this.GuardFailed({Quote(failed[0].Message!)})" : alt.Action;
      alts.Add(new(items, action, alt.Line));
    }

    return new(alts);
  }

  private GrammarItem GuardedItem(GrammarItem item) => item switch {
    Group group => new Group(this.Guarded(group.Rhs)),
    Rhs rhs => this.Guarded(rhs),
    Opt opt => new Opt(this.GuardedItem(opt.Node)),
    Repeat repeat => new Repeat(this.GuardedItem(repeat.Node), repeat.Minimum),
    Gather gather => new Gather(this.GuardedItem(gather.Separator), this.GuardedItem(gather.Node)),
    Lookahead lookahead => new Lookahead(this.GuardedItem(lookahead.Node), lookahead.Positive),
    Forced forced => new Forced(this.GuardedItem(forced.Node)),
    Hook hook => new Hook(hook.Name, this.GuardedItem(hook.Node)),
    _ => item
  };

  // ---------------------------------------------------------------------------------------------
  // Types

  private static string RuleMethod(string name) => name + "_rule";

  private static string RuleType(GrammarRule rule) => rule.Type ?? "object";

  private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
    .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal) + "\"";

  /// <summary>The C# type of an item's value; <c>object</c> for what carries none (cuts, and lookaheads and predicates, which no value is asked of).</summary>
  private string TypeOf(GrammarItem item) => item switch {
    NamedItem named => named.Type ?? this.TypeOf(named.Item),
    NameLeaf leaf when this._grammar.Rules.TryGet(leaf.Value, out var rule) => RuleType(rule),
    NameLeaf leaf => this._tokens.TryGetValue(leaf.Value, out var token) && token.Method is not null ? token.Type ?? this._tokenType : this._tokenType,
    StringLeaf { Kind: LiteralKind.SoftKeyword } when this._softKeyword is { } soft => soft.Type,
    StringLeaf => this._tokenType,
    Group group => this.ChoiceType(group.Rhs),
    Rhs rhs => this.ChoiceType(rhs),
    Opt opt => this.TypeOf(opt.Node),
    Repeat repeat => this.RepeatType(repeat),
    Gather gather => $"List<{this.TypeOf(gather.Node)}>",
    Forced forced => this.TypeOf(forced.Node),
    Hook hook => this.TypeOf(hook.Node),
    _ => "object"
  };

  private string ChoiceType(Rhs rhs) {
    if (rhs.CanBeInlined)
      return this.TypeOf(rhs.Alts[0].Items[0].Item);

    var types = rhs.Alts.Select(this.AltType).Distinct(StringComparer.Ordinal).ToList();
    return types.Count == 1 ? types[0] : "object";
  }

  private string AltType(Alt alt) {
    if (alt.Action is { } action) {
      if (_identifier.IsMatch(action) && alt.Items.FirstOrDefault(item => item.Name == action) is { } named)
        return this.TypeOf(named);

      var construction = _construction.Match(action);
      if (construction.Success)
        return construction.Groups[1].Value;

      var cast = _cast.Match(action);
      return cast.Success ? cast.Groups[1].Value.TrimEnd('?') : "object";
    }

    var values = ValueItems(alt).ToList();
    return values.Count == 1 ? this.TypeOf(values[0]) : "object";
  }

  /// <summary>The items that carry a value into the default action, as pegen's local variables do: all but lookaheads and predicates.</summary>
  private static IEnumerable<NamedItem> ValueItems(Alt alt) => alt.Items.Where(item => item.Item is not (Lookahead or Predicate));

  // ---------------------------------------------------------------------------------------------
  // Artificial rules

  private string Artificial(ArtificialKind kind, GrammarItem node, Func<(Rhs Rhs, string Type)> make, string? hook = null) {
    var key = $"{kind}:{hook}:{Describe(node)}";
    if (this._artificial.TryGetValue(key, out var existing))
      return existing.Name;

    this._counter++;
    var prefix = kind switch {
      ArtificialKind.Tmp => "_tmp_",
      ArtificialKind.Loop0 => "_loop0_",
      ArtificialKind.Loop1 => "_loop1_",
      ArtificialKind.Gather => "_gather_",
      _ => "_hook_"
    };
    var (rhs, type) = make();
    var method = new Method(prefix + this._counter.ToString(CultureInfo.InvariantCulture), type, rhs, kind, null, hook);
    this._artificial[key] = method;
    this._artificialByName[method.Name] = method;
    this._methods.Add(method);
    return method.Name;
  }

  /// <summary>An item with its actions and guards, so that two groups that differ only in their actions are two rules.</summary>
  private static string Describe(GrammarItem item) => item switch {
    Rhs rhs => string.Join(" | ", rhs.Alts.Select(Describe)),
    Alt alt => string.Join(" ", alt.Guards) + " " + string.Join(" ", alt.Items.Select(Describe)) + (alt.Action is null ? "" : " { " + alt.Action + " }"),
    NamedItem named => (named.Name is null ? "" : named.Name + (named.Type is null ? "" : "[" + named.Type + "]") + "=") + Describe(named.Item),
    Group group => "(" + Describe(group.Rhs) + ")",
    Opt opt => "[" + Describe(opt.Node) + "]",
    Repeat repeat => "(" + Describe(repeat.Node) + ")" + (repeat.Minimum == 0 ? "*" : "+"),
    Gather gather => Describe(gather.Separator) + "." + Describe(gather.Node) + "+",
    Lookahead lookahead => (lookahead.Positive ? "&" : "!") + Describe(lookahead.Node),
    Forced forced => "&&" + Describe(forced.Node),
    Hook hook => hook.Name + "(" + Describe(hook.Node) + ")",
    _ => item.ToString()!
  };

  private string ChoiceCall(Rhs rhs) {
    if (rhs.CanBeInlined)
      return this.Call(rhs.Alts[0].Items[0].Item);

    var name = this.Artificial(ArtificialKind.Tmp, rhs, () => (rhs, this.ChoiceType(rhs)));
    return $"this.{name}()";
  }

  /// <summary>An expression for the value of an item: its result, <see langword="null"/> where it does not match.</summary>
  private string Call(GrammarItem item) {
    switch (item) {
      case NameLeaf when this._leftCalls.Contains(item):
        return "this.Left(_left, _leftEnd)";
      case NameLeaf leaf when this._grammar.Rules.Contains(leaf.Value):
        return $"this.{RuleMethod(leaf.Value)}()";
      case NameLeaf leaf when this._artificialByName.ContainsKey(leaf.Value):
        return $"this.{leaf.Value}()";
      case NameLeaf leaf:
        if (this._tokens.TryGetValue(leaf.Value, out var token)) {
          if (token.Method is not null)
            return this._startChar is not null && token.Starts is { } starts
              ? $"this.StartedAt(this.Mark, {Quote(starts)}, {Quote(token.Name)}, this.{token.Method}())"
              : $"this.{token.Method}()";

          return $"this.Expect({this._kindType}.{token.Kind})";
        }

        throw new GrammarException($"token '{leaf.Value}' at line {leaf.Line} is not in the @tokens table");
      case StringLeaf literal:
        if (this._literals.TryGetValue(literal.Text, out var kind))
          return $"this.Expect({this._kindType}.{kind})";

        switch (literal.Kind) {
          case LiteralKind.Keyword:
            this._keywords.Add(literal.Text);
            return this.StartedLiteral(literal, $"this.ExpectKeyword({Quote(literal.Text)})");
          case LiteralKind.SoftKeyword:
            this._softKeywords.Add(literal.Text);
            return this._softKeyword is { } soft ? $"this.{soft.Method}({Quote(literal.Text)})" : $"this.ExpectSoftKeyword({Quote(literal.Text)})";
          default:
            return this.StartedLiteral(literal, $"this.ExpectOperator({Quote(literal.Text)})");
        }
      case Group group:
        return this.ChoiceCall(group.Rhs);
      case Rhs rhs:
        return this.ChoiceCall(rhs);
      case Opt opt:
        return this.Call(opt.Node);
      case Repeat repeat: {
        var type = this.TypeOf(repeat.Node);
        var kindOf = repeat.Minimum == 0 ? ArtificialKind.Loop0 : ArtificialKind.Loop1;
        var name = this.Artificial(kindOf, repeat, () => (new Rhs([new Alt([new NamedItem(null, repeat.Node)], null, 0)]), this.RepeatType(repeat)));
        return $"this.{name}()";
      }
      case Gather gather: {
        var type = this.TypeOf(gather.Node);
        var name = this.Artificial(ArtificialKind.Gather, gather, () => {
          var rest = this.Artificial(ArtificialKind.Loop0, new Group(new Rhs([new Alt([new NamedItem(null, gather.Separator), new NamedItem("elem", gather.Node)], "elem", 0)])),
            () => (new Rhs([new Alt([new NamedItem(null, gather.Separator), new NamedItem("elem", gather.Node)], "elem", 0)]), $"List<{type}>"));
          return (new Rhs([new Alt([new NamedItem("elem", gather.Node), new NamedItem("seq", new NameLeaf(rest, 0))], null, 0)]), $"List<{type}>");
        });
        return $"this.{name}()";
      }
      case Forced { Node: StringLeaf literal }:
        return $"this.Forced({this.Call(literal)}, {Quote(literal.Text)})";
      case Forced forced:
        return $"this.ForcedResult({this.Call(forced.Node)}, {Quote(((Group)forced.Node).Rhs.ToString())})";
      case Hook hook: {
        var name = this.Artificial(ArtificialKind.Hook, hook.Node, () => (new Rhs([new Alt([new NamedItem(null, hook.Node)], null, 0)]), this.TypeOf(hook.Node)), hook.Name);
        return $"this.{name}()";
      }
      default:
        throw new GrammarException($"'{item}' has no value");
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Methods

  private void EmitMethod(StringBuilder text, Method method) {
    var rule = method.Rule;
    text.Append(CultureInfo.InvariantCulture, $"\n  // {(rule is null ? method.Name + ": " + method.Rhs : rule.ToString())}\n");
    if (method.Kind == ArtificialKind.Hook) {
      var hook = GrammarText.Pascal(method.HookName!);
      text.Append(CultureInfo.InvariantCulture, $"  private {method.Type}? {method.Name}() {{\n");
      text.Append(CultureInfo.InvariantCulture, $"    this.Enter{hook}();\n");
      text.Append(CultureInfo.InvariantCulture, $"    var _res = {this.Call(method.Rhs.Alts[0].Items[0].Item)};\n");
      text.Append(CultureInfo.InvariantCulture, $"    this.Leave{hook}();\n");
      text.Append("    return _res;\n  }\n");
      return;
    }

    if (rule is { LeftRecursive: true, Leader: true }) {
      var id = this._ruleIds[rule.Name];
      text.Append(CultureInfo.InvariantCulture, $"  private {method.Type}? {method.Name}() {{\n");
      text.Append(CultureInfo.InvariantCulture, $"    {this._enter}\n");
      text.Append(CultureInfo.InvariantCulture, $"    if (this.IsMemoized({id}, out {method.Type}? _res)) {{\n      this.LeaveRule();\n      return _res;\n    }}\n\n");
      // A rule whose recursion is direct hands its body the value grown so far, which the body's
      // alternatives take at their start where the call of the rule would read it from the memo.
      var direct = rule.Direct && !this._grammar.HasMeta("state");
      text.Append("    var _mark = this.Mark;\n    var _resmark = this.Mark;\n    while (true) {\n");
      text.Append(CultureInfo.InvariantCulture, $"      this.InsertMemo({id}, _mark, _res);\n      this.Mark = _mark;\n      var _raw = this.{rule.Name}_raw({(direct ? "_res, _resmark" : "")});\n");
      text.Append("      if (_raw is null || this.Mark <= _resmark)\n        break;\n\n      _resmark = this.Mark;\n      _res = _raw;\n    }\n\n");
      text.Append("    this.Mark = _resmark;\n    this.LeaveRule();\n    return _res;\n  }\n\n");
      if (direct) {
        foreach (var alt in method.Rhs.Alts)
          if (alt.Items.Count > 0 && alt.Items[0].Item is NameLeaf { Value: var first } call && first == rule.Name)
            this._leftCalls.Add(call);
      }

      this.EmitBody(text, method with { Name = rule.Name + "_raw", Parameters = direct ? $"{method.Type}? _left, int _leftEnd" : "" }, false);
      this._leftCalls.Clear();
      return;
    }

    if (method.Kind is ArtificialKind.Loop0 or ArtificialKind.Loop1)
      this.EmitLoop(text, method);
    else
      this.EmitBody(text, method, rule is { Memo: true, LeftRecursive: false });
  }

  private void EmitBody(StringBuilder text, Method method, bool memo) {
    var withoutInvalid = method.Rule?.Name.EndsWith("without_invalid", StringComparison.Ordinal) == true;
    var cleanup = withoutInvalid ? "this.CallInvalidRules = _prevInvalid;\n" : "";
    text.Append(CultureInfo.InvariantCulture, $"  private {method.Type}? {method.Name}({method.Parameters}) {{\n");
    text.Append(CultureInfo.InvariantCulture, $"    {this._enter}\n");
    if (withoutInvalid)
      text.Append("    var _prevInvalid = this.CallInvalidRules;\n    this.CallInvalidRules = false;\n");

    var id = method.Rule is null ? -1 : this._ruleIds[method.Rule.Name];
    if (memo)
      text.Append(CultureInfo.InvariantCulture, $"    if (this.IsMemoized({id}, out {method.Type}? _memo)) {{\n{Indent(cleanup, 6)}      this.LeaveRule();\n      return _memo;\n    }}\n\n");

    text.Append(CultureInfo.InvariantCulture, $"    {method.Type}? _res;\n");
    text.Append("    var _mark = this.Mark;\n");
    var jumps = false;
    foreach (var alt in method.Rhs.Alts) {
      if (this.EmitTotalAlt(text, alt, method) is { } throws) {
        // The alternative cannot fail: nothing after it is tried, and the rule does not fail.
        if (throws && !jumps) {
          text.Append("  }\n");
          return;
        }

        text.Append(jumps ? "  done:\n" : "");
        this.EmitEnd(text, memo, id, cleanup);
        return;
      }

      jumps |= this.EmitAlt(text, alt, method, cleanup);
    }

    text.Append(jumps ? "    _res = null;\n  done:\n" : "    _res = null;\n");
    this.EmitEnd(text, memo, id, cleanup);
  }

  private void EmitEnd(StringBuilder text, bool memo, int id, string cleanup) {
    if (memo)
      text.Append(CultureInfo.InvariantCulture, $"    this.InsertMemo({id}, _mark, _res);\n");

    text.Append(Indent(cleanup, 4));
    text.Append("    this.LeaveRule();\n    return _res;\n  }\n");
  }

  private const string ConditionSeparator = "\n        && ";

  private static readonly Regex _total = new(@"^(?<call>.+) is var (?<name>\w+)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);

  /// <summary>
  /// Emits an alternative none of whose items can fail - forced items, loops of none or more,
  /// optional items - as statements, without the test that would never be false;
  /// <see langword="null"/> where it can fail, and then nothing is emitted. Otherwise whether it throws.
  /// </summary>
  private bool? EmitTotalAlt(StringBuilder text, Alt alt, Method method) {
    if (alt.IsInvalid || alt.Guards.Count > 0 || alt.Items.Count == 0)
      return null;

    var (condition, value, _) = this.Alternative(alt, method);
    var parts = condition.Split(ConditionSeparator);
    var matches = parts.Select(part => _total.Match(part)).ToList();
    if (matches.Any(match => !match.Success))
      return null;

    text.Append(CultureInfo.InvariantCulture, $"    {{ // {alt.ToString().Replace('\n', ' ')}\n");
    foreach (var match in matches)
      this.EmitTotalItem(text, "      ", match.Groups["name"].Value, match.Groups["call"].Value, 0);

    var throws = value.StartsWith("throw ", StringComparison.Ordinal);
    if (throws)
      text.Append(CultureInfo.InvariantCulture, $"      {value};\n    }}\n\n");
    else
      text.Append(CultureInfo.InvariantCulture, $"      _res = {value};\n    }}\n\n");

    return throws;
  }

  private static readonly Regex _forcedRule = new(@"^this\.ForcedResult\(this\.(?<rule>\w+)_rule\(\), ""(?<expected>[^""]*)""\)$", RegexOptions.CultureInvariant);
  private static readonly Regex _stringLiteral = new(@"@?""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'", RegexOptions.CultureInvariant);

  /// <summary>The most rules a forced call of a total rule is inlined through.</summary>
  private const int MaxInlined = 8;

  /// <summary>
  /// Emits one item of an alternative that cannot fail, as a statement. A forced call of a rule whose
  /// one alternative cannot fail either is that alternative's statements in place, one level deeper as
  /// the call entered, its names given a suffix of their own: the rule's value is then the forced result.
  /// </summary>
  private void EmitTotalItem(StringBuilder text, string pad, string name, string call, int depth) {
    if (depth < MaxInlined && _forcedRule.Match(call) is { Success: true } forced && this.Inlinable(forced.Groups["rule"].Value) is { } inner) {
      var alt = inner.Rhs.Alts[0];
      var (condition, value, _) = this.Alternative(alt, inner);
      var suffix = $"_{++this._variables}";
      var names = new List<string>();
      var parts = condition.Split(ConditionSeparator).Select(part => _total.Match(part)).ToList();
      foreach (var part in parts)
        if (part.Groups["name"].Value != "_")
          names.Add(part.Groups["name"].Value);

      text.Append(CultureInfo.InvariantCulture, $"{pad}// {inner.Rule!.Name} in place\n");
      text.Append(CultureInfo.InvariantCulture, $"{pad}{this._enter}\n");
      foreach (var part in parts) {
        var partName = part.Groups["name"].Value;
        this.EmitTotalItem(text, pad, partName == "_" ? "_" : partName + suffix, Renamed(part.Groups["call"].Value, names, suffix), depth + 1);
      }

      text.Append(CultureInfo.InvariantCulture, $"{pad}this.LeaveRule();\n");
      var result = $"this.ForcedResult(({inner.Type}?)({Renamed(value, names, suffix)}), \"{forced.Groups["expected"].Value}\")";
      text.Append(name == "_" ? $"{pad}_ = {result};\n" : $"{pad}var {name} = {result};\n");
      return;
    }

    text.Append(name == "_" ? $"{pad}_ = {call};\n" : $"{pad}var {name} = {call};\n");
  }

  /// <summary>
  /// The rule a forced call may be inlined of: one of the first pass, neither memoized nor
  /// left-recursive, whose one alternative cannot fail and does not throw. <see langword="null"/> otherwise.
  /// </summary>
  private Method? Inlinable(string name) {
    if (!this._inlineTotal || !this._grammar.Rules.TryGet(name, out var rule) || rule.Memo || rule.LeftRecursive
        || rule.Name.EndsWith("without_invalid", StringComparison.Ordinal))
      return null;

    var inner = new Method(RuleMethod(rule.Name), RuleType(rule), this.Guarded(rule.Rhs), null, rule);
    if (inner.Rhs.Alts.Count != 1 || !this.IsTotal(inner.Rhs.Alts[0], inner))
      return null;

    return this.Alternative(inner.Rhs.Alts[0], inner).Value.StartsWith("throw ", StringComparison.Ordinal) ? null : inner;
  }

  /// <summary>Whether an alternative cannot fail, as <see cref="EmitTotalAlt"/> emits it.</summary>
  private bool IsTotal(Alt alt, Method method)
    => !alt.IsInvalid && alt.Guards.Count == 0 && alt.Items.Count > 0 && alt.Items.All(item => item.Item is not Cut)
      && this.Alternative(alt, method).Condition.Split(ConditionSeparator).All(part => _total.IsMatch(part));

  /// <summary>Code with the names given a suffix where they stand as identifiers outside string and character literals.</summary>
  private static string Renamed(string code, List<string> names, string suffix) {
    if (names.Count == 0)
      return code;

    var identifier = new Regex($@"(?<![\w.@$])({string.Join("|", names.Select(Regex.Escape))})(?!\w)", RegexOptions.CultureInvariant);
    var result = new StringBuilder();
    var at = 0;
    foreach (Match literal in _stringLiteral.Matches(code)) {
      result.Append(identifier.Replace(code.Substring(at, literal.Index - at), "$1" + suffix));
      result.Append(literal.Value);
      at = literal.Index + literal.Length;
    }

    result.Append(identifier.Replace(code.Substring(at), "$1" + suffix));
    return result.ToString();
  }

  private static string Indent(string lines, int spaces) => lines.Length == 0 ? "" : string.Concat(lines.Split('\n').Where(line => line.Length > 0).Select(line => new string(' ', spaces) + line + "\n"));

  /// <summary>Whether a rule can only fail or throw: every alternative's action is a <c>throw</c>.</summary>
  private static bool NeverSucceeds(GrammarRule rule) => rule.Rhs.Alts.All(alt => alt.Action?.StartsWith("throw ", StringComparison.Ordinal) == true);

  /// <summary>Emits one alternative; whether it jumps to the end of the rule, which an alternative that only throws does not.</summary>
  private bool EmitAlt(StringBuilder text, Alt alt, Method method, string cleanup) {
    var invalid = alt.IsInvalid;
    if (invalid && alt.Items[0].Item is NameLeaf { Value: var name } && this._grammar.Rules.TryGet(name, out var called) && NeverSucceeds(called)) {
      // A rule whose every alternative throws gives nothing but its error: it is called for that alone.
      text.Append(CultureInfo.InvariantCulture, $"    if (this.CallInvalidRules) // {alt}\n      this.{RuleMethod(name)}();\n\n");
      return false;
    }

    const string pad = "      ";
    text.Append(CultureInfo.InvariantCulture, $"    {(invalid ? "if (this.CallInvalidRules) " : "")}{{ // {alt.ToString().Replace('\n', ' ')}\n");
    var hasCut = alt.Items.Any(item => item.Item is Cut);
    if (hasCut)
      text.Append(CultureInfo.InvariantCulture, $"{pad}var _cut = false;\n");

    var (condition, value, post) = this.Alternative(alt, method);
    if (this.Dispatch(alt) is { } dispatch)
      condition = dispatch + ConditionSeparator + condition;

    text.Append(CultureInfo.InvariantCulture, $"{pad}if ({condition}) {{\n");
    foreach (var line in post)
      text.Append(CultureInfo.InvariantCulture, $"{pad}  {line}\n");

    var throws = value.StartsWith("throw ", StringComparison.Ordinal);
    if (throws) {
      text.Append(CultureInfo.InvariantCulture, $"{pad}  {value};\n");
    } else {
      text.Append(CultureInfo.InvariantCulture, $"{pad}  _res = {value};\n");
      text.Append(CultureInfo.InvariantCulture, $"{pad}  goto done;\n");
    }

    text.Append(CultureInfo.InvariantCulture, $"{pad}}}\n\n{pad}this.Mark = _mark;\n");
    if (hasCut)
      text.Append(CultureInfo.InvariantCulture, $"{pad}if (_cut) {{\n{Indent(cleanup, pad.Length + 2)}{pad}  this.LeaveRule();\n{pad}  return null;\n{pad}}}\n");

    text.Append("    }\n\n");
    return !throws;
  }

  private void EmitLoop(StringBuilder text, Method method) {
    var alt = method.Rhs.Alts[0];
    var element = ListElement(method.Type);
    text.Append(CultureInfo.InvariantCulture, $"  private {method.Type}? {method.Name}() {{\n");
    text.Append(CultureInfo.InvariantCulture, $"    {this._enter}\n    var _mark = this.Mark;\n");
    // A loop of one or more makes its list with its first item: where nothing matches, it fails without
    // allocating. A loop that gives a read-only list (@readonly_loops) gives the empty array where
    // nothing matches, which no action can change.
    var readOnly = method.Type.StartsWith(ReadOnlyList, StringComparison.Ordinal);
    var lazy = method.Kind == ArtificialKind.Loop1 || readOnly;
    if (lazy)
      text.Append(CultureInfo.InvariantCulture, $"    List<{element}>? _children = null;\n");
    else
      text.Append(CultureInfo.InvariantCulture, $"    var _children = new List<{element}>();\n");

    var (condition, value, _) = this.Alternative(alt, method);
    if (this.Dispatch(alt) is { } dispatch)
      condition = dispatch + ConditionSeparator + condition;

    text.Append(CultureInfo.InvariantCulture, $"    while ({condition}) {{\n");

    if (lazy)
      text.Append(CultureInfo.InvariantCulture, $"      (_children ??= new List<{element}>()).Add({value}!);\n");
    else
      text.Append(CultureInfo.InvariantCulture, $"      _children.Add({value}!);\n");

    // A loop stops where an element matched nothing, which one that always consumes a token never does.
    if (this.MayBeEmpty(alt))
      text.Append("      if (this.Mark == _mark)\n        break;\n\n");

    text.Append("      _mark = this.Mark;\n    }\n\n    this.Mark = _mark;\n");
    if (method.Kind == ArtificialKind.Loop1)
      text.Append("    if (_children is null) {\n      this.LeaveRule();\n      return null;\n    }\n\n");

    if (readOnly)
      text.Append(CultureInfo.InvariantCulture, $"    this.LeaveRule();\n    return (IReadOnlyList<{element}>?)_children ?? System.Array.Empty<{element}>();\n  }}\n");
    else
      text.Append("    this.LeaveRule();\n    return _children;\n  }\n");
  }

  /// <summary>The condition of an alternative, the value of its action and the statements of its guards with messages.</summary>
  private (string Condition, string Value, List<string> Post) Alternative(Alt alt, Method method) {
    var parts = new List<string>();
    var post = new List<string>();
    foreach (var guard in alt.Guards) {
      var check = $"this.Guard({Quote(guard.Axis)}, GuardOperator.{guard.Operator}, {Quote(guard.Value)})";
      if (guard.Message is null) {
        parts.Add(check);
        continue;
      }

      post.Add($"if (!{check})");
      post.Add($"  throw this.GuardFailed({Quote(guard.Message)});");
    }

    var values = ValueItems(alt).ToList();
    var needsDefault = alt.Action is null;
    var names = new List<string>();
    var used = new HashSet<string>(StringComparer.Ordinal);
    foreach (var item in alt.Items) {
      string? bind = item.Name;
      // pegen's dedupe: a name an alternative gives twice reads as name_1 the second time; the action reads the first.
      for (var n = 1; bind is not null && !used.Add(bind); n++)
        bind = $"{item.Name}_{n}";

      if (bind is null && needsDefault && values.Count == 1 && values.Contains(item) && item.Item is not Cut)
        bind = $"_v{++this._variables}";

      if (bind is not null && item.Item is not Cut)
        names.Add(bind);

      parts.Add(this.Condition(item, bind));
    }

    string value;
    if (alt.Action is { } action) {
      value = action;
    } else if (method.Kind == ArtificialKind.Gather) {
      value = "Gathered(elem, seq)";
    } else if (values.Count == 1 && values[0].Item is not Cut && method is { Rule: { } unread, Type: "object" } && !this._read.Contains(unread.Name) && this._dummy.Type == "object") {
      // No caller reads the rule's value, only whether it matched: the item's value need not be kept,
      // which for a token that is a value would box it.
      value = this._dummy.Expression;
    } else if (values.Count == 1 && values[0].Item is not Cut) {
      value = names[names.Count - 1];
      var type = this.TypeOf(values[0]);
      var target = method.Kind is ArtificialKind.Loop0 or ArtificialKind.Loop1 ? ListElement(method.Type) : method.Type;
      if (type == "object" && target != "object")
        value = $"({target}?){value}";
    } else {
      value = this._dummy.Expression;
      var target = method.Kind is ArtificialKind.Loop0 or ArtificialKind.Loop1 ? ListElement(method.Type) : method.Type;
      if (target != "object" && target != this._dummy.Type)
        value = $"({target}?)(object){value}";
    }

    return (string.Join(ConditionSeparator, parts), value, post);
  }

  /// <summary>
  /// The call of a loop of none or more as an item: behind the test of its element's start, where it
  /// gives the empty list, a new one or the shared empty array, where the next token cannot start it.
  /// </summary>
  private string LoopCall(Repeat repeat) {
    var call = this.Call(repeat) + "!";
    if (this.ItemStart(repeat.Node) is not { } element || this.StartTest(element with { Depth = element.Depth + 1 }, "this.Mark") is not { } test)
      return call;

    var type = this.RepeatType(repeat);
    var empty = type.StartsWith(ReadOnlyList, StringComparison.Ordinal) ? $"System.Array.Empty<{ListElement(type)}>()" : $"new {type}()";
    return $"({test} ? {call} : {empty})";
  }

  private string Condition(NamedItem named, string? bind) {
    var item = named.Item;
    switch (item) {
      case Lookahead lookahead:
        return $"{(lookahead.Positive ? "" : "!")}this.EndLookahead(this.BeginLookahead(), {this.Call(lookahead.Node)} is not null)";
      case Predicate predicate:
        return $"this.{predicate.Name}()";
      case Cut:
        return "(_cut = true)";
      case Opt opt: {
        // An optional item matches whether or not its item does: it is no condition, as a test that is
        // never false would be a branch no input takes.
        var optional = this.ItemTest(opt.Node) is { } test ? $"({test} ? {this.Call(opt.Node)} : null)" : this.Call(opt.Node);
        if (bind is null)
          return $"{optional} is var _";

        return named.Type is null ? $"{optional} is var {bind}" : $"({named.Type}?)({optional}) is var {bind}";
      }
      case Forced or Repeat { Minimum: 0 } when named.Type is null:
        // Never null - a forced item throws where it is missing, a loop of none or more gives a list -
        // so the item is no condition: a test of null would be a branch that is never taken.
        return item is Forced ? $"{this.Call(item)} is var {bind ?? "_"}" : $"{this.LoopCall((Repeat)item)} is var {bind ?? "_"}";
      default:
        var call = this.Call(item);
        if (bind is null)
          return $"{call} is not null";

        return named.Type is null ? $"{call} is {{ }} {bind}" : $"{call} is {named.Type} {bind}";
    }
  }

}
