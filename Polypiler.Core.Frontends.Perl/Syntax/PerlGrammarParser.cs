using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Syntax;
using System.Collections.Generic;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The parser <c>perl.pgram</c> generates (#1616) — the hand-written half over the hand lexer, on the
/// mode-keyed runtime of #1647. The lexer decides <c>/</c> as division or pattern, here-documents,
/// quote-words and file tests from the parser's expectation, so the same position has two tokenizations
/// with different index spaces: two journals, one per mode, each lexed lazily from its own lexer over
/// the same text. <see cref="ParserBase{Token,Kind}.ReadAt"/> serves the active journal; the default
/// mode is the operator reading, as XOPERATOR is Perl's, and the <c>term</c> hook wraps each single
/// expectation of an operand, where the reading of the next token changes.
/// <see cref="ParserBase{Token,Kind}.Mark"/> translates a mark between the journals by raw position, so
/// a rewind across a mode change lands on the same raw position.
/// <see cref="ParserBase{Token,Kind}.MemoState"/> carries the mode in its low bit and the pragma
/// generation above it, so no rule result crosses a mode or a pragma boundary. This is the
/// frontend's parser; the hand-written parser it replaced agreed with it on the goldens and
/// retired with #1616.
/// </summary>
internal sealed partial class PerlGrammarParser : IQuoteHost {

  /// <summary>The mode of the operator reading, the default: the lexer's <c>term: false</c>.</summary>
  private const int OperatorMode = 0;

  /// <summary>The mode of the term reading; the lexer's <c>term: true</c>.</summary>
  private const int TermMode = 1;

  /// <summary>The assignment operators, as the hand table.</summary>
  private static readonly HashSet<string> _assignments = new(StringComparer.Ordinal) {
    "=", "**=", "+=", "-=", "*=", "/=", ".=", "%=", "x=", "&=", "|=", "^=", "<<=", ">>=", "&&=", "||=", "//=", "&.=", "|.=", "^.=", "^^="
  };

  /// <summary>The operators of level 12, by token kind: symbolic, and the named with their word face.</summary>
  private static readonly HashSet<string> _equalityOperators = new(StringComparer.Ordinal) { "==", "!=", "<=>", "~~" };
  private static readonly HashSet<string> _equalityWords = new(StringComparer.Ordinal) { "eq", "ne", "cmp" };

  /// <summary>The operators of level 13, by token kind.</summary>
  private static readonly HashSet<string> _relationalOperators = new(StringComparer.Ordinal) { "<", ">", "<=", ">=" };
  private static readonly HashSet<string> _relationalWords = new(StringComparer.Ordinal) { "lt", "gt", "le", "ge" };

  /// <summary>The lexer's host: the pragmas that change lexing report through it as their rules arrive —
  /// the scope answers once the parser has bound itself to the host.</summary>
  private sealed class GrammarHost : IPerlLexerHost {

    public Func<bool>? Utf8Of { get; set; }

    public Func<bool>? ApostropheOf { get; set; }

    bool IPerlLexerHost.ApostropheSeparates => this.ApostropheOf?.Invoke() ?? false;

    bool IPerlLexerHost.Utf8 => this.Utf8Of?.Invoke() ?? false;

  }


  /// <summary>The lexer host the two readings share; the embedded re-parse opens nested lexers under it too.</summary>
  private readonly GrammarHost _host;
  private PerlLexer _termLexer;
  private PerlLexer _operatorLexer;
  private readonly List<PerlToken> _termJournal = [];
  private readonly List<PerlToken> _operatorJournal = [];
  private int _rawAfter;
  private readonly Stack<int> _savedState = new();
  private PerlUnit _unit = new("main", null);

  /// <summary>The scope the position parses in: lexicals, features and the pragmas, as the hand Scope reads them.</summary>
  private sealed class GrammarScope(GrammarScope? parent) {

    public GrammarScope? Parent { get; } = parent;

    public Dictionary<string, PerlLexical> Names { get; } = new(StringComparer.Ordinal);

    public List<PerlLexical> Pending { get; } = [];

    public HashSet<string> Features { get; set; } = parent is null
      ? new HashSet<string>(PerlPragmas.DefaultFeatures, StringComparer.Ordinal)
      : parent.Features;

    public bool Integer { get; set; } = parent?.Integer ?? false;

    public bool Utf8 { get; set; } = parent?.Utf8 ?? false;

    public string Package { get; set; } = parent?.Package ?? "main";

  }

  private GrammarScope _scope = new(null);

  /// <summary>The file <c>__FILE__</c> says; the entry passes the parsed path like the hand parser does.</summary>
  private readonly string _file = "";

  /// <summary>The name a declaration keyword was read as, stripped of <c>CORE::</c>: the keyword reader states it, the items read it.</summary>
  private string _declName = "";

  /// <summary>The name the unary-builtin reader consumed: its <c>//</c> guard reads it before the operand.</summary>
  private string _builtinName = "";

  /// <summary>The name the bare-word reader consumed: its guards read the name back before the indirect forms.</summary>
  private string _bareName = "";

  /// <summary>The package the name reader consumed: the block rule enters its scope under that name.</summary>
  private string _packageName = "";

  /// <summary>The modules this file has taken; what a taken module exports turns on this list.</summary>
  private readonly HashSet<string> _usedModules = new(StringComparer.Ordinal);

  /// <summary>
  /// The imports whose exports the parser does not know. Whether a word names a sub decides the
  /// indirect and ambiguous readings, and an unknown module could define it: where the hand's
  /// <c>MayImport</c> stops, the guards stop. BEGIN code joins with the phase blocks.
  /// </summary>
  private readonly HashSet<string> _unknownImporters = new(StringComparer.Ordinal);

  /// <summary>The constants <c>use constant</c> declared, keyed by qualified name, as the frontend captures them.</summary>
  public Dictionary<string, PerlExpr?> Constants { get; } = new(StringComparer.Ordinal);

  /// <summary>The builtins whose argument is a block-or-list head, read by the block-shape rules.</summary>
  private static readonly HashSet<string> BlockBuiltins = new(StringComparer.Ordinal) { "sort", "map", "grep", "any", "all" };

  /// <summary>The builtins that take a named-unary operand whatever their prototype says.</summary>
  private static readonly HashSet<string> UnaryBuiltins = new(StringComparer.Ordinal) { "defined", "undef", "exists", "delete", "scalar", "pos", "glob", "study", "prototype", "lock" };

  /// <summary>The words that became reserved operations: as terms of their own they refuse, as the hand <c>ParseBuiltin</c> throws.</summary>
  private static readonly HashSet<string> RefusedBuiltins = new(StringComparer.Ordinal) {
    "given", "when", "default", "try", "catch", "finally", "defer", "class", "field", "method", "ADJUST", "isa", "__DATA__", "__END__", "format",
  };

  /// <summary>The statement keywords, refused where a term belongs (<c>ParseKeywordTerm</c>'s last case).</summary>
  private static readonly HashSet<string> KeywordStatements = new(StringComparer.Ordinal) {
    "if", "unless", "while", "until", "for", "foreach", "else", "elsif", "package", "use", "no",
  };

  /// <summary>The keywords whose own rules have not landed yet: no word rule reads them, so they fail rather than parse wrong.</summary>
  private static readonly HashSet<string> PendingKeywords = new(StringComparer.Ordinal) { "sub", "do", "eval" };

  /// <summary>The phase and subroutine-block words: builtins whose term form is a bareword (<c>ParseBuiltin</c>'s own case).</summary>
  private static readonly HashSet<string> BlockWords = new(StringComparer.Ordinal) {
    "BEGIN", "END", "INIT", "CHECK", "UNITCHECK", "AUTOLOAD", "DESTROY",
  };

  /// <summary>The switch words whose <c>CORE::</c> spelling names the feature it misses.</summary>
  private static readonly HashSet<string> SwitchWords = new(StringComparer.Ordinal) { "given", "when", "default", "break" };

  /// <summary>Whether the feature is on here: feature keywords only count with their feature.</summary>
  private bool Feature(string name) => this._scope.Features.Contains(name);

  private string Package => this._scope.Package;

  /// <summary>
  /// Whether an import the parser does not know could define the word the reading turns on: the indirect
  /// and ambiguous readings stop here exactly as the hand's <c>MayImport</c> does. BEGIN code joins the
  /// answer with the phase blocks.
  /// </summary>
  private bool MayImport => this._unknownImporters.Count > 0 || this._beginCode;

  /// <summary>Whether a BEGIN block holds code whose definitions the parse cannot see.</summary>
  private bool _beginCode;

  /// <summary>
  /// The side effects taken during the parse, with the raw position each was taken past: a failed
  /// alternative restores its mark, and everything taken past that mark is undone — the single pass
  /// of the hand parser never takes an effect a later decision would discard, and the grammar may not
  /// either. Scope entries, introductions and declarations record themselves here. An effect that can
  /// be re-taken carries that too, so a memo hit replaying a span that took it re-takes it in place of
  /// the execution the memo saves; an effect that cannot leaves such a span un-memoized.
  /// </summary>
  private readonly List<(int Raw, Action Undo, Action? Redo, string Site)> _effects = [];

  /// <summary>
  /// The lexer's signature context, perl's SIGCONTEXT depth: raised for a parameter list so a bare
  /// <c>$</c>, <c>@</c> or <c>%</c> lexes as the anonymous parameter, lowered for a default expression
  /// where the punctuation variables are read again. Taken as an effect, so a discarded alternative
  /// gives the depth back exactly where the hand's linear scan would never have raised it.
  /// </summary>
  private int _sigDepth;

  /// <summary>
  /// Whether the parse runs over a text embedded in a string: there the substring's end and the brace
  /// closing the interpolation are the region's terminators, not the file's, so the statement head's
  /// curly-bracket refusals do not apply.
  /// </summary>
  private bool _embeddedParse;

  /// <summary>
  /// The raw positions of the bumps no undo returns through: world changes whose effects no journal
  /// keeps — a unit handed back, a defined sub and a constant stated beyond the parse. A span reaching
  /// past one is only ever re-executed, never replayed, because its replay would skip those effects.
  /// </summary>
  private readonly List<int> _barriers = [];

  /// <summary>The farthest barrier position: below it no span reaches, so the scan of all of them is skipped.</summary>
  private int _maxBarrier;

  private int _pragmaGeneration;

  /// <summary>
  /// The number every world the parser ever enters got once: undoing a change returns to the world
  /// entered, and its number, so the memo of that world is reused when the same alternative is met
  /// again; only numbers this serial has handed out are numbers, so two different worlds never share one.
  /// </summary>
  private int _worldSerial;

  /// <summary>Changes that outlive a balanced scope: the world a scope returns to is only worth taking
  /// back while this has not moved since the scope opened.</summary>
  private int _sharedChanges;

  /// <summary>The world and the shared-change count each open scope was entered at.</summary>
  private readonly Stack<(int World, int Shared)> _scopeFrames = new();

  /// <summary>The memo state of the generation: no rule result crosses a scope, pragma or mode boundary.</summary>
  private void BumpState() => this.MemoState = (this._pragmaGeneration << 1) | this.Mode;

  /// <summary>
  /// Takes a world no rewind returns to, and bars every span reaching past its position from replay:
  /// the change keeps its effects outside the journal, and a replay would skip them.
  /// </summary>
  private void BarrierWorld() {
    this.NextWorld();
    var raw = this.RawOf(base.Mark);
    this._barriers.Add(raw);
    if (raw > this._maxBarrier)
      this._maxBarrier = raw;
  }

  /// <summary>Takes the memo into a new world, whose number the serial gives out: what was memoized before belongs to the world left.</summary>
  private void NextWorld() {
    this._pragmaGeneration = ++this._worldSerial;
    this.BumpState();
  }

  private int RawOf(int mark) {
    var journal = this.Mode == TermMode ? this._termJournal : this._operatorJournal;
    return mark == 0 ? 0 : journal[mark - 1].End;
  }

  private void Record(Action undo, Action? redo = null, [System.Runtime.CompilerServices.CallerMemberName] string site = "") => this._effects.Add((this.RawOf(base.Mark), undo, redo, site));

  /// <summary>
  /// Takes a state change: the memo turns over into a new world with it, for what the guards read
  /// depends on the pragmas and no rule result may cross the change, and it is recorded so a discarded
  /// alternative gives it back — the undo returns to the world entered before the change, which the
  /// rewind has made what it was, memo and all. Where the change can be re-taken it is given as a redo:
  /// a memo hit replaying a span that entered before the change re-takes it and turns the world over
  /// again, landing on what the world would hold had the span really run.
  /// </summary>
  private void Mutate(Action undo, Action? redo = null, [System.Runtime.CompilerServices.CallerMemberName] string site = "") {
    this._sharedChanges++;
    var entered = this._pragmaGeneration;
    this.NextWorld();
    this.Record(
      () => {
        undo();
        this._pragmaGeneration = entered;
        this.BumpState();
      },
      redo,
      site);
  }

  /// <summary>
  /// Takes a change local to a balanced scope pair: it turns the memo over like any other, but it does
  /// not count as leaving the scope, so the world a scope returns to is the world it opened in when
  /// nothing outlived it.
  /// </summary>
  private void MutateBalanced(Action undo, Action? redo) {
    var entered = this._pragmaGeneration;
    this.NextWorld();
    this.Record(
      () => {
        undo();
        this._pragmaGeneration = entered;
        this.BumpState();
      },
      redo);
  }

  /// <summary>
  /// The changes taken past the position a rule started at, re-taken oldest first, as the memo asks
  /// when a rule's span crossed a world boundary: every one of them must be re-takable or the crossing
  /// result is not memoized. A re-taken change is journaled again at the position it was taken at, so
  /// a rewind past the span gives it back no differently; the world the span ended in is entered after
  /// the last change, not per change.
  /// </summary>
  protected override IReadOnlyList<Action>? ChangesInside(int mark) {
    var floor = this.RawOf(mark);
    if (this._maxBarrier > floor)
      // A span reaching past a barrier may not be replayed, and a barrier is only ever a position:
      // the farthest one answers for all of them.
      return null;

    if (this._effects.Count == 0 || this._effects[^1].Raw <= floor)
      // Nothing was taken past the position: the span is uncrossed. The common insert ends here.
      return Array.Empty<Action>();

    List<(int Raw, Action Undo, Action Redo)> inside = [];
    for (var i = this._effects.Count - 1; i >= 0 && this._effects[i].Raw > floor; i--) {
      var (raw, undo, redo, _) = this._effects[i];
      if (redo is null)
        return null;

      inside.Add((raw, undo, redo));
    }

    if (inside.Count == 0)
      return Array.Empty<Action>();

    var changes = new Action[inside.Count];
    for (var i = 0; i < inside.Count; i++) {
      var (raw, undo, redo) = inside[^(i + 1)];
      changes[i] = () => {
        redo();
        this._effects.Add((raw, undo, redo, "replay"));
      };
    }

    return changes;
  }

  /// <summary>
  /// Enters the world a memoized result was left in, from the state it was recorded with — its number
  /// above the mode bit, its mode below. The mode is set as the embedded parse restores it, without the
  /// mark translation the mode hooks do: the memo hit has already put the position where the journal
  /// of that mode counts the end of the replayed span.
  /// </summary>
  protected override void EnterWorld(int state) {
    this._pragmaGeneration = state >> 1;
    this.Mode = state & 1;
    this.BumpState();
  }

  /// <summary>Restoring the mark below where it stands discards the effects the discarded span took.</summary>
  protected override int Mark {
    get => base.Mark;
    set {
      if (value < base.Mark) {
        var raw = this.RawOf(value);
        while (this._effects.Count > 0 && this._effects[^1].Raw > raw) {
          var (_, undo, _, _) = this._effects[^1];
          this._effects.RemoveAt(this._effects.Count - 1);
          undo();
        }
      }

      base.Mark = value;
    }
  }

  // ---- scopes and lexicals ----

  private void EnterScope() {
    var saved = this._scope;
    var fresh = new GrammarScope(this._scope);
    this._scope = fresh;
    var frame = (World: this._pragmaGeneration, Shared: this._sharedChanges);
    this._scopeFrames.Push(frame);
    this.MutateBalanced(
      () => {
        this._scope = saved;
        this._scopeFrames.Pop();
      },
      () => {
        this._scope = fresh;
        this._scopeFrames.Push(frame);
      });
  }

  private void ExitScope() {
    var saved = this._scope;
    var parent = saved.Parent!;
    this._scope = parent;
    var frame = this._scopeFrames.Pop();
    this.MutateBalanced(
      () => {
        this._scope = saved;
        this._scopeFrames.Push(frame);
      },
      () => {
        this._scope = parent;
        this._scopeFrames.Pop();
      });
    // A scope that opened and closed without touching the shared parser state leaves the parse in the
    // world it stood in before the scope: what the outer rules memoized under it still stands, and a
    // block no longer voids the whole file's memo from the inside. Changes to the package, the pragma
    // bundle or the unit outlive the scope object, and where any was taken the world stays where the
    // scope left it.
    if (this._sharedChanges == frame.Shared) {
      this._pragmaGeneration = frame.World;
      this.BumpState();
    }
  }

  private PerlLexical Declare(char sigil, string name, PerlDeclarator kind) {
    var lexical = new PerlLexical(sigil, name, kind, this._unit, this.Package);
    var unit = this._unit;
    var scope = this._scope;
    unit.Lexicals.Add(lexical);
    unit.Pad.Add(lexical);
    scope.Pending.Add(lexical);
    this.Mutate(
      () => {
        unit.Lexicals.Remove(lexical);
        unit.Pad.Remove(lexical);
        scope.Pending.Remove(lexical);
      },
      () => {
        unit.Lexicals.Add(lexical);
        unit.Pad.Add(lexical);
        scope.Pending.Add(lexical);
      });
    return lexical;
  }

  /// <summary>Makes the lexicals declared so far visible, as perl does at the end of a statement or after a condition.</summary>
  private void Introduce() {
    var scope = this._scope;
    if (scope.Pending.Count == 0)
      return;

    var pending = scope.Pending.ToArray();
    foreach (var lexical in pending)
      scope.Names[lexical.PadName] = lexical;

    scope.Pending.Clear();
    this.Mutate(
      () => {
        foreach (var lexical in pending)
          scope.Names.Remove(lexical.PadName);

        scope.Pending.InsertRange(0, pending);
      },
      () => {
        foreach (var lexical in pending)
          scope.Names[lexical.PadName] = lexical;

        scope.Pending.Clear();
      });
  }

  /// <summary>
  /// Switches the package the parse belongs to, as <c>package</c> does at its statement end. What a
  /// word qualifies against and what <c>__PACKAGE__</c> says follow it, so the memo turns over with it.
  /// </summary>
  private void SetPackage(string name) {
    var scope = this._scope;
    var saved = scope.Package;
    scope.Package = name;
    this.Mutate(() => scope.Package = saved, () => scope.Package = name);
  }

  private PerlLexical? Lookup(char sigil, string name) {
    if (!IsLexicalName(name))
      return null;
    for (var scope = this._scope; scope is not null; scope = scope.Parent)
      if (scope.Names.TryGetValue(sigil + name, out var lexical))
        return lexical;
    return null;
  }

  private static bool IsLexicalName(string name)
    => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_' && name.Length > 1) && !name.Contains("::", StringComparison.Ordinal);

  /// <summary>Prepares a parse of a file; the path is what <c>__FILE__</c> says, as the hand entry passes it.</summary>
  public PerlGrammarParser(string source, string file = "") : this(new GrammarHost(), source) {
    this._file = file;
  }

  private PerlGrammarParser(GrammarHost host, string source) : base(new NeverSource()) {
    this._host = host;
    host.Utf8Of = () => this._scope.Utf8;
    host.ApostropheOf = () => this.Feature("apostrophe_as_package_separator");
    this._termLexer = new PerlLexer(new PerlText(source, 1), 0, source.Length, host, nested: false, splitsSmartmatch: false, lastClosesTerm: true);
    this._operatorLexer = new PerlLexer(new PerlText(source, 1), 0, source.Length, host, nested: false, splitsSmartmatch: false, lastClosesTerm: true);
    this._termLexer.SignatureMode = this._operatorLexer.SignatureMode = () => this._sigDepth > 0;
    foreach (var (name, prototype) in PerlPragmas.CoreFunctions)
      this._subs[name] = new KnownSub(prototype, false);
  }

  /// <summary>
  /// Parses a file and gives the constants its <c>use constant</c> and constant subs declare as well,
  /// in the shape the entry of the hand parser had: the frontend and the parity harness come through here.
  /// A <c>#!</c> line naming switches that change the program is beyond any parser of the text alone.
  /// </summary>
  public static (PerlDocument Document, IReadOnlyDictionary<string, PerlExpr?> Constants) ParseWithConstants(string file, string source) {
    if (source.StartsWith("#!", StringComparison.Ordinal)) {
      var end = source.IndexOf('\n');
      var shebang = end < 0 ? source : source[..end];
      if (shebang.Contains("perl", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(shebang, @"\s-[A-Za-z0-9]*[npaFl0xiE]"))
        throw new PerlUnsupportedException("command-line switches on the #! line that change the program", 1);
    }
    var parser = new PerlGrammarParser(source, file);
    return (parser.ParseFile(), parser.Constants);
  }

  /// <summary>
  /// The buffer is never read: every token comes from a journal through <see cref="ReadAt"/>, and the
  /// forced-group error below asks the next journal token, so the runtime source is never asked for one.
  /// </summary>
  private sealed class NeverSource : ITokenSource<PerlToken> {

    public PerlToken Next() => throw new InvalidOperationException("the Perl parser reads its journals, not the buffer");

  }

  /// <summary>The lexer whose reads the active mode names.</summary>
  private PerlLexer ActiveLexer => this.Mode == TermMode ? this._termLexer : this._operatorLexer;

  /// <summary>The journal of the active mode, filled to the index.</summary>
  protected override PerlToken ReadAt(int index) {
    var journal = this.Mode == TermMode ? this._termJournal : this._operatorJournal;
    var lexer = this.Mode == TermMode ? this._termLexer : this._operatorLexer;
    while (index >= journal.Count)
      this.Fill(journal, lexer);

    return journal[index];
  }

  /// <summary>
  /// Reads one token into a journal, adopting a consumed heredoc body onto the other reading: the body
  /// belongs to the reading that scanned it, and the other must never read a token from it. Every fill
  /// site goes through here, whichever reading the mark's translation drives.
  /// </summary>
  private void Fill(List<PerlToken> journal, PerlLexer lexer) {
    if (lexer == this._termLexer)
      journal.Add(lexer.Next(term: true));
    else {
      var at = lexer.Position;
      try {
        journal.Add(lexer.Next(term: false));
      } catch (PerlSyntaxException) {
        // The operator reading re-lexes positions whose term tokenization it cannot reproduce: the `$`
        // of `*$` is a name to the term reading and a stray sigil to this one. A refusal may not end a
        // reading that only carries positions, so the character is skipped and the rules keep meeting
        // real tokens where they read; a source a rule does read here is broken beyond this seam.
        lexer.Position = at + 1;
        journal.Add(new PerlToken(PerlTokenKind.Operator, lexer.Text.Value[at].ToString(), at, at + 1, lexer.LineAt(at)));
      }
    }
    if (journal[^1].Kind == PerlTokenKind.Heredoc && lexer.TryHeredocSpan(journal[^1].Start, out var lineEnd, out var afterTerminator))
      (lexer == this._termLexer ? this._operatorLexer : this._termLexer).AdoptHeredocSpan(lineEnd, afterTerminator);
  }

  /// <summary>
  /// The index in the active mode where the mark of another mode resumes: the first token of the
  /// active reading that ends after the raw position the other reading reads next — the token covering
  /// that position, or the one starting at it, so a rewind lands on a whole token and a mark set
  /// between two tokens on the token after. A token the other reading consumed only a piece of is
  /// whole spent here, so the resume point is the one after it. Both journals are lazy, so both are
  /// read on to the position here: the source to state it, the target to find it.
  /// </summary>
  private int Translate(int mark, int from) {
    var source = from == TermMode ? this._termJournal : this._operatorJournal;
    var sourceLexer = from == TermMode ? this._termLexer : this._operatorLexer;
    while (mark >= source.Count)
      this.Fill(source, sourceLexer);

    var raw = source[mark].Start;
    var target = this.Mode == TermMode ? this._termJournal : this._operatorJournal;
    var targetLexer = this.Mode == TermMode ? this._termLexer : this._operatorLexer;
    while (true) {
      // The reading grows to the position rather than being walked to it: the tokens stand in raw
      // order, so where the reading resumes is the first that covers the position, found among the
      // ones already read. Only a reading that stopped at its end marker can lie, and the lie sits
      // at the tail — the walk from the first token every time made the hooks quadratic in the file.
      while (target.Count == 0 || !this.Covers(target[^1], raw))
        this.Fill(target, targetLexer);

      var low = 0;
      var high = target.Count - 1;
      while (low < high) {
        var middle = low + ((high - low) >> 1);
        if (this.Covers(target[middle], raw))
          high = middle;
        else
          low = middle + 1;
      }

      var token = target[low];
      if (token.Start < raw) {
        // The position stands inside a token of this reading, past where the token begins: the token
        // is a lie about the resume point and re-lexing from the raw replaces it. Two readings tell it.
        // A blind reading that saw the end of the program before the position is stale from inside the
        // term span it missed: a term read consumed raw this reading lexed as the `__END__` or
        // `__DATA__` marker (`/^__END__/` divides and xor and ends the file, read blind) — the marker
        // swallowed the consumed span, while the tokens before it stand true at their raws. Or the
        // other reading splits a token this one lexed whole and consumed a piece of it: the repetition
        // of `($t)x10` takes the `x` this reading lexes apart from the operand, while the term reading
        // knows one word `x10`, and the mark lands where the operand begins. Either way the lie is
        // confined to the tail from this token on, so the tail goes back, the reading resumes at the
        // raw the other reading stands at, and the floor rises so raw reads inside the replaced span
        // land past it; then the world turns over, the rules memoized under the stale marks no longer
        // stand, and the search finds the real token.
        var lexerBefore = targetLexer.Position;
        var dropStart = token.Start;
        var dropped = new List<PerlToken>();
        for (var i = target.Count - 1; i >= 0 && target[i].End > dropStart; i--)
          dropped.Insert(0, target[i]);
        this.SeekRawOne(targetLexer, target, dropStart, raw);
        var savedRawAfter = this._rawAfter;
        var floor = Math.Max(savedRawAfter, raw);
        this._rawAfter = floor;
        this._effects.Add((
          raw,
          () => {
            this._rawAfter = savedRawAfter;
            while (target.Count > 0 && target[^1].Start >= dropStart)
              target.RemoveAt(target.Count - 1);
            target.AddRange(dropped);
            targetLexer.Position = lexerBefore;
          },
          () => {
            this._rawAfter = floor;
            while (target.Count > 0 && target[^1].End > dropStart)
              target.RemoveAt(target.Count - 1);
            targetLexer.Position = raw;
          },
          nameof(this.Translate)));
        this.NextWorld();
        continue;
      }

      return low;
    }
  }

  /// <summary>Whether a read at the raw position resumes at this token: it ends after the position, or it is the end.</summary>
  private bool Covers(PerlToken token, int raw) => token.Kind == PerlTokenKind.End || token.End > raw;

  /// <summary>
  /// Moves the position between the journals of two modes: the mark expressed in one reading becomes
  /// the resume point of the other, at the same raw position. Done at the hook boundaries alone, so a
  /// mark a rule saved in a mode is restored in that same mode, whatever the hooks did in between.
  /// </summary>
  private void SwitchMode(int to) {
    var from = this.Mode;
    var mark = base.Mark;
    this.Mode = to;
    base.Mark = from == to ? mark : this.Translate(mark, from);
  }

  /// <summary>Reads the wrapped operand in term mode; the memo state follows the mode and the pragma generation.</summary>
  private void EnterTerm() {
    this._savedState.Push(this.MemoState);
    this.SwitchMode(TermMode);
    this.MemoState = (this._pragmaGeneration << 1) | TermMode;
  }

  /// <inheritdoc cref="EnterTerm"/>
  private void LeaveTerm() {
    var saved = this._savedState.Pop();
    this.SwitchMode(saved & 1);
    // The way back can take a new world itself (a stale reading repaired in translation), so the
    // saved generation is not the current one: the mode comes back from the save, the generation
    // from the parser.
    this.MemoState = (this._pragmaGeneration << 1) | (saved & 1);
  }

  /// <summary>
  /// Invalidates the memoized rules the pragmas change, bumping the generation above the mode bit.
  /// The <c>use</c> rules call it for <c>utf8</c> and the features, whose effect the lexer and the
  /// readers consult live but the memo tables may not.
  /// </summary>
  private void InvalidateMemo() => this.BarrierWorld();

  /// <summary>
  /// The error of a missing forced group, at the next token of the active mode. The base reads the
  /// last token from the buffer; this parser has no buffer, so the same error goes on the next journal
  /// token instead (<c>RAISE_SYNTAX_ERROR_ON_NEXT_TOKEN</c>).
  /// </summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "NoSecondRange" => this.RaiseSyntaxErrorOnNextToken("expected an operator"),
    "SOFT_SEMI" => this.RaiseSyntaxErrorOnNextToken("expected an operator or ';'"),
    "DeclForm" => this.RaiseSyntaxErrorOnNextToken("expected a variable to declare"),
    "MapSep" => this.RaiseSyntaxErrorOnNextToken("expected ',' after the first argument of map/grep"),
    "PACKAGE_NAME" => this.RaiseSyntaxErrorOnNextToken("package name expected"),
    "USE_MODULE" => this.RaiseSyntaxErrorOnNextToken("expected a module name or version"),
    "FOR_PAREN" => this.RaiseSyntaxErrorOnNextToken("expected '('"),
    "Assignment" or "LowAnd" or "LowNot" or "Unary"
      or "B8" or "B9" or "B10" or "B11" or "B12" or "B13" or "B14" or "B17" or "B18" or "B19"
      => this.RaiseSyntaxErrorOnNextToken("expected a term"),
    _ => this.RaiseSyntaxErrorOnNextToken($"expected ({expected})")
  };

  /// <summary>An autoquoted word is a string, never the keyword a literal names (<c>BinaryLevel</c> refusing <c>AutoQuoted</c>).</summary>
  protected override PerlToken? ExpectKeyword(string text) {
    if (this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: true }) {
      this.Fail();
      return null;
    }

    return base.ExpectKeyword(text);
  }

  // ---- token readers ----

  private PerlToken? ReadEnd() => this.Peek().Kind == PerlTokenKind.End ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadWordAny() => this.Peek().Kind == PerlTokenKind.Word ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadSemicolonTerm() => this.Peek().Is(";") ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarScalar() => this.VariablePeek('$') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarArray() => this.VariablePeek('@') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarHash() => this.VariablePeek('%') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarIndex() => this.VariablePeek('#') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarCode() => this.VariablePeek('&') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVarGlob() => this.VariablePeek('*') ? this.TokenAt(this.Mark++) : null;

  private bool VariablePeek(char sigil) => this.Peek() is { Kind: PerlTokenKind.Variable, Sigil: char s } && s == sigil;

  private PerlToken? ReadNumberToken() => this.Peek().Kind == PerlTokenKind.Number ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadVersionToken() => this.Peek().Kind == PerlTokenKind.Version ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadReadLineToken() => this.Peek().Kind == PerlTokenKind.ReadLine ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The bareword that swallows the minus of <c>-foo</c>: not separated by space, not a builtin, not
  /// <c>CORE::</c>, not a call. The hand parser also refuses a known sub — that check needs the
  /// declarations the sub rules record; until they land there are none, as in a file without <c>sub</c>.
  /// </summary>
  private PerlToken? ReadMinusWord() {
    var token = this.Peek();
    if (token is { Kind: PerlTokenKind.Word, AutoQuoted: false, SpaceBefore: false }
        && !PerlBuiltins.IsBuiltin(token.Text)
        && !token.Text.StartsWith("CORE::", StringComparison.Ordinal)
        && !this.FollowedByCallParen(token))
      return this.TokenAt(this.Mark++);

    return null;
  }

  private bool FollowedByCallParen(PerlToken word) {
    var lexer = this.ActiveLexer;
    return lexer.At(lexer.SkipSpace(word.End)) == '(';
  }

  private PerlToken? ReadStep() {
    var token = this.Peek();
    return token.Is("++") || token.Is("--") ? this.TokenAt(this.Mark++) : null;
  }

  private PerlToken? ReadAssignOp() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.Operator && _assignments.Contains(token.Text) ? this.TokenAt(this.Mark++) : null;
  }

  private PerlToken? ReadEqualityOp() {
    var token = this.Peek();
    if (token.Kind == PerlTokenKind.Operator && _equalityOperators.Contains(token.Text)
        || token.IsWord("eq") && _equalityWords.Contains(token.Text)
        || token.Kind == PerlTokenKind.Word && _equalityWords.Contains(token.Text) && !token.AutoQuoted)
      return this.TokenAt(this.Mark++);

    return null;
  }

  private PerlToken? ReadRelationalOp() {
    var token = this.Peek();
    if (token.Kind == PerlTokenKind.Operator && _relationalOperators.Contains(token.Text)
        || token.Kind == PerlTokenKind.Word && _relationalWords.Contains(token.Text) && !token.AutoQuoted)
      return this.TokenAt(this.Mark++);

    return null;
  }

  private PerlToken? ReadIsaOp() => this.Peek().IsWord("isa") && this.Feature("isa") ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadClassWord() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.Word && !token.AutoQuoted ? this.TokenAt(this.Mark++) : null;
  }

  private PerlToken? ReadNotOp() => this.Peek().IsWord("not") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The peek that refuses a second range: the token, where it is not another <c>..</c>.</summary>
  private PerlToken? ReadNotRange() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.Operator && token.Text is ".." or "..." ? null : token;
  }

  /// <summary>
  /// The bareword key of a hash subscript, scanned raw up to its <c>}</c> (<c>ParseHashKey</c>): the
  /// lexer rewinds to stand before the bracket, which the grammar then consumes as the tail's own
  /// token, so the journal sees only the key that was never a token of its own.
  /// </summary>
  private PerlToken? ReadHashKey() {
    var lexer = this.ActiveLexer;
    var journal = this.Mode == TermMode ? this._termJournal : this._operatorJournal;
    var mark = base.Mark;
    var start = lexer.SkipSpace(mark == 0 ? 0 : journal[mark - 1].End);
    var at = lexer.At(start) == '-' ? start + 1 : start;
    if (PerlLexer.IsIdentifierStart(lexer.At(at), this._scope.Utf8)) {
      var end = at;
      while (PerlLexer.IsWordChar(lexer.At(end), this._scope.Utf8))
        ++end;

      var close = lexer.SkipSpace(end);
      if (lexer.At(close) == '}') {
        // The key is raw text the tokenizer never reads: the journal is cut at the read and the
        // lexer seeks there again, so the same position reads the same way whenever it replays.
        if (journal.Count > mark)
          journal.RemoveRange(mark, journal.Count - mark);

        lexer.Position = close;
        return new PerlToken(PerlTokenKind.Word, lexer.Text.Value[start..end], start, end, lexer.LineAt(start));
      }
    }

    return null;
  }

  private PerlToken? ReadFileTestTerm() => this.Peek().Kind == PerlTokenKind.FileTest ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadUnderscoreTerm()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "_", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The keyword of a declaration, the <c>CORE::</c> spelling included. The reader states which kind the
  /// items declare under, as an effect the discarded alternative gives back; <c>state</c> is its
  /// feature's, except behind <c>CORE::</c>, which needs none, as the hand parser reads it.
  /// </summary>
  private PerlToken? ReadDeclKeyword() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return null;

    var core = token.Text.StartsWith("CORE::", StringComparison.Ordinal);
    var name = core ? token.Text[6..] : token.Text;
    if (name.Contains("::", StringComparison.Ordinal)
        || !(name is "my" or "our" or "local" || name == "state" && (core || this.Feature("state"))))
      return null;

    var saved = this._declName;
    var result = this.TokenAt(this.Mark++);
    this._declName = name;
    this.Record(() => this._declName = saved, () => this._declName = name);
    return result;
  }

  private PerlToken? ReadPlainWord() => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  /// <summary>The <c>undef</c> of a declaration list. As in the hand parser, the word counts even where it autoquotes.</summary>
  private PerlToken? ReadUndefWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "undef" } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadDeclVarTerm() => this.VariablePeek('$') || this.VariablePeek('@') || this.VariablePeek('%') ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadPackageWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "__PACKAGE__", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadFileWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "__FILE__", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadLineWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "__LINE__", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadReturnWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "return", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadGotoWord() => this.Peek() is { Kind: PerlTokenKind.Word, Text: "goto", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? ReadJumpWord() {
    var token = this.Peek();
    return token is { Kind: PerlTokenKind.Word, AutoQuoted: false } && token.Text is "last" or "next" or "redo"
      ? this.TokenAt(this.Mark++)
      : null;
  }

  /// <summary>The loop label of <c>next LINE</c>: a plain word that starts no term of its own, as <c>ParseLoopJump</c> guards it.</summary>
  private PerlToken? ReadLoopLabelWord() {
    var token = this.Peek();
    if (token is not { Kind: PerlTokenKind.Word, AutoQuoted: false } || !this.CanStartTermOf(token)
        || PerlBuiltins.IsBuiltin(token.Text) || this.FollowedByCallParen(token))
      return null;

    return this.TokenAt(this.Mark++);
  }

  /// <summary>The label of <c>goto done</c>, guarded as <c>ParseGotoTarget</c>: there any plain word may name the label.</summary>
  private PerlToken? ReadGotoLabelWord() {
    var token = this.Peek();
    if (token is not { Kind: PerlTokenKind.Word, AutoQuoted: false } || PerlBuiltins.IsBuiltin(token.Text) || this.FollowedByCallParen(token))
      return null;

    return this.TokenAt(this.Mark++);
  }

  /// <summary>
  /// The attributes after a declaration, consumed raw as <c>ParseAttributes</c> reads them — the lone
  /// <c>:</c> whose name fails to follow included, which the hand lexer swallows too. The node keeps none.
  /// </summary>
  private PerlToken? ReadAttributesTerm() {
    var lexer = this.ActiveLexer;
    var start = this.RawStart();
    var at = start;
    var moved = false;
    while (true) {
      at = lexer.SkipSpace(at);
      if (!(lexer.At(at) == ':' && lexer.At(at + 1) != ':'))
        break;

      ++at;
      moved = true;
      while (true) {
        var nameStart = lexer.SkipSpace(at);
        if (!PerlLexer.IsIdentifierStart(lexer.At(nameStart), this._scope.Utf8))
          break;

        var end = nameStart;
        while (PerlLexer.IsWordChar(lexer.At(end), this._scope.Utf8))
          ++end;

        at = end;
        if (lexer.At(at) == '(') {
          var (_, after) = lexer.ScanDelimited(at);
          at = after;
        }

        var next = lexer.SkipSpace(at);
        if (lexer.At(next) == ':' && lexer.At(next + 1) != ':')
          at = next + 1;
      }
    }

    if (!moved)
      return null;

    this.SeekRaw(start, at);
    return new PerlToken(PerlTokenKind.Word, "attributes", start, at, lexer.LineAt(start));
  }

  /// <summary>
  /// The raw position the next read resumes at: the end of the token before the mark, over the active
  /// journal, or the end of the last raw span when one lies past that token. A raw name consumes without
  /// a journal entry, so the token before the mark can stand before it — what was consumed raw is gone
  /// from both readings and no read may resume inside it. A peek reader scans here, not at the lexer's
  /// own position, which a replay may have carried past the mark.
  /// </summary>
  private int RawStart() {
    var journal = this.Mode == TermMode ? this._termJournal : this._operatorJournal;
    var mark = base.Mark;
    var at = mark == 0 ? 0 : journal[mark - 1].End;
    return this.ActiveLexer.SkipSpace(Math.Max(at, this._rawAfter));
  }

  /// <summary>
  /// Seeks past a raw span in both readings: each journal loses the tokens reaching into the span and
  /// each lexer stands at its end, so neither reading ever asks the tokenizer to read what the grammar
  /// has already consumed raw — a term reading of <c>@*</c>, for one, is a syntax error in itself.
  /// </summary>
  /// <summary>
  /// Seeks past a raw span and states it: the span belongs to no journal entry, so the end is recorded
  /// as an effect for a mark restored below it to take the span back — raw text can be read again, and
  /// a reader at a rolled-back mark must see the span's start, not its end.
  /// </summary>
  private void SeekRaw(int spanStart, int target) {
    this.SeekRawOne(this._termLexer, this._termJournal, spanStart, target);
    this.SeekRawOne(this._operatorLexer, this._operatorJournal, spanStart, target);
    var saved = this._rawAfter;
    this._rawAfter = target;
    this._effects.Add((target, () => this._rawAfter = saved, () => this._rawAfter = target, nameof(this.SeekRaw)));
  }

  private void SeekRawOne(PerlLexer lexer, List<PerlToken> journal, int spanStart, int target) {
    while (journal.Count > 0 && journal[^1].End > spanStart)
      journal.RemoveAt(journal.Count - 1);

    lexer.Position = target;
  }

  /// <summary>The postfix dereference <c>->@*</c>, <c>->%*</c>, <c>->$*</c>, <c>->&amp;*</c>, <c>->**</c>: two raw characters.</summary>
  private PerlToken? ReadArrowStar() {
    var lexer = this.ActiveLexer;
    var at = this.RawStart();
    var c = lexer.At(at);
    if (c is '@' or '%' or '$' or '&' or '*' && lexer.At(at + 1) == '*') {
      this.SeekRaw(at, at + 2);
      return new PerlToken(PerlTokenKind.Operator, c.ToString(), at, at + 2, lexer.LineAt(at));
    }

    return null;
  }

  /// <summary>The last index of a dereference, <c>->$#*</c>: three raw characters.</summary>
  private PerlToken? ReadArrowIndexStar() {
    var lexer = this.ActiveLexer;
    var at = this.RawStart();
    if (lexer.At(at) == '$' && lexer.At(at + 1) == '#' && lexer.At(at + 2) == '*') {
      this.SeekRaw(at, at + 3);
      return new PerlToken(PerlTokenKind.Operator, "$#*", at, at + 3, lexer.LineAt(at));
    }

    return null;
  }

  /// <summary>The sigil of a dereferenced slice, <c>->@[</c> or <c>->%{</c>: the sigil alone is raw.</summary>
  private PerlToken? ReadArrowSigil() {
    var lexer = this.ActiveLexer;
    var at = this.RawStart();
    var c = lexer.At(at);
    if (c is '@' or '%' && lexer.At(at + 1) is '[' or '{') {
      this.SeekRaw(at, at + 1);
      return new PerlToken(PerlTokenKind.Operator, c.ToString(), at, at + 1, lexer.LineAt(at));
    }

    return null;
  }

  /// <summary>The end of a statement: the semicolon, or nothing where a block close or the end follows (<c>EndStatement</c>).</summary>
  private PerlToken? ReadSoftSemiTerm() {
    var token = this.Peek();
    if (token.Is(";"))
      return this.TokenAt(this.Mark++);

    if (token.Is("}") || token.Kind == PerlTokenKind.End)
      return new PerlToken(PerlTokenKind.Operator, ";", token.Start, token.Start, token.Line);

    return null;
  }

  // ---- predicates ----

  private bool var_hash_tight() {
    var token = this.Peek();
    return (token.Is("[") || token.Is("{")) && !token.SpaceBefore;
  }

  private bool var_glob_brace() {
    var token = this.Peek();
    return token.Is("{") && !token.SpaceBefore;
  }

  /// <summary>Whether the aggregate before the position takes a chained subscript at all: an element, slice or call.</summary>
  private bool Subscripted => this.Chain is PerlElement or PerlSlice or PerlCallReference;

  private bool sub_element() => this.Subscripted && this.Peek().Is("[");

  private bool sub_brace() => this.Subscripted && this.Chain is not PerlSlice && this.Peek().Is("{");

  /// <summary>Whether the character at the position lexes as the bracket the alternative expects — the
  /// sigil forms before it consumed raw, and the lexer would break on a bare <c>@</c> or <c>%</c>.</summary>
  private bool arrow_bracket() => this.ActiveLexer.At(this.RawStart()) == '[';

  private bool arrow_brace() => this.ActiveLexer.At(this.RawStart()) == '{';

  private bool sub_call() => this.Subscripted && this.Chain is PerlCallReference or PerlElement && this.Peek().Is("(");

  /// <summary>A file test with nothing that could be its operand stands for <c>$_</c> (<c>ParseFileTest</c>).</summary>
  private bool filetest_alone() => !this.can_start_term();

  /// <summary>Whether a token read as a term can start one, as the hand parser's <c>CanStartTerm</c> reads it.</summary>
  private bool can_start_term() {
    this.EnterTerm();
    var token = this.Peek();
    var result = this.CanStartTermOf(token);
    this.LeaveTerm();
    return result;
  }

  private bool CanStartTermOf(PerlToken token) => token.Kind switch {
    PerlTokenKind.End => false,
    PerlTokenKind.Word => token.AutoQuoted || token.Text == "x" || !PerlWordSets.IsOperatorWord(token.Text, this.Feature("isa")),
    PerlTokenKind.Operator => PerlWordSets.TermOperators.Contains(token.Text),
    _ => true,
  };

  /// <summary>The sub registry: prototypes decide a bareword's call form. Empty until the named subs land with #1616's word rules.</summary>
  private sealed record KnownSub(string? Prototype, bool Imported);

  private readonly Dictionary<string, KnownSub> _subs = new(StringComparer.Ordinal);

  private string Qualify(string name) => name.Contains("::", StringComparison.Ordinal) ? name : this.Package + "::" + name;

  private bool IsKnownSub(string name) => this._subs.ContainsKey(this.Qualify(name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name));

  /// <summary>
  /// The known sub behind a word: the registry first, then the exports of a module the file used —
  /// a module's exported prototypes answer even for names the import did not list.
  /// </summary>
  private KnownSub? FindSub(string name) {
    var qualified = this.Qualify(Rooted(name));
    if (this._subs.TryGetValue(qualified, out var known))
      return known;
    if (!name.Contains("::", StringComparison.Ordinal))
      return null;
    var split = qualified.LastIndexOf("::", StringComparison.Ordinal);
    var module = qualified[..split];
    if (!this._usedModules.Contains(module))
      return null;
    var shortName = qualified[(split + 2)..];
    if (PerlPragmas.ExportedPrototype(module, shortName) is { } prototype)
      return new KnownSub(prototype, true);
    return PerlPragmas.DefaultExports(module) is { } exports && exports.Contains(shortName) ? new KnownSub(null, true) : null;
  }

  /// <summary>The word the known-sub call rules run for; their guards read the sub its reader found.</summary>
  private KnownSub? _knownSub;

  /// <summary>The raw name the sub head's reader scanned, for the alias guard and the qualification.</summary>
  private bool _quotedWords;
  private string _subName = "";

  /// <summary>The attribute names the sub head's readers scanned, in the order they were read.</summary>
  private List<string> _subAttrs = [];

  /// <summary>The sub definitions the file carries, in the order perl hoists them.</summary>
  private readonly List<PerlSubDeclaration> _defined = [];

  /// <summary>Whether a builtin is a keyword where it stands: feature keywords only with their feature; <c>CORE::</c> always.</summary>
  private bool IsActiveBuiltin(string name, bool core)
    => core || !PerlWordSets.FeatureKeywords.TryGetValue(name, out var feature) || this.Feature(feature);

  /// <summary>The token at the mark, re-spelled: what a <c>CORE::</c>-stripped keyword reads as, journal left as it is.</summary>
  private PerlToken ConsumedAs(PerlToken token, string text) {
    this.Mark++;
    return new PerlToken(token.Kind, text, token.Start, token.End, token.Line);
  }

  /// <summary>
  /// The print-like keyword: <c>print</c>, <c>printf</c>, <c>say</c>, <c>exec</c>, <c>system</c>, the
  /// <c>CORE::</c> spelling stripped as the hand parser strips it. Where it consumes, the three
  /// printing ones run perl's <c>checkcomma</c>, which the hand runs before the arguments.
  /// </summary>
  private PerlToken? ReadPrintWord() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return null;

    var core = token.Text.StartsWith("CORE::", StringComparison.Ordinal);
    var name = core ? token.Text[6..] : token.Text;
    if (core && name.Contains("::", StringComparison.Ordinal)
        || name is not ("print" or "printf" or "say" or "exec" or "system")
        || !this.IsActiveBuiltin(name, core))
      return null;

    var result = core ? this.ConsumedAs(token, name) : this.TokenAt(this.Mark++);
    if (name is "print" or "printf" or "say")
      this.CheckCommaAfterWord("filehandle", token.Line);
    return result;
  }

  /// <summary>The bareword filehandle of a print-like call, guarded as the hand <c>IsHandleWord</c>.</summary>
  private PerlToken? ReadHandleWord() {
    var token = this.Peek();
    return token is { Kind: PerlTokenKind.Word, AutoQuoted: false } && this.IsHandleWord(token) ? this.TokenAt(this.Mark++) : null;
  }

  /// <summary>The scalar filehandle of a print-like call, guarded as the hand <c>IsHandleVariable</c>.</summary>
  private PerlToken? ReadHandleVar() {
    var token = this.Peek();
    return token is { Kind: PerlTokenKind.Variable, Sigil: '$' } && this.IsHandleVariable(token) ? this.TokenAt(this.Mark++) : null;
  }

  /// <summary>
  /// The word read as a builtin of the shape that follows it: active where it stands (its feature on,
  /// or <c>CORE::</c>), with the <c>CORE::</c> stripped as <c>ParseWord</c> strips it.
  /// </summary>
  private bool BuiltinWord(out string name, out bool core) {
    var token = this.Peek();
    name = "";
    core = false;
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return false;
    core = token.Text.StartsWith("CORE::", StringComparison.Ordinal);
    var stripped = core ? token.Text[6..] : token.Text;
    if (core && stripped.Contains("::", StringComparison.Ordinal) || !PerlBuiltins.IsBuiltin(stripped) || !this.IsActiveBuiltin(stripped, core))
      return false;
    // A weak builtin word the registry knows is a sub call, not a builtin (ParseWord's `known is null || IsStrong`).
    if (!core && !PerlBuiltins.IsStrong(stripped) && this.FindSub(stripped) is not null)
      return false;
    name = stripped;
    return true;
  }

  /// <summary>The builtin word consumed, re-spelled when the prefix was stripped.</summary>
  private PerlToken ConsumeBuiltin(string name) {
    var token = this.Peek();
    return token.Text == name ? this.TokenAt(this.Mark++) : this.ConsumedAs(token, name);
  }

  /// <summary>A builtin of the named-unary shape: the hand's explicit group, or a one-slot prototype.</summary>
  private PerlToken? ReadUnaryBuiltinWord() {
    if (!this.BuiltinWord(out var name, out _) || !(UnaryBuiltins.Contains(name) || PerlBuiltins.Shape(name) == PerlBuiltinShape.Unary))
      return null;
    var saved = this._builtinName;
    var result = this.ConsumeBuiltin(name);
    this._builtinName = name;
    this.Record(() => this._builtinName = saved, () => this._builtinName = name);
    return result;
  }

  /// <summary>
  /// A builtin of the term shape: no arguments, only the optional empty parentheses. The bare
  /// <c>dump</c> is not one of them — only its <c>CORE::</c> spelling is the builtin today.
  /// </summary>
  private PerlToken? ReadTermBuiltinWord() {
    if (!this.BuiltinWord(out var name, out var core) || PerlBuiltins.Shape(name) != PerlBuiltinShape.Term)
      return null;
    return name == "dump" && !core ? null : this.ConsumeBuiltin(name);
  }

  /// <summary>
  /// A builtin of the list shape. The other shapes' rules stand before it in the grammar's order, so
  /// the refusals, the block heads and <c>require</c> need excluding here: they would otherwise read as
  /// list operators through their special prototypes. So do the words the hand intercepts before its
  /// shape fallback — the statement keywords, the keywords whose rules are still coming, and the phase
  /// and subroutine-block words, whose term form is a bareword; only <c>CORE::</c> escapes the first
  /// two, exactly as it escapes the hand's <c>ParseKeywordTerm</c>.
  /// </summary>
  private PerlToken? ReadListBuiltinWord() {
    if (!this.BuiltinWord(out var name, out var core) || RefusedBuiltins.Contains(name) || BlockBuiltins.Contains(name) || name == "require")
      return null;
    if (BlockWords.Contains(name) || !core && (KeywordStatements.Contains(name) || PendingKeywords.Contains(name)))
      return null;
    if (PerlBuiltins.Shape(name) is PerlBuiltinShape.Unary or PerlBuiltinShape.Term || UnaryBuiltins.Contains(name))
      return null;
    var saved = this._builtinName;
    var result = this.ConsumeBuiltin(name);
    this._builtinName = name;
    this.Record(() => this._builtinName = saved, () => this._builtinName = name);
    return result;
  }

  private PerlToken? ReadRequireWord() {
    if (!this.BuiltinWord(out var name, out _) || name != "require")
      return null;
    return this.ConsumeBuiltin(name);
  }

  /// <summary>
  /// The list-with-block keyword <c>sort</c>, <c>map</c>, <c>grep</c>, <c>any</c>, <c>all</c>. <c>sort</c>
  /// runs perl's <c>checkcomma</c> for a sub name, which the hand runs before the block or sub-name head.
  /// </summary>
  private PerlToken? ReadBlockBuiltinWord() {
    if (!this.BuiltinWord(out var name, out _) || !BlockBuiltins.Contains(name))
      return null;
    var saved = this._builtinName;
    var result = this.ConsumeBuiltin(name);
    this._builtinName = name;
    if (name == "sort")
      this.CheckCommaAfterWord("subroutine name", result.Line);
    this.Record(() => this._builtinName = saved, () => this._builtinName = name);
    return result;
  }

  /// <summary>The sub-name head of <c>sort SUBNAME LIST</c>: a plain word with a term after it.</summary>
  private PerlToken? ReadSortWordHandle() {
    var token = this.Peek();
    if (this._builtinName != "sort" || token is not { Kind: PerlTokenKind.Word, AutoQuoted: false }
        || PerlBuiltins.IsBuiltin(token.Text) || !this.StartsTermAfter(token.End))
      return null;
    return this.TokenAt(this.Mark++);
  }

  /// <summary>The scalar sub-name head of <c>sort $sub LIST</c>: a scalar with a term after it.</summary>
  private PerlToken? ReadSortVarHandle() {
    var token = this.Peek();
    if (this._builtinName != "sort" || token is not { Kind: PerlTokenKind.Variable, Sigil: '$' } || !this.StartsTermAfter(token.End))
      return null;
    return this.TokenAt(this.Mark++);
  }

  /// <summary>Whether a term begins right after <c>position</c>, as the hand <c>StartsTermAfter</c> reads it.</summary>
  private bool StartsTermAfter(int position) {
    var lexer = this.ActiveLexer;
    var after = lexer.SkipSpace(position);
    if (after == position)
      return false;
    var c = lexer.At(after);
    return "$@(%\"'".Contains(c) || char.IsAsciiDigit(c)
        || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !(c == 'x' && !PerlLexer.IsWordChar(lexer.At(after + 1), this._scope.Utf8));
  }

  /// <summary>The module name of <c>require Foo::Bar</c>: a plain word that is no builtin and no known sub.</summary>
  private PerlToken? ReadModuleWord() {
    var token = this.Peek();
    return token is { Kind: PerlTokenKind.Word, AutoQuoted: false } && !PerlBuiltins.IsBuiltin(token.Text) && !this.IsKnownSub(token.Text)
      ? this.TokenAt(this.Mark++)
      : null;
  }

  private PerlToken? ReadRefusedBuiltinWord() {
    if (!this.BuiltinWord(out var name, out _) || !RefusedBuiltins.Contains(name))
      return null;
    return this.ConsumeBuiltin(name);
  }

  /// <summary>
  /// The <c>CORE::</c> spelling of what is no keyword, or of one whose feature the parser does not
  /// have: the hand answers both before its keyword terms, so the rule that reads this stands before
  /// every word rule that could take the token. A name still holding a <c>::</c> behind the prefix is
  /// no keyword attempt at all.
  /// </summary>
  private PerlToken? ReadCoreRefusal() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted || !token.Text.StartsWith("CORE::", StringComparison.Ordinal))
      return null;
    var name = token.Text[6..];
    if (name.Contains("::", StringComparison.Ordinal) || PerlBuiltins.IsBuiltin(name) && !SwitchWords.Contains(name))
      return null;
    return this.TokenAt(this.Mark++);
  }

  /// <summary>
  /// A word of its own: no keyword, no autoquoted string, and none of the words with a rule of their
  /// own. The reader states the name, as an effect the discarded alternative gives back, for the
  /// indirect forms' guards read it after the word is gone.
  /// </summary>
  private PerlToken? ReadBareWord() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted || this.IsRefusedKeyword(token.Text))
      return null;

    var saved = this._bareName;
    var result = this.TokenAt(this.Mark++);
    this._bareName = token.Text;
    this.Record(() => this._bareName = saved, () => this._bareName = token.Text);
    return result;
  }

  /// <summary>Whether the word is a keyword no word rule may read: the pending ones and the terms that refuse.</summary>
  private bool IsRefusedKeyword(string name) => PendingKeywords.Contains(name) || KeywordStatements.Contains(name) || name == "dump";

  /// <summary>
  /// The word of a known sub, kept in <c>_knownSub</c> for the shape guards as an effect the discarded
  /// alternative gives back. A strong builtin stays a builtin; a word before a spaceless <c>-&gt;</c>
  /// is a class name while its prototype is no empty one, and reads no call.
  /// </summary>
  private PerlToken? ReadKnownWord() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted || this.IsRefusedKeyword(token.Text))
      return null;
    var known = this.FindSub(token.Text);
    if (known is null || PerlBuiltins.IsBuiltin(token.Text) && PerlBuiltins.IsStrong(token.Text))
      return null;

    var mark = this.Mark;
    this.Mark++;
    var classArrow = this.Peek().Is("->") && !this.Peek().SpaceBefore && known.Prototype != "";
    this.Mark = mark;
    if (classArrow)
      return null;

    var saved = this._knownSub;
    var result = this.TokenAt(this.Mark++);
    this._knownSub = known;
    this.Record(() => this._knownSub = saved, () => this._knownSub = known);
    return result;
  }

  private bool proto_empty() => this._knownSub!.Prototype == "";

  private bool proto_unary()
    => this._knownSub!.Prototype is { } prototype && PerlBuiltins.ShapeOf(prototype) == PerlBuiltinShape.Unary && !prototype.StartsWith("&", StringComparison.Ordinal);

  private bool known_block_head()
    => this._knownSub!.Prototype is { } prototype && prototype.StartsWith("&", StringComparison.Ordinal)
      || this._knownSub!.Prototype is null && this._knownSub!.Imported;

  /// <summary>What a block argument may be followed by: the prototype's remaining slots, with a term to fill them.</summary>
  private bool known_block_tail() => this._knownSub!.Prototype is { Length: > 1 } && this.can_start_term();

  private bool known_can_start_term() => this.can_start_term();

  /// <summary>The class of an indirect object: a plain word that could name a class where the hand's <c>IndirectClass</c> agrees.</summary>
  private PerlToken? ReadIndirectClassWord() {
    var token = this.Peek();
    return token is { Kind: PerlTokenKind.Word, AutoQuoted: false } && this.IndirectClass(token) ? this.TokenAt(this.Mark++) : null;
  }

  /// <summary>The invocant of an indirect object held in a scalar.</summary>
  private PerlToken? ReadIndirectVarWord()
    => this.Peek() is { Kind: PerlTokenKind.Variable, Sigil: '$' } ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The token a statement starts on, peeked as the hand peeks it before it decides what the statement
  /// is. Nothing begins a statement at the end of the file, which is where the statement loop stops.
  /// </summary>
  /// <summary>
  /// The peek the hand reads at a statement start. The end closes the file but not a block — the hand's
  /// <c>ParseStatements</c> says <c>missing right curly bracket</c> when it runs out of file inside one —
  /// and a brace the other way closes no block at the file level: <c>unmatched right curly bracket</c>.
  /// </summary>
  private PerlToken? ReadStatementHead() {
    this.ExpectTermStart();
    var token = this.Peek();
    if (token.Kind == PerlTokenKind.End)
      return this._scope.Parent is null || this._embeddedParse ? null : throw this.FailHere("missing right curly bracket");
    if (token.Is("}") && this._scope.Parent is null && !this._embeddedParse)
      throw this.FailHere("unmatched right curly bracket");
    return token;
  }

  /// <summary>
  /// A statement begins in term context. The term reading that filled up to here may have lexed the
  /// statement's first token blind, reading <c>%</c>, <c>&amp;</c>, <c>*</c>, <c>/</c>, <c>&lt;</c>
  /// or <c>-</c> as an operator where the statement starts a sigil, a regex, a glob or a file test:
  /// after a block's <c>}</c> the scan sees a closing term, where the grammar opens the next one.
  /// Re-lex in expect-term context; where it decides otherwise, repoint the reading there - no outer
  /// frame holds a mark past a statement's start, and results memoized under the stale reading no
  /// longer stand.
  /// </summary>
  private void ExpectTermStart() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Operator || token.Text is not ("%" or "&" or "*" or "/" or "<" or "-"))
      return;

    var saved = this._termLexer.Position;
    var fresh = this._termLexer.PeekTermStart(token.Start);
    if (fresh.Kind == PerlTokenKind.Operator && fresh.Text == token.Text) {
      this._termLexer.Position = saved;
      return;
    }

    // The seek drops the stale token and everything the blind reading carried past it; the reading
    // is armed again for the position it resumes at, since seeking clears the peek the check read.
    this.SeekRawOne(this._termLexer, this._termJournal, token.Start, token.Start);
    this._termLexer.PeekTermStart(token.Start);
    this._termJournal.Add(this._termLexer.Next(term: true));
    this.NextWorld();
  }

  private PerlSyntaxException FailHere(string message) => new($"syntax error: {message}", this.Peek().Line);

  /// <summary>
  /// The word <c>package</c> where a statement begins. Read bare, in the ambient reading: the name it
  /// introduces consumes raw, and a mode switch before that would fill the other reading through the
  /// name — an apostrophe-rooted one would ask the term lexer for a quote that has no end.
  /// </summary>
  private PerlToken? ReadPackageKeyword()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "package", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The package or module name, read raw: a name is nothing the two readings disagree about, so the
  /// lexer is never asked. The block rule enters its scope under the name, so the reader states it as an
  /// effect the discarded alternative gives back.
  /// </summary>
  private PerlToken? ReadPackageName()
    => this.TryScanRawName(out var name, out var start, out var end) ? this.PackageNameAs(name, start, end) : null;

  /// <summary>
  /// The module name of a <c>use</c> or <c>no</c>, read raw exactly as the package name is. A module
  /// that rewrites the grammar of the rest of the file refuses here, at the point the hand refuses it —
  /// the words after it would parse under rules the module had already changed.
  /// </summary>
  private PerlToken? ReadUseModule() {
    if (!this.TryScanRawName(out var name, out var start, out var end))
      return null;
    if (PerlPragmas.ChangesGrammar(name))
      throw new PerlUnsupportedException($"the module {name}, which changes the grammar of the file", this.ActiveLexer.LineAt(start));
    return this.RawWordAs(name, start, end);
  }

  /// <summary>
  /// Scans a package or module name at the raw position exactly as the hand's <c>ReadIdentifier</c>
  /// scans it. A name rooted at the apostrophe or at the double colon belongs to the global package.
  /// </summary>
  private bool TryScanRawName(out string name, out int start, out int end) {
    var lexer = this.ActiveLexer;
    start = this.RawStart();
    var c = lexer.At(start);
    if (c == '\'' && this.Feature("apostrophe_as_package_separator") && PerlLexer.IsIdentifierStart(lexer.At(start + 1), this._scope.Utf8)) {
      end = lexer.ScanIdentifier(start + 1);
      name = "main::" + lexer.IdentifierText(start + 1, end);
      return true;
    }

    if (!(PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && lexer.At(start + 1) == ':')) {
      end = 0;
      name = "";
      return false;
    }

    end = lexer.ScanIdentifier(start);
    var text = lexer.IdentifierText(start, end);
    name = text.StartsWith("::", StringComparison.Ordinal) ? "main" + text : text;
    return true;
  }

  /// <summary>Makes a word of a raw span: both readings stand past it, for neither may ever lex what raw consumed.</summary>
  private PerlToken RawWordAs(string name, int start, int end) {
    var line = this.ActiveLexer.LineAt(start);
    this.SeekRaw(start, end);
    return new PerlToken(PerlTokenKind.Word, name, start, end, line);
  }

  private PerlToken PackageNameAs(string name, int start, int end) {
    var token = this.RawWordAs(name, start, end);
    var saved = this._packageName;
    this._packageName = name;
    this.Record(() => this._packageName = saved, () => this._packageName = name);
    return token;
  }

  /// <summary>The version of a package or module: a number or a v-string, as the hand takes either.</summary>
  private PerlToken? ReadPackageVersionTerm()
    => this.Peek().Kind is PerlTokenKind.Number or PerlTokenKind.Version ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The word <c>use</c> or <c>no</c> where a statement begins. Read bare like the package keyword: the
  /// module name it introduces consumes raw, and a mode switch before that would fill a reading through
  /// it — an apostrophe-rooted name would ask the term lexer for a quote that has no end.
  /// </summary>
  private PerlToken? ReadUseKeyword()
    => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } word && (word.Text == "use" || word.Text == "no") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The perl a <c>use</c> demands: a number or a v-string, as the hand takes either.</summary>
  private PerlToken? ReadUseVersionTerm()
    => this.Peek().Kind is PerlTokenKind.Number or PerlTokenKind.Version ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>if</c> or <c>unless</c> where a statement begins.</summary>
  private PerlToken? ReadIfHead()
    => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } word && (word.Text == "if" || word.Text == "unless") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>while</c> or <c>until</c> where a statement begins.</summary>
  private PerlToken? ReadWhileHead()
    => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } word && (word.Text == "while" || word.Text == "until") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>for</c> or <c>foreach</c> where a statement begins.</summary>
  private PerlToken? ReadForHead()
    => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } word && (word.Text == "for" || word.Text == "foreach") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The paren of a loop header, forced at the point the hand expects it.</summary>
  private PerlToken? ReadForParenTerm() => this.Peek().Is("(") ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The declarator of a loop variable — <c>my</c>, <c>our</c>, <c>state</c>, the <c>CORE::</c> spellings
  /// included. Unlike the declaration keyword it never takes <c>local</c>, and <c>state</c> needs no
  /// feature here, for the hand's loop set is exactly these words; it states the declarator name as the
  /// declaration keyword's effect does, so the items declare under it.
  /// </summary>
  private PerlToken? ReadForDeclWord() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return null;

    var core = token.Text.StartsWith("CORE::", StringComparison.Ordinal);
    var name = core ? token.Text[6..] : token.Text;
    if (name.Contains("::", StringComparison.Ordinal) || name is not ("my" or "our" or "state"))
      return null;

    var saved = this._declName;
    var result = this.TokenAt(this.Mark++);
    this._declName = name;
    this.Record(() => this._declName = saved, () => this._declName = name);
    return result;
  }

  /// <summary>The plain scalar loop variable written without a declarator.</summary>
  private PerlToken? ReadForPlainVarTerm() => this.VariablePeek('$') ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// The token at a loop variable's place: the hand takes one token, whatever it is, and judges it
  /// after — only the separators and the closing paren it breaks its list on are not its business.
  /// </summary>
  private PerlToken? ReadForLoopVarTerm() {
    var token = this.Peek();
    if (token.Kind == PerlTokenKind.End || token.Is(")") || token.Is(","))
      return null;
    return this.TokenAt(this.Mark++);
  }

  /// <summary>The backslash of a loop that would alias through a reference.</summary>
  private PerlToken? ReadRefaliasTerm() => this.Peek().Is("\\") ? this.TokenAt(this.Mark++) : null;

  /// <summary>A phase name at a statement head, where the brace of its body follows.</summary>
  private PerlToken? ReadPhaseWord()
    => this.Peek() is { Kind: PerlTokenKind.Word, AutoQuoted: false } word
      && word.Text is "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK"
      && this.NextIsBrace(word.End) ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>try</c> where the <c>try</c> feature is on; without it the word is a bareword.</summary>
  private PerlToken? ReadTryWord()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "try", AutoQuoted: false } && this.Feature("try") ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>defer</c> where the <c>defer</c> feature is on.</summary>
  private PerlToken? ReadDeferWord()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "defer", AutoQuoted: false } && this.Feature("defer") ? this.TokenAt(this.Mark++) : null;

  /// <summary>
  /// A switch or class feature word at a statement head, where that feature is on — the hand parses
  /// the keyword, then refuses the feature it stands for.
  /// </summary>
  private PerlToken? ReadFeatureRefusal() {
    var token = this.Peek();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return null;

    return token.Text is "given" or "when" or "default" && this.Feature("switch")
      || token.Text is "class" or "field" or "method" or "ADJUST" && this.Feature("class")
      ? this.TokenAt(this.Mark++)
      : null;
  }

  /// <summary>The word <c>format</c> — perl's report format, which the hand refuses outright.</summary>
  private PerlToken? ReadFormatWord()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "format", AutoQuoted: false } ? this.TokenAt(this.Mark++) : null;

  /// <summary>The token at the catch variable's place: the hand takes one token, whatever it is, and judges it after.</summary>
  private PerlToken? ReadCatchVarTerm() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.End ? null : this.TokenAt(this.Mark++);
  }

  /// <summary>Whether the next raw character at the position is the given one, as the hand's <c>NextIs</c> reads it.</summary>
  private bool NextIsBrace(int position) => this.ActiveLexer.At(this.ActiveLexer.SkipSpace(position)) == '{';

  /// <summary>Whether an identifier — or a global root — starts at the position, as the hand's <c>NextIsIdentifier</c> reads it.</summary>
  private bool NextIsIdentifierRaw(int position) {
    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(position);
    var c = lexer.At(at);
    return PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && lexer.At(at + 1) == ':';
  }

  /// <summary>The word <c>sub</c> at a statement head, where a name follows it.</summary>
  private PerlToken? ReadSubHead()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "sub", AutoQuoted: false } word && this.NextIsIdentifierRaw(word.End) ? this.TokenAt(this.Mark++) : null;

  /// <summary>The name of a sub, scanned raw as the package name is; it states the name for the head's rules.</summary>
  private PerlToken? ReadSubName() {
    if (!this.TryScanRawName(out var name, out var start, out var end))
      return null;

    var saved = this._subName;
    var token = this.RawWordAs(name, start, end);
    this._subName = name;
    this.Record(() => this._subName = saved, () => this._subName = name);
    return token;
  }

  /// <summary>The word <c>sub</c> where no name follows it: an anonymous sub stands there.</summary>
  private PerlToken? ReadSubAnonWord()
    => this.Peek() is { Kind: PerlTokenKind.Word, Text: "sub", AutoQuoted: false } word && !this.NextIsIdentifierRaw(word.End) ? this.TokenAt(this.Mark++) : null;

  /// <summary>The word <c>AUTOLOAD</c> or <c>DESTROY</c> at a statement head, where the brace of its body follows.</summary>
  private PerlToken? ReadAutoloadWord() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.Word && !token.AutoQuoted
      && (token.Text == "AUTOLOAD" || token.Text == "DESTROY") && this.NextIsBrace(token.End) ? this.TokenAt(this.Mark++) : null;
  }

  /// <summary>The attributes of a sub, scanned as the declaration's are; each name keeps its argument list.</summary>
  private PerlToken? ReadSubAttributesTerm() {
    var lexer = this.ActiveLexer;
    var start = this.RawStart();
    var at = start;
    var names = new List<string>();
    while (true) {
      at = lexer.SkipSpace(at);
      if (!(lexer.At(at) == ':' && lexer.At(at + 1) != ':'))
        break;

      ++at;
      while (true) {
        var nameStart = lexer.SkipSpace(at);
        if (!PerlLexer.IsIdentifierStart(lexer.At(nameStart), this._scope.Utf8))
          break;

        var end = nameStart;
        while (PerlLexer.IsWordChar(lexer.At(end), this._scope.Utf8))
          ++end;

        at = end;
        var name = lexer.Text.Value[nameStart..end];
        if (lexer.At(at) == '(') {
          var (body, after) = lexer.ScanDelimited(at);
          name += "(" + body.Value + ")";
          at = after;
        }

        names.Add(name);
        var next = lexer.SkipSpace(at);
        if (lexer.At(next) == ':' && lexer.At(next + 1) != ':')
          at = next + 1;
      }
    }

    if (names.Count == 0)
      return null;

    var saved = this._subAttrs;
    List<string> merged = [.. saved, .. names];
    this._subAttrs = merged;
    this.Record(() => this._subAttrs = saved, () => this._subAttrs = merged);
    this.SeekRaw(start, at);
    return new PerlToken(PerlTokenKind.Word, "attributes", start, at, lexer.LineAt(start));
  }

  /// <summary>
  /// The prototype: the paren's slots read raw with their whitespace dropped — only while the signature
  /// feature keeps the paren from being one.
  /// </summary>
  private PerlToken? ReadPrototypeTerm() {
    if (this.Feature("signatures"))
      return null;

    var lexer = this.ActiveLexer;
    var spanStart = this.RawStart();
    var at = lexer.SkipSpace(spanStart);
    if (lexer.At(at) != '(')
      return null;

    var (body, after) = lexer.ScanDelimited(at);
    this.SeekRaw(spanStart, after);
    var prototype = new string([.. body.Value.Where(c => !char.IsWhiteSpace(c))]);
    return new PerlToken(PerlTokenKind.Word, prototype, at, after, lexer.LineAt(at));
  }

  /// <summary>A signature variable: a sigil with a lexical name, judged as the hand judges it.</summary>
  private PerlToken? ReadSigVarTerm()
    => this.Peek() is { Kind: PerlTokenKind.Variable, Sigil: char s } token && "$@%".Contains(s) && IsLexicalName(token.Text)
      ? this.TokenAt(this.Mark++)
      : null;

  /// <summary>The bare sigil of an anonymous signature parameter: the cast, or the sigil the signature context left standing alone.</summary>
  private PerlToken? ReadSigSigilTerm() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.Cast && token.Text is "$" or "@" or "%"
      || token is { Kind: PerlTokenKind.Variable, Sigil: char s } && s is '$' or '@' or '%' && token.Text.Length == 1 && token.Text[0] == s
      ? this.TokenAt(this.Mark++)
      : null;
  }

  /// <summary>
  /// The close of the parameter list: where the hand reads <c>ExpectOperator(")")</c> after the last
  /// parameter, so anything standing there is the hand's refusal of a signature parameter.
  /// </summary>
  private PerlToken? ReadSigEndTerm() {
    var token = this.Peek();
    if (token.Is(")"))
      return this.TokenAt(this.Mark++);
    throw this.UnexpectedAt(token, "a signature parameter");
  }

  /// <summary>Opens perl's signature context over the parameter list; a discarded list gives the depth back with its mark.</summary>
  private bool sig_open() {
    ++this._sigDepth;
    this.Mutate(() => --this._sigDepth, () => ++this._sigDepth);
    return true;
  }

  /// <summary>Lowers the signature context for a default expression, where perl reads the punctuation variables again.</summary>
  private bool sig_off() {
    --this._sigDepth;
    this.Mutate(() => ++this._sigDepth, () => --this._sigDepth);
    return true;
  }

  /// <summary>Closes the signature context and lays the parameters out in the hand's order.</summary>
  private List<PerlParameter> SigClose(PerlParameter? first, List<List<PerlParameter>> chunks) {
    --this._sigDepth;
    this.Mutate(() => ++this._sigDepth, () => --this._sigDepth);
    return this.ConcatParams(first is null ? chunks : [[first], .. chunks]);
  }

  /// <summary>Raises the signature context again after a default expression, for the parameters that follow.</summary>
  private SigDefaultInfo SigExprClose(SigDefaultInfo info) {
    ++this._sigDepth;
    this.Mutate(() => --this._sigDepth, () => ++this._sigDepth);
    return info;
  }

  /// <summary>The hand's refusal of a sub without a body, at the token where the body should stand.</summary>
  private PerlToken? RefuseSubBodyPeek() => throw this.UnexpectedAt(this.Peek(), "a sub body");

  /// <summary>
  /// The version after a module name — a version only while no comma follows it, for a number that
  /// starts a comma list is the first import and not a version.
  /// </summary>
  private PerlToken? ReadUseImportVersionTerm()
    => this.Peek() is { Kind: PerlTokenKind.Number or PerlTokenKind.Version } token && !this.FollowedByComma(token.End) ? this.TokenAt(this.Mark++) : null;

  /// <summary>Whether a comma or a fat comma follows the position, read raw as the hand reads it.</summary>
  private bool FollowedByComma(int position) {
    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(position);
    return lexer.At(at) == ',' || lexer.At(at) == '=' && lexer.At(at + 1) == '>';
  }

  /// <summary>
  /// The token an import expression starts on: neither the end of the statement nor the end of the
  /// file, where the hand takes the module with no imports at all.
  /// </summary>
  private PerlToken? ReadUseImportHead() {
    var token = this.Peek();
    return token.Kind == PerlTokenKind.End || token.Is(";") || token.Is("}") ? null : token;
  }

  /// <summary>
  /// Refuses a comma after the word that follows <c>print</c>, <c>printf</c>, <c>say</c> or <c>sort</c>
  /// (perl's <c>checkcomma</c>), read from the raw text exactly as the hand reads it.
  /// </summary>
  private void CheckCommaAfterWord(string what, int line) {
    var lexer = this.ActiveLexer;
    var start = lexer.SkipSpace(this.RawStart());
    if (lexer.At(start) == '(')
      start = lexer.SkipSpace(start + 1);
    if (!PerlLexer.IsIdentifierStart(lexer.At(start), this._scope.Utf8))
      return;
    var end = start;
    while (PerlLexer.IsWordChar(lexer.At(end), this._scope.Utf8))
      ++end;
    if (lexer.At(lexer.SkipSpace(end)) != ',')
      return;
    var word = lexer.Text.Value[start..end];
    if (!PerlBuiltins.IsBuiltin(word) && !StatementKeywords.Contains(word) && !this.IsKnownSub(word))
      throw new PerlSyntaxException($"syntax error: No comma allowed after {what}", line);
  }

  private bool IsHandleWord(PerlToken token) {
    if (PerlBuiltins.IsBuiltin(token.Text) && this.IsActiveBuiltin(token.Text, false) || this.IsKnownSub(token.Text) || token.Text.StartsWith("CORE::", StringComparison.Ordinal))
      return false;
    var lexer = this.ActiveLexer;
    var after = lexer.SkipSpace(token.End);
    var c = lexer.At(after);
    if (c is ';' or ')' or '\0' or '}')
      return IsUpperIdentifier(token.Text);
    if ("(,=.?:[{".Contains(c) || c == '-' && lexer.At(after + 1) == '>')
      return false;
    if (after == token.End)
      return false;
    return "\"'`$@\\<-+%&".Contains(c) || char.IsAsciiLetterOrDigit(c) || c == '_';
  }

  private static bool IsUpperIdentifier(string text) {
    foreach (var c in text)
      if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '_' or ':'))
        return false;
    return true;
  }

  private bool IsHandleVariable(PerlToken token) {
    if (!IsLexicalName(token.Text) && !char.IsAsciiLetter(token.Text[0]) && token.Text[0] != '_')
      return false;
    var lexer = this.ActiveLexer;
    var end = token.End;
    var after = lexer.SkipSpace(end);
    if (after == end)
      return false;
    var c = lexer.At(after);
    var c1 = lexer.At(after + 1);
    if (c is '"' or '\'' or '`' or '$' or '@' or '\\' or '(')
      return true;
    if (char.IsAsciiDigit(c))
      return true;
    if (c == '<')
      return c1 == '<' ? PerlLexer.IsIdentifierStart(lexer.At(after + 2), false) || "\"'~".Contains(lexer.At(after + 2)) : c1 is '$' or '>' || PerlLexer.IsIdentifierStart(c1, false);
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8)) {
      var wordEnd = lexer.ScanIdentifier(after);
      var word = lexer.Text.Value[after..wordEnd];
      return !PerlWordSets.IsOperatorWord(word, true);
    }
    return false;
  }

  /// <summary>Whether the declaration keyword read as <c>local</c>, whose operand is a plain unary, not a list.</summary>
  private bool is_local_kw() => this._declName == "local";

  /// <summary>Whether the list-with-block keyword reads <c>{</c> always as a block (never an anonymous hash).</summary>
  private bool name_is_sort_any_all() => this._builtinName is "sort" or "any" or "all";

  /// <summary>Whether <c>map</c>/<c>grep</c> take their expression-first head here: a term that is not the close paren.</summary>
  private bool map_grep_first() {
    if (this._builtinName is not ("map" or "grep"))
      return false;
    this.EnterTerm();
    var token = this.Peek();
    var result = !token.Is(")") && this.CanStartTermOf(token);
    this.LeaveTerm();
    return result;
  }

  /// <summary>
  /// A block head of <c>sort</c>/<c>map</c>/<c>grep</c>/<c>any</c>/<c>all</c>, checked as the hand checks
  /// it at the peek after the block: a comma stands where the list belongs, not between the block and it.
  /// </summary>
  private BlockHeadInfo BlockHeadChecked(PerlBlock block) {
    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(this.RawStart());
    if (lexer.At(at) == ',')
      throw new PerlSyntaxException("syntax error near \",\", expected the list after the block", lexer.LineAt(at));
    return new BlockHeadInfo(block, null, null);
  }

  /// <summary>
  /// Whether the map/grep first argument of the parenthesized form ends where the hand demands: the
  /// comma it takes, or the close paren that ends the call without a list at all.
  /// </summary>
  private bool map_sep_ok() {
    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(this.RawStart());
    var c = lexer.At(at);
    if (c is ',' or ')' || c == '=' && lexer.At(at + 1) == '>')
      return true;
    throw new PerlSyntaxException(
      $"syntax error near \"{lexer.Text.Value[at..Math.Min(at + 4, lexer.End)]}\", expected ',' after the first argument of {this._builtinName}",
      lexer.LineAt(at));
  }

  /// <summary>The hand's refusal where an arrow finds neither a method name nor a subscript.</summary>
  private bool arrow_operand() => throw this.UnexpectedAt(this.Peek(), "a method name or subscript");

  /// <summary>Whether a parenthesized list has more before its close.</summary>
  private bool before_paren_close() {
    this.EnterTerm();
    var result = !this.Peek().Is(")");
    this.LeaveTerm();
    return result;
  }

  /// <summary>Whether a command-form list has arguments: a term begins at the position.</summary>
  private bool has_command_term() => this.can_start_term();

  /// <summary>Whether what follows the declaration keyword is what the hand refuses: a lexical sub or a declared reference.</summary>
  private bool decl_refused() {
    this.EnterTerm();
    var token = this.Peek();
    var result = token.Kind == PerlTokenKind.Word && token.Text == "sub" || token.Is("\\");
    this.LeaveTerm();
    return result;
  }

  /// <summary>Whether a loop jump or <c>goto</c> takes an expression operand here, as <c>ParseLoopJump</c> asks it.</summary>
  private bool has_operand() {
    this.EnterTerm();
    var token = this.Peek();
    var result = this.CanStartTermOf(token) && !token.Is("{");
    this.LeaveTerm();
    return result;
  }

  /// <summary>
  /// Whether the builtin at the word reads an operand: <c>shift</c>, <c>pop</c>, <c>getc</c>, <c>umask</c>
  /// and <c>undef</c> leave a <c>//</c> to the operator tiers, where it reads as defined-or — read from
  /// the raw text, for the term reading of <c>//</c> would already lex it as the empty pattern.
  /// </summary>
  private bool unary_operand_coming() {
    if (this._builtinName is "shift" or "pop" or "getc" or "umask" or "undef") {
      var lexer = this.ActiveLexer;
      var at = lexer.SkipSpace(this.RawStart());
      if (lexer.At(at) == '/' && lexer.At(at + 1) == '/')
        return false;
    }

    return this.can_start_term();
  }

  /// <summary>
  /// Whether the word just read can head an indirect object: something follows it, which is neither an
  /// operator read after any word nor one whose meaning turns on how the word is defined — the checks
  /// <c>ParseBareword</c> makes before it looks for an invocant, and answers a string when they say one.
  /// A qualified word is never the head of an indirect object.
  /// </summary>
  private bool indirect_head() {
    var lexer = this.ActiveLexer;
    var end = this.RawOf(base.Mark);
    var at = lexer.SkipSpace(end);
    if (at == end)
      return false;
    var c = lexer.At(at);
    return !this.IsOperatorAfterBareword(c, at) && !this.IsAmbiguousAfterBareword(c, at)
        && !this._bareName.Contains("::", StringComparison.Ordinal);
  }

  /// <summary>
  /// Whether the word can head an indirect class: an unknown import could define the word or export the
  /// class, which is where the hand stops reading <c>new Foo</c> as a call.
  /// </summary>
  private bool indirect_class_head() => this.indirect_head() && !this.MayImport;

  /// <summary>
  /// Whether <c>word $var</c> with nothing after the variable is still an indirect call: without an
  /// invocant shape after it, only the certainty that no import defines the word settles it.
  /// </summary>
  private bool indirect_var_bare() => !this.MayImport;

  /// <summary>The operators after a word whose reading turns on whether the word is a sub — which, as long as no module is in play, it is not.</summary>
  private bool IsAmbiguousAfterBareword(char c, int at)
    => c is '-' or '+' or '/' or '<' or '*' or '%' or '&' || c == '.' && char.IsAsciiDigit(this.ActiveLexer.At(at + 1));

  /// <summary>Whether what follows a bareword is an operator perl would read as one after a word it does not know as a sub.</summary>
  private bool IsOperatorAfterBareword(char c, int at) {
    var lexer = this.ActiveLexer;
    var c1 = lexer.At(at + 1);
    switch (c) {
      case '\0' or ';' or ')' or ']' or '}' or ',' or ':' or '=' or '.' or '|' or '^' or '>' or '?':
        return true;
      case '!' when c1 is '=' or '~':
        return true;
      case '~' when c1 == '~':
        return true;
      case '<' when c1 is '=' or '<' && !"\"'~".Contains(lexer.At(at + 2)) && !PerlLexer.IsIdentifierStart(lexer.At(at + 2), false):
        return true;
      case '&' when c1 == '&':
        return true;
      case '*' when c1 == '*':
        return true;
      case '|' or '/' when c1 == c:
        return true;
    }

    if (PerlLexer.IsIdentifierStart(c, false)) {
      var end = lexer.ScanIdentifier(at);
      return PerlWordSets.IsOperatorWord(lexer.Text.Value[at..end], this.Feature("isa"));
    }

    return false;
  }

  /// <summary>Whether the word could be the class of an indirect object, as the hand's <c>IndirectClass</c> reads it.</summary>
  private bool IndirectClass(PerlToken token) {
    var text = token.Text;
    if (PerlBuiltins.IsBuiltin(text) || this.IsKnownSub(text) || StatementKeywords.Contains(text) || text is "isa")
      return false;
    var lexer = this.ActiveLexer;
    var after = lexer.SkipSpace(token.End);
    var c = lexer.At(after);
    if (c is '(' or ';' or ')' or ',' or '}' or '\0')
      return true;
    return after > token.End && ("$@\"'".Contains(c) || char.IsAsciiDigit(c)
        || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !this.IsOperatorAfterBareword(c, after));
  }

  /// <summary>
  /// Whether <c>word $var</c> can only be an indirect call: the variable is followed by a parenthesized
  /// list or a term, which no call of <c>word</c> could take. The hand's <c>IndirectInvocant</c>, read
  /// from the raw text right after the variable the word rule just consumed.
  /// </summary>
  private bool indirect_invocant() {
    var lexer = this.ActiveLexer;
    var end = this.RawOf(base.Mark);
    var at = lexer.SkipSpace(end);
    if (at == end)
      return false;
    var c = lexer.At(at);
    if (c is '(' or '"' or '\'' or '$' or '@' || char.IsAsciiDigit(c))
      return true;
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8))
      return !PerlWordSets.IsOperatorWord(lexer.Text.Value[at..lexer.ScanIdentifier(at)], true);
    return false;
  }

  /// <summary>Whether the indirect call on a scalar takes the command-form list: the hand needs the invocant shape and a term after it.</summary>
  private bool indirect_var_list() => this.indirect_invocant() && this.can_start_term();

  // ---- actions ----

  private PerlExpr FileTestWord(PerlToken test, PerlToken underscore)
    => new PerlUnary(test.Text, new PerlString("_") { Line = underscore.Line, Bareword = true }) { Line = test.Line };

  private PerlExpr FileTestAlone(PerlToken test) => new PerlUnary(test.Text, null) { Line = test.Line };

  private PerlExpr FileTestOperand(PerlToken test, PerlExpr operand) => new PerlUnary(test.Text, operand) { Line = test.Line };

  private PerlExpr DynamicMethod(PerlToken arrow, PerlToken name, List<PerlExpr>? arguments, bool parenthesized)
    => new PerlMethodCall(this.Chain, null, this.VarLeaf('$', name), arguments ?? []) { Line = arrow.Line, Parenthesized = parenthesized };

  /// <summary>The dynamic method named by a dereference, the hand's <c>->$ { ... }</c> reading.</summary>
  private PerlExpr CastMethod(PerlToken arrow, PerlExpr name, List<PerlExpr>? arguments, bool parenthesized)
    => new PerlMethodCall(this.Chain, null, name, arguments ?? []) { Line = arrow.Line, Parenthesized = parenthesized };

  /// <summary>The index of a slice subscript: the empty list perl reads between bare brackets.</summary>
  private PerlExpr IndexOr(PerlExpr? index, PerlToken open)
    => index ?? new PerlList([]) { Line = open.Line };

  /// <summary>
  /// The aggregate the postfix tails extend, one slot per <c>Postfixed</c> rule on the way down: a
  /// tail's operand parses its own chain recursively, and the slot below reappears when it is done.
  /// The tail's action is the assignment, so the next guard already sees the extended aggregate.
  /// </summary>
  private readonly Stack<PerlExpr> _chainStack = new();

  private PerlExpr Chain => this._chainStack.Peek();

  private PerlExpr SeedChain(PerlExpr expression) {
    this._chainStack.Push(expression);
    this.Record(() => this._chainStack.Pop(), () => this._chainStack.Push(expression));
    return expression;
  }

  private PerlExpr EndChain(PerlExpr seed, List<PerlExpr>? tails) {
    var popped = this._chainStack.Pop();
    this.Record(() => this._chainStack.Push(popped), () => this._chainStack.Pop());
    return tails is null || tails.Count == 0 ? seed : tails[^1];
  }

  private PerlExpr ChainTo(PerlExpr part) {
    var popped = this._chainStack.Pop();
    this._chainStack.Push(part);
    this.Record(
      () => {
        this._chainStack.Pop();
        this._chainStack.Push(popped);
      },
      () => {
        this._chainStack.Pop();
        this._chainStack.Push(part);
      });
    return part;
  }

  private PerlDocument MakeDocument(List<PerlStatement> statements) => new(statements, this._unit) { Line = 1, Subs = this._defined };

  private PerlStatement Plain(PerlExpr expression) => new PerlExpressionStatement(expression) { Line = expression.Line };

  /// <summary>The words a label may not take — the hand set, also the one the keyword rules answer to.</summary>
  internal static readonly HashSet<string> StatementKeywords = new(StringComparer.Ordinal) {
    "if", "unless", "while", "until", "for", "foreach", "sub", "package", "use", "no", "format", "do", "eval", "my", "our",
    "local", "return", "print", "else", "elsif", "continue", "BEGIN", "END", "INIT", "CHECK", "UNITCHECK", "and", "or", "not",
    "xor", "x", "lt", "gt", "le", "ge", "eq", "ne", "cmp", "q", "qq", "qw", "qr", "qx", "m", "s", "tr", "y", "default"
  };

  /// <summary>Whether the word at the position is a label: a plain word that a lone <c>:</c> follows.</summary>
  private bool is_label() {
    this.EnterTerm();
    var token = this.Peek();
    var result = token.Kind == PerlTokenKind.Word && !token.AutoQuoted
      && !StatementKeywords.Contains(token.Text) && !token.Text.Contains("::", StringComparison.Ordinal);
    if (result) {
      var lexer = this.ActiveLexer;
      var after = lexer.SkipSpace(token.End);
      result = lexer.At(after) == ':' && lexer.At(after + 1) != ':';
    }

    this.LeaveTerm();
    return result;
  }

  /// <summary>Whether the <c>{</c> just taken does not open an anonymous hash where a statement could begin (<c>LooksLikeAnonHash</c>).</summary>
  private bool not_anon_hash() {
    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(this.RawOf(base.Mark));
    var c = lexer.At(at);
    if (c == '}')
      return false; // an empty brace at a statement is a block; only map reads it as a hash

    var t = at;
    var quoted = false;
    if (c is '\'' or '"' or '`') {
      ++t;
      while (t < lexer.End && lexer.At(t) != c) {
        if (lexer.At(t) == '\\')
          ++t;

        ++t;
      }

      ++t;
      quoted = true;
    } else if (c == 'q' && !PerlLexer.IsWordChar(lexer.At(t + 1), this._scope.Utf8)
        || c == 'q' && lexer.At(t + 1) == 'q' && !PerlLexer.IsWordChar(lexer.At(t + 2), this._scope.Utf8)) {
      var open = lexer.SkipSpace(t + (lexer.At(t + 1) == 'q' ? 2 : 1));
      if (!"=,\0}".Contains(lexer.At(open))) {
        try {
          var (_, end) = lexer.ScanDelimited(open);
          t = end;
          quoted = true;
        } catch (PerlSyntaxException) {
          return true;
        }
      }
    }

    if (!quoted) {
      if (!PerlLexer.IsWordChar(c, this._scope.Utf8))
        return true;

      while (PerlLexer.IsWordChar(lexer.At(t), this._scope.Utf8))
        ++t;
    }

    t = lexer.SkipSpace(t);
    var next = lexer.At(t);
    if (next == '=' && lexer.At(t + 1) == '>')
      return false;
    return !(next == ',' && (quoted || !char.IsAsciiLetterLower(c)));
  }

  private PerlToken EnterScopeOn(PerlToken open) {
    this.EnterScope();
    return open;
  }

  private PerlToken ExitScopeOn(PerlToken close) {
    this.ExitScope();
    return close;
  }

  /// <summary>The label of a statement; its line, package and pragma are the head's, worn by every statement.</summary>
  private PerlStatement Labeled(PerlToken label, PerlStatement? body) => (body ?? new PerlEmpty()) with { Label = label.Text };

  /// <summary>
  /// The line, package and integer pragma the hand's <c>ParseStatement</c> reads at the peek before the
  /// statement and stamps it with — the package as it was when the statement began, which a
  /// <c>package</c> or <c>use integer</c> statement therefore wears unchanged.
  /// </summary>
  private PerlStatement Stamped(HeadInfo head, PerlStatement statement)
    => statement with { Line = head.Line, Package = head.Package, Integer = head.Integer };

  /// <summary>Opens the scope of a package block, which the name the reader stated belongs to.</summary>
  private PerlToken EnterPackageOn(PerlToken open) {
    this.EnterScope();
    this._scope.Package = this._packageName;
    return open;
  }

  /// <summary>The block form: the package names the block's own scope, and the close gives it back.</summary>
  private PerlStatement PackageBlockStatement(PerlToken name, PerlToken? version, PerlBlock body)
    => new PerlPackage(name.Text, version?.Text, body) { Line = name.Line };

  /// <summary>The statement form: the package switches for what follows, once the statement has ended.</summary>
  private PerlStatement PackageSwitchStatement(PerlToken name, PerlToken? version) {
    var statement = new PerlPackage(name.Text, version?.Text, null) { Line = name.Line };
    this.SetPackage(name.Text);
    return statement;
  }

  // ---- the use and no statements ----

  /// <summary>
  /// The version form: the perl the file demands, taken as a bundle of features and builtins. A
  /// <c>no</c> of a version changes nothing, as the hand says, and is still the statement it is.
  /// </summary>
  private PerlStatement UseVersionStatement(PerlToken keyword, PerlToken version) {
    var no = keyword.Text == "no";
    var statement = new PerlUse(no, null, version.Text, null);
    if (!no)
      this.UseVersion(version.Text, keyword.Line);
    return statement;
  }

  /// <summary>The module form: the pragma lands where the hand lands it, once the statement has ended.</summary>
  private PerlStatement UseModuleStatement(PerlToken keyword, string module, PerlToken? version, PerlExpr? imports) {
    var no = keyword.Text == "no";
    var empty = imports is PerlList { Items.Count: 0, Parenthesized: true };
    var statement = new PerlUse(no, module, version?.Text, imports) { EmptyImports = empty };
    this.ApplyPragma(no, module, imports, empty, keyword.Line);
    return statement;
  }

  /// <summary>
  /// Opens the import expression: perl evaluates an import in a BEGIN of its own, so a lexical declared
  /// in one belongs to that BEGIN and not to the file. The unit the open leaves is the one the close
  /// gives back; a discarded alternative gives it back through the effect.
  /// </summary>
  private PerlUnit BeginImports(PerlToken head) {
    var saved = this._unit;
    var fresh = new PerlUnit("BEGIN", saved);
    this._unit = fresh;
    this.Mutate(() => this._unit = saved, () => this._unit = fresh);
    return saved;
  }

  /// <summary>Closes the import BEGIN: what follows the statement declares in the unit that surrounded it.</summary>
  private PerlExpr EndImports(PerlUnit saved, PerlExpr imports) {
    this._unit = saved;
    this.BarrierWorld();
    return imports;
  }

  // ---- the control statements ----

  /// <summary>Makes the lexicals a condition declared visible at its close paren, the hand's <c>ParseCondition</c>.</summary>
  private PerlToken IntroduceOn(PerlToken close) {
    this.Introduce();
    return close;
  }

  /// <summary>
  /// The if statement: the clauses the head and its elsif tails grew, and the else clause — all under
  /// the one scope the statement opened, for a lexical a condition declares lives through every clause.
  /// </summary>
  private PerlStatement IfStatement(PerlToken head, IfClause first, List<IfClause>? tails, PerlBlock? otherwise) {
    var clauses = new List<(PerlExpr Condition, PerlBlock Body)> { (first.Condition, first.Body) };
    if (tails is not null)
      foreach (var tail in tails)
        clauses.Add((tail.Condition, tail.Body));
    var statement = new PerlIf(clauses, otherwise, head.Text == "unless");
    this.ExitScope();
    return statement;
  }

  /// <summary>The loop statement: the condition may be absent, and the continue block belongs to the loop, not to its body.</summary>
  private PerlStatement WhileStatement(PerlToken head, PerlExpr? condition, PerlBlock body, PerlBlock? continueBlock) {
    var statement = new PerlWhile(condition, body, continueBlock, head.Text == "until");
    this.ExitScope();
    return statement;
  }

  /// <summary>The declarator a loop head's word names, the <c>CORE::</c> spelling stripped as the hand strips it.</summary>
  private PerlDeclarator DeclaratorOf(string text)
    => text.Replace("CORE::", "", StringComparison.Ordinal) switch {
      "my" => PerlDeclarator.My,
      "our" => PerlDeclarator.Our,
      _ => PerlDeclarator.State,
    };

  /// <summary>The hand's <c>ParseFor</c> refusal of a loop that would bind its list through a reference.</summary>
  private LoopVarSpec RefuseRefalias(PerlToken backslash)
    => throw new PerlUnsupportedException("foreach with a reference alias (refaliasing)", backslash.Line);

  /// <summary>Declares a loop variable, with the hand <c>ParseLoopVariable</c>'s one refusal.</summary>
  private PerlVariable DeclareLoopVariable(PerlToken token) {
    var kind = this.DeclKind;
    if (token.Kind != PerlTokenKind.Variable || token.Sigil != '$' || !IsLexicalName(token.Text))
      throw this.UnexpectedAt(token, "a scalar loop variable");
    return new('$', token.Text, this.Declare('$', token.Text, kind)) { Line = token.Line };
  }

  /// <summary>The C-style loop: init, condition and step, each separator introducing what ran before it.</summary>
  private PerlStatement CForStatement(PerlExpr? init, PerlExpr? condition, PerlExpr? step, PerlBlock body) {
    var statement = new PerlCFor(init, condition, step, body);
    this.ExitScope();
    return statement;
  }

  /// <summary>The foreach loop over an expression list, bound to the loop spec read before the header parens.</summary>
  private PerlStatement ForeachStatement(PerlToken head, LoopVarSpec spec, PerlExpr? list, PerlBlock body, PerlBlock? continueBlock) {
    var statement = new PerlForeach(spec.Variables, spec.Declarator, list ?? new PerlList([]) { Parenthesized = true, Line = head.Line }, body, continueBlock);
    this.ExitScope();
    return statement;
  }

  /// <summary>The foreach loop over an expression with the implicit topic — a loop with no spec at all and no semicolons.</summary>
  private PerlStatement ImplicitForeach(PerlToken head, PerlExpr? init, PerlBlock body, PerlBlock? continueBlock) {
    var statement = new PerlForeach([], null, init ?? new PerlList([]) { Parenthesized = true, Line = head.Line }, body, continueBlock);
    this.ExitScope();
    return statement;
  }

  // ---- the phase blocks, try and the refusals ----

  /// <summary>
  /// What a BEGIN block may define for the rest of the parse: the subs of a file of perl's test harness
  /// it requires; anything it loads, evaluates or assigns to a glob may define subs the parse cannot see.
  /// </summary>
  private void FollowBegin(PerlBlock body) {
    foreach (var node in PerlWalk.Descendants(body)) {
      switch (node) {
        case PerlCall { Name: "require" or "do", Arguments: [PerlString { Bareword: false } file] } when PerlPragmas.Harness(file.Value) is { } subs:
          foreach (var (name, prototype) in subs)
            this._subs[this.Qualify(name)] = new KnownSub(prototype, true);
          break;
        case PerlCall { Name: "require" or "do" or "eval" or "evalbytes" }:
        case PerlCall { Builtin: false } call when !_harmlessAtBegin.Contains(call.Name):
        case PerlMethodCall:
        case PerlAssign { Target: PerlVariable { Sigil: '*' } or PerlDeref { Sigil: '*' } }:
        case PerlUse:
          this._beginCode = true;
          break;
      }
    }
  }

  /// <summary>Subs of the test harness a BEGIN block calls that define nothing (plans, skips, the include path, test output).</summary>
  private static readonly HashSet<string> _harmlessAtBegin = new(StringComparer.Ordinal) {
    "plan", "skip_all", "skip_all_if_miniperl", "skip_all_without_dynamic_extension", "skip_all_without_perlio", "skip_all_without_config",
    "skip_all_without_unicode_tables", "set_up_inc", "is_miniperl", "diag", "note", "ok", "is", "pass", "fail", "BAIL_OUT", "watchdog",
  };

  /// <summary>Opens the phase block's unit: the body declares in a unit of its own, given back by the close.</summary>
  private PhaseOpenInfo BeginPhase(PerlToken word) {
    var saved = this._unit;
    var fresh = new PerlUnit(word.Text, saved);
    this._unit = fresh;
    this.Mutate(() => this._unit = saved, () => this._unit = fresh);
    return new PhaseOpenInfo(word.Text, saved);
  }

  /// <summary>Closes the phase block: what the BEGIN left behind lands on the parse, and the outer unit takes over again.</summary>
  private PerlStatement EndPhase(PhaseOpenInfo open, PerlBlock body) {
    if (open.Phase is "BEGIN" or "UNITCHECK" or "CHECK")
      this.FollowBegin(body);
    this._unit = open.Saved;
    this.BarrierWorld();
    return new PerlPhaseBlock(open.Phase, body);
  }

  /// <summary>
  /// The try statement. Without a catch and without a finally there is nothing to try for — the hand's
  /// error, on the line the block ended.
  /// </summary>
  private PerlStatement TryStatement(PerlBlock body, CatchInfo? catcher, PerlBlock? final) {
    if (catcher is null && final is null)
      throw new PerlSyntaxException("syntax error: try requires catch or finally", this.Peek().Line);
    return new PerlTry(body, catcher?.Variable, catcher?.Body, final);
  }

  /// <summary>Declares the catch variable as a lexical of the catch's own scope, with the hand's one refusal.</summary>
  private PerlVariable DeclareCatchVariable(PerlToken token) {
    if (token.Kind != PerlTokenKind.Variable || token.Sigil != '$' || !IsLexicalName(token.Text))
      throw this.UnexpectedAt(token, "a scalar variable");
    return new('$', token.Text, this.Declare('$', token.Text, PerlDeclarator.My)) { Line = token.Line };
  }

  /// <summary>Closes the catch scope once its block is read.</summary>
  private CatchInfo EndCatch(PerlVariable variable, PerlBlock body) {
    var info = new CatchInfo(variable, body);
    this.ExitScope();
    return info;
  }

  /// <summary>The hand's refusal of perl's report format.</summary>
  private PerlStatement RefuseFormat(PerlToken word)
    => throw new PerlUnsupportedException("format", word.Line);

  /// <summary>The hand's refusal of a word whose feature this parser will not read.</summary>
  private PerlStatement RefuseFeatureWord(PerlToken word)
    => throw new PerlUnsupportedException(
      (word.Text is "given" or "when" or "default" ? "the switch feature (" : "the class feature (") + word.Text + ")", word.Line);

  // ---- the sub definitions ----

  /// <summary>Whether the name after <c>sub</c> is the old phase handler: the phase word with the brace of its block behind it.</summary>
  private bool sub_phase_alias()
    => this._subName is "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" && this.Peek().Is("{");

  /// <summary>The qualified name a raw sub name takes under the current package.</summary>
  private string QualifyRaw(string raw)
    => raw.Contains("::", StringComparison.Ordinal) ? raw : this.Package + "::" + raw;

  /// <summary>The peek of the phase handler: the block declares in the unit of the phase its name names.</summary>
  private PerlToken? BeginPhasePeek() {
    var saved = this._unit;
    this._unit = new PerlUnit(this._subName, saved);
    this.Mutate(() => this._unit = saved);
    var start = this.RawStart();
    return new PerlToken(PerlTokenKind.Word, "phase", start, start, this.Peek().Line);
  }

  /// <summary>The peek of a named sub's head: its unit and scope, under the qualified name.</summary>
  private PerlToken? OpenSubScopePeek() {
    this.EnterSubScope(this.QualifyRaw(this._subName));
    var start = this.RawStart();
    return new PerlToken(PerlTokenKind.Word, "subscope", start, start, this.Peek().Line);
  }

  /// <summary>The peek of an anonymous sub's head: the same trade under a nameless unit.</summary>
  private PerlToken? OpenSubScopeAnonPeek() {
    this.EnterSubScope("");
    var start = this.RawStart();
    return new PerlToken(PerlTokenKind.Word, "subscope", start, start, this.Peek().Line);
  }

  private void EnterSubScope(string unitName) {
    var saved = this._unit;
    var fresh = new PerlUnit(unitName, saved);
    this._unit = fresh;
    this.Mutate(() => this._unit = saved, () => this._unit = fresh);
    this.EnterScope();
  }

  /// <summary>The brace of a sub body: it introduces what the head declared and opens the block's scope.</summary>
  private PerlToken IntroduceEnter(PerlToken brace) {
    this.Introduce();
    return this.EnterScopeOn(brace);
  }

  /// <summary>The head's parts: the attributes in their order, and the prototype — the one an attribute declares wins.</summary>
  private SubParts SubPartsOf(ProtoSigInfo? p) {
    var prototype = p?.Prototype;
    if (this._subAttrs.FirstOrDefault(a => a.StartsWith("prototype(", StringComparison.Ordinal)) is { } declared)
      prototype = declared[10..^1].Replace(" ", "", StringComparison.Ordinal);
    return new SubParts(prototype, p?.Signature, [.. this._subAttrs]);
  }

  /// <summary>The named sub's head: its registry entry lands before the body reads, so the definition answers its own calls.</summary>
  private SubParts RegisterSubParts(ProtoSigInfo? p) {
    var parts = this.SubPartsOf(p);
    this.PutSub(this.QualifyRaw(this._subName), new KnownSub(parts.Prototype, false));
    return parts;
  }

  private SubParts AnonSubParts(ProtoSigInfo? p) => this.SubPartsOf(p);

  private PerlBlock? ForwardSub() => null;

  /// <summary>The finished named sub: the declaration for the pad, and the constant's value for the constants.</summary>
  private PerlStatement FinishNamedSub(PerlToken name, SubParts parts, PerlBlock? body) {
    var unit = this._unit;
    var sub = new PerlSub(parts.Prototype, parts.Signature, parts.Attributes, body, unit) { Line = name.Line };
    var qualified = this.QualifyRaw(name.Text);
    this.ExitScope();
    this._unit = unit.Outer!;
    this.BarrierWorld();
    if (body is not null) {
      var declaration = new PerlSubDeclaration(qualified, sub) { Line = name.Line, Package = this.Package };
      this._defined.RemoveAll(d => d.Name == qualified);
      if (!IsConstantSub(sub))
        this._defined.Add(declaration);
      else
        this.Constants[qualified] = ((PerlExpressionStatement)sub.Body!.Statements[0]).Expression;
    }

    return new PerlSubDeclaration(qualified, sub);
  }

  /// <summary>The finished anonymous sub: its unit rides the outer pad, unless perl folds the body to a constant.</summary>
  private PerlExpr FinishAnonSub(PerlToken word, SubParts parts, PerlBlock? body) {
    var unit = this._unit;
    var sub = new PerlSub(parts.Prototype, parts.Signature, parts.Attributes, body, unit) { Line = word.Line };
    this.ExitScope();
    this._unit = unit.Outer!;
    this.Record(() => this._unit = unit, () => this._unit = unit.Outer!);
    if (body is not null && !(parts.Attributes.Contains("const")
        && body.Statements is [PerlExpressionStatement { Modifier: null, Expression: var folded }] && IsConstantExpression(folded))) {
      unit.Outer!.Pad.Add(unit);
      this.Mutate(() => unit.Outer!.Pad.Remove(unit), () => unit.Outer!.Pad.Add(unit));
    } else
      this.Mutate(static () => { }, static () => { });

    return new PerlAnonSub(sub) { Line = word.Line };
  }

  /// <summary>The phase handler <c>sub BEGIN { }</c>: the phase block under the name the handler spelled.</summary>
  private PerlStatement EndPhaseNamed(PerlBlock body) {
    var unit = this._unit;
    var phase = unit.Name;
    if (phase is "BEGIN" or "UNITCHECK" or "CHECK")
      this.FollowBegin(body);
    this._unit = unit.Outer!;
    this.BarrierWorld();
    return new PerlPhaseBlock(phase, body);
  }

  /// <summary>Adds a signature parameter in the order perl demands: mandatory before optional, the slurpy one last and alone.</summary>
  private void AddParameter(List<PerlParameter> parameters, PerlParameter parameter) {
    if (parameters.Count > 0 && parameters[^1].Sigil != '$')
      throw new PerlSyntaxException(
        $"syntax error: {(parameter.Sigil == '$' ? "Slurpy parameter not last" : "Multiple slurpy parameters not allowed")}", parameter.Line);
    if (parameter.Sigil == '$' && parameter.DefaultOperator is null && parameters.Exists(p => p.DefaultOperator is not null))
      throw new PerlSyntaxException("syntax error: Mandatory parameter follows optional parameter", parameter.Line);
    parameters.Add(parameter);
  }

  private List<PerlParameter> ConcatParams(List<List<PerlParameter>> chunks) {
    var all = new List<PerlParameter>();
    foreach (var chunk in chunks)
      foreach (var parameter in chunk)
        this.AddParameter(all, parameter);
    return all;
  }

  /// <summary>A named signature parameter: a lexical of the sub, with the default its slot kept.</summary>
  private PerlParameter SignatureParameter(PerlToken token, SigDefaultInfo? d) {
    var line = token.Line;
    if (token.Kind == PerlTokenKind.Variable && token.Sigil is '$' or '@' or '%' && IsLexicalName(token.Text)) {
      var lexical = this.Declare(token.Sigil, token.Text, PerlDeclarator.My);
      var variable = new PerlVariable(token.Sigil, token.Text, lexical) { Line = line };
      var parameter = new PerlParameter(variable, token.Sigil, null, null) { Line = line };
      if (parameter.Sigil == '$' && d is not null)
        parameter = parameter with { DefaultOperator = d.Op, Default = d.Value };
      this.Introduce();
      return parameter;
    }

    if (token.Kind == PerlTokenKind.Variable && token.Text.Length == 0 && token.Sigil is '$' or '@' or '%')
      return new PerlParameter(null, token.Sigil, d?.Op, d?.Value) { Line = line };
    throw this.UnexpectedAt(token, "a signature parameter");
  }

  /// <summary>The slurpy parameter: the bare sigil's own.</summary>
  private PerlParameter SignaturePlaceholder(PerlToken token, SigDefaultInfo? d)
    => new PerlParameter(null, token.Text[0], d?.Op, d?.Value) { Line = token.Line };

  /// <summary>Whether perl makes a sub a constant (perlsub, "Constant Functions"): an empty prototype and a body of one constant expression.</summary>
  private static bool IsConstantSub(PerlSub sub)
    => sub.Prototype == "" && sub.Body!.Statements is [PerlExpressionStatement { Modifier: null, Expression: var value }] && IsConstantExpression(value);

  /// <summary>The binary operators perl does not fold even between constants: matches, the logical operators and the ranges.</summary>
  private static readonly HashSet<string> _unfoldedOperators = new(StringComparer.Ordinal)
    { "=~", "!~", "&&", "||", "//", "and", "or", "xor", "..", "..." };

  /// <summary>The unary operators perl folds.</summary>
  private static readonly HashSet<string> _foldedUnaryOperators = new(StringComparer.Ordinal) { "-", "!", "~" };

  private static bool IsConstantExpression(PerlExpr expression) => expression switch {
    PerlNumber or PerlString => true,
    PerlCall { Name: "undef", Arguments.Count: 0 } => true,
    PerlUnary { Operand: { } operand } unary when _foldedUnaryOperators.Contains(unary.Operator) => IsConstantExpression(operand),
    PerlBinary binary when !_unfoldedOperators.Contains(binary.Operator) => IsConstantExpression(binary.Left) && IsConstantExpression(binary.Right),
    PerlList { Items: [var only], Parenthesized: true } => IsConstantExpression(only),
    _ => false,
  };

  /// <summary>
  /// The version a <c>use</c> demands: the bundle of features from 5.10 on and the builtins from 5.39
  /// on; a perl beyond the one this parser reads is the hand's error.
  /// </summary>
  private void UseVersion(string version, int line) {
    var minor = PerlPragmas.MinorVersion(version);
    if (minor < 0 || minor > 42)
      throw new PerlSyntaxException($"syntax error: Perl {version} required--this is only v5.42", line);
    if (minor >= 10)
      this.SetFeatures(new HashSet<string>(PerlPragmas.Bundle(minor), StringComparer.Ordinal));
    if (minor >= 39)
      foreach (var name in PerlPragmas.BuiltinBundle)
        this.ImportBuiltin(name);
  }

  /// <summary>
  /// The pragma a <c>use</c> or <c>no</c> carries, applied as the hand applies it: the features, the
  /// integer and utf8 lexemes, the constants, the builtins, the declared subs, and what a module of
  /// its own accord exports. Every change is taken as an effect, so a discarded alternative gives it
  /// back and the memo turns over with it — the guards read what a word may become.
  /// </summary>
  private void ApplyPragma(bool no, string module, PerlExpr? imports, bool empty, int line) {
    var words = ConstantWords(imports);
    switch (module) {
      case "feature" or "experimental":
        this.ApplyFeatures(no, words ?? [], module == "experimental", line);
        return;
      case "integer":
        this.SetInteger(!no);
        return;
      case "utf8":
        this.SetUtf8(!no);
        return;
      case "constant" when !no:
        this.DeclareConstants(imports, line);
        return;
      case "builtin" when !no:
        foreach (var name in words ?? []) {
          if (name.StartsWith(':') && PerlPragmas.MinorVersion(name[1..]) >= 39) {
            foreach (var bundled in PerlPragmas.BuiltinBundle)
              this.ImportBuiltin(bundled);
            continue;
          }

          if (name.Length == 0 || name[0] == ':' || char.IsAsciiDigit(name[0]))
            continue;
          this.ImportBuiltin(name);
        }

        return;
      case "subs" when !no:
        foreach (var name in words ?? [])
          this.PutSub(this.Qualify(name), new KnownSub(null, false));
        return;
    }

    this.AddTo(this._usedModules, module);
    if (no || PerlPragmas.IsQuiet(module) || empty)
      return;
    var defaults = PerlPragmas.DefaultExports(module);
    if (module is "Test::More" or "Test::Simple" && defaults is not null) {
      foreach (var name in defaults)
        this.PutSub(this.Qualify(name), new KnownSub(PerlPragmas.ExportedPrototype(module, name), true));
      return;
    }

    if (imports is null) {
      if (defaults is null) {
        this.AddTo(this._unknownImporters, module);
        return;
      }

      foreach (var name in defaults)
        this.PutSub(this.Qualify(name), new KnownSub(PerlPragmas.ExportedPrototype(module, name), true));
      return;
    }

    if (words is null) {
      this.AddTo(this._unknownImporters, module);
      return;
    }

    foreach (var word in words) {
      if (word.Length == 0)
        continue;
      if (word[0] is ':' or '-' or '!' or '/' || char.IsAsciiDigit(word[0])) {
        this.AddTo(this._unknownImporters, module);
        continue;
      }

      if (word[0] is '$' or '@' or '%' or '*')
        continue;
      var name = word[0] == '&' ? word[1..] : word;
      this.PutSub(this.Qualify(name), new KnownSub(PerlPragmas.ExportedPrototype(module, name), true));
    }
  }

  private void SetFeatures(HashSet<string> features) {
    var scope = this._scope;
    var saved = scope.Features;
    scope.Features = features;
    this.Mutate(() => scope.Features = saved, () => scope.Features = features);
  }

  private void SetInteger(bool value) {
    var scope = this._scope;
    var saved = scope.Integer;
    scope.Integer = value;
    this.Mutate(() => scope.Integer = saved, () => scope.Integer = value);
  }

  private void SetUtf8(bool value) {
    var scope = this._scope;
    var saved = scope.Utf8;
    scope.Utf8 = value;
    this.Mutate(() => scope.Utf8 = saved, () => scope.Utf8 = value);
  }

  /// <summary>The features a <c>use feature</c> or <c>use experimental</c> names, bundles included; an experimental name the list does not carry is simply kept out.</summary>
  private void ApplyFeatures(bool no, IReadOnlyList<string> names, bool experimental, int line) {
    var features = new HashSet<string>(this._scope.Features, StringComparer.Ordinal);
    foreach (var name in names) {
      if (name.StartsWith(':')) {
        var bundle = PerlPragmas.NamedBundle(name[1..])
            ?? throw new PerlSyntaxException($"syntax error: Feature bundle \"{name[1..]}\" is not supported by Perl 5.42", line);
        if (no)
          features.ExceptWith(bundle);
        else
          features.UnionWith(bundle);
        continue;
      }

      if (!PerlPragmas.AllFeatures.Contains(name)) {
        if (experimental || name is "postderef" or "lexical_subs" or "array_base")
          continue;
        throw new PerlSyntaxException($"syntax error: Feature \"{name}\" is not supported by Perl 5.42", line);
      }

      if (no)
        features.Remove(name);
      else
        features.Add(name);
    }

    if (no && names.Count == 0)
      features = new HashSet<string>(PerlPragmas.DefaultFeatures, StringComparer.Ordinal);
    this.SetFeatures(features);
  }

  /// <summary>The constants <c>use constant</c> declares: the name and its value, as a pair, an anon hash of pairs, or a list.</summary>
  private void DeclareConstants(PerlExpr? imports, int line) {
    if (imports is PerlAnonHash hash) {
      for (var i = 0; i + 1 < hash.Items.Count; i += 2)
        if (ConstantString(hash.Items[i]) is { } name)
          this.DeclareConstant(name, hash.Items[i + 1]);
      return;
    }

    var items = imports is PerlList list ? list.Items : imports is null ? [] : [imports];
    if (items.Count == 0)
      return;
    if (ConstantString(items[0]) is not { } first)
      return;
    this.DeclareConstant(first, items.Count == 2 ? items[1] : items.Count > 2 ? new PerlList([.. items.Skip(1)]) { Line = line } : null);
  }

  private void DeclareConstant(string name, PerlExpr? value) {
    var qualified = this.Qualify(name);
    var had = this._subs.TryGetValue(qualified, out var saved);
    var hadConstant = this.Constants.TryGetValue(qualified, out var savedValue);
    this._subs[qualified] = new KnownSub("", false);
    this.Constants[qualified] = value;
    this.Mutate(
      () => {
        if (had)
          this._subs[qualified] = saved!;
        else
          this._subs.Remove(qualified);
        if (hadConstant)
          this.Constants[qualified] = savedValue;
        else
          this.Constants.Remove(qualified);
      },
      () => {
        this._subs[qualified] = new KnownSub("", false);
        this.Constants[qualified] = value;
      });
  }

  /// <summary>A function of <c>builtin</c> imported lexically, as <c>use builtin</c> and <c>use v5.40</c> do: a <c>state &amp;name</c> in the pad.</summary>
  private void ImportBuiltin(string name) {
    var lexical = this.Declare('&', name, PerlDeclarator.State);
    var scope = this._scope;
    var had = scope.Names.TryGetValue(lexical.PadName, out var shadow);
    scope.Names[lexical.PadName] = lexical;
    scope.Pending.Remove(lexical);
    this.Mutate(
      () => {
        if (had)
          scope.Names[lexical.PadName] = shadow!;
        else
          scope.Names.Remove(lexical.PadName);
        scope.Pending.Add(lexical);
      },
      () => {
        scope.Names[lexical.PadName] = lexical;
        scope.Pending.Remove(lexical);
      });
    this.PutSub(this.Qualify(name), new KnownSub(name is "true" or "false" or "inf" or "nan" ? "" : "$", false));
  }

  private void PutSub(string qualified, KnownSub sub) {
    var had = this._subs.TryGetValue(qualified, out var saved);
    this._subs[qualified] = sub;
    this.Mutate(
      () => {
        if (had)
          this._subs[qualified] = saved!;
        else
          this._subs.Remove(qualified);
      },
      () => this._subs[qualified] = sub);
  }

  private void AddTo(HashSet<string> set, string item) {
    if (set.Add(item))
      this.Mutate(() => set.Remove(item), () => set.Add(item));
  }

  private static string? ConstantString(PerlExpr expression) => expression switch {
    PerlString s => s.Value,
    _ => null,
  };

  /// <summary>The words of a constant import list (<c>qw(...)</c>, strings, lists of them); <see langword="null"/> if it is not constant.</summary>
  private static List<string>? ConstantWords(PerlExpr? expression) {
    var words = new List<string>();
    bool Collect(PerlExpr? e) {
      switch (e) {
        case null:
          return true;
        case PerlWords w:
          words.AddRange(w.Words);
          return true;
        case PerlString s:
          words.Add(s.Value);
          return true;
        case PerlNumber n:
          words.Add(n.Value.ToString());
          return true;
        case PerlList l:
          return l.Items.All(Collect);
        default:
          return false;
      }
    }

    return Collect(expression) ? words : null;
  }

  private PerlStatement BareBlock(PerlBlock body, PerlBlock? continueBlock) => new PerlBareBlock(body, continueBlock);

  private PerlStatement Untouched(PerlToken dots)
    => new PerlExpressionStatement(new PerlCall("...", []) { Line = dots.Line, Builtin = true });

  private PerlStatement PlainModified(PerlExpr expression, ModifierInfo? modifier) {
    this.Introduce();
    return new PerlExpressionStatement(expression) {
      Line = expression.Line,
      Modifier = modifier?.Word.Text == "foreach" ? "for" : modifier?.Word.Text,
      ModifierExpression = modifier?.Expression,
    };
  }

  /// <summary>The refusal of the hand <c>ParseDeclaration</c> for the two forms it never builds.</summary>
  private PerlExpr RefuseDecl(PerlToken keyword) {
    var name = keyword.Text.StartsWith("CORE::", StringComparison.Ordinal) ? keyword.Text[6..] : keyword.Text;
    this.EnterTerm();
    var isSub = this.Peek() is { Kind: PerlTokenKind.Word, Text: "sub" };
    this.LeaveTerm();
    if (isSub)
      throw new PerlUnsupportedException($"lexical subs ({name} sub)", keyword.Line);
    throw new PerlUnsupportedException("declared references", keyword.Line);
  }

  /// <summary>The declarator of the keyword being read; <c>local</c> never reaches a list item (it takes a unary operand).</summary>
  private PerlDeclarator DeclKind => this._declName switch {
    "our" => PerlDeclarator.Our,
    "state" => PerlDeclarator.State,
    _ => PerlDeclarator.My,
  };

  private PerlExpr Declaration(PerlToken keyword, DeclFormInfo form)
    => new PerlDeclaration(this.DeclKind, form.Variables, form.Parenthesized) { Line = keyword.Line };

  /// <summary>Declares the variable of a declaration item, with the hand <c>DeclareVariable</c>'s one refusal.</summary>
  private PerlVariable DeclareVariable(PerlToken token) {
    var kind = this.DeclKind;
    if (!IsLexicalName(token.Text) && !(kind == PerlDeclarator.Our && token.Text.Length > 0))
      throw new PerlSyntaxException($"syntax error: Can't use global {token.Sigil}{token.Text} in \"{kind.ToString().ToLowerInvariant()}\"", token.Line);
    return new(token.Sigil, token.Text, this.Declare(token.Sigil, token.Text, kind)) { Line = token.Line };
  }

  private List<PerlVariable> Concat(List<List<PerlVariable>> chunks) {
    var all = new List<PerlVariable>();
    foreach (var chunk in chunks)
      all.AddRange(chunk);
    return all;
  }

  private PerlExpr PrintCall(PerlToken word, PerlExpr? handle, List<PerlExpr> arguments, bool parenthesized)
    => new PerlCall(word.Text, arguments) { Line = word.Line, Builtin = true, Handle = handle, Parenthesized = parenthesized };

  private PerlExpr BuiltinCall(PerlToken word, List<PerlExpr> arguments, bool parenthesized)
    => this.BuiltinCall(word, arguments, parenthesized, null);

  /// <summary>
  /// Builds a builtin's call. The hand's <c>Parenthesized</c> is a read of its single field, and the
  /// field is whatever the last argument read wrote — the node of <c>scalar(keys %h)</c> wears no
  /// parentheses, for the inner command read was the last write. The read is replayed from the tree
  /// here, not from parser state: a mark on the effect journal cannot hold, since the element's own
  /// backtracking rewinds past an inner read and the memo replays the node without taking it again
  /// (see <see cref="LastWriteIn"/>). <c>ownRead</c> is the value this call's own read wrote to the
  /// hand's field — <c>null</c> where the read never touches it, as the module name of <c>require</c>
  /// does not; <c>nodeParenthesized</c> pins the node where the hand omits the initializer.
  /// </summary>
  private PerlExpr BuiltinCall(PerlToken word, List<PerlExpr> arguments, bool? ownRead, bool? nodeParenthesized = null) {
    var call = new PerlCall(word.Text, arguments) {
      Line = word.Line,
      Builtin = true,
      Parenthesized = nodeParenthesized ?? (this.LastWriteIn(arguments) ?? ownRead ?? false),
    };
    if (ownRead is bool read)
      this._ownWrites[call] = read;
    return call;
  }

  private List<PerlExpr> Singleton(PerlExpr? expression) => expression is null ? [] : [expression];

  // ---- the hand's parenthesization field, replayed from the tree ----
  //
  // The hand threads one field through its argument helpers: a read wrapped in parentheses writes
  // <c>true</c>, a command-form read <c>false</c>, and the builtin's node reads back whatever the last
  // write left. The grammar cannot hold that field as state — an element's own backtracking rewinds
  // below a read taken inside it, and the memo then replays the node without taking the effect again.
  // So every call that reads arguments through a helper records the value that read wrote, and the
  // flag of a call is the last recorded value in the subtrees of its arguments, its own record standing
  // in where the arguments write nothing. The record hangs off the node: a replayed node keeps its
  // value, a discarded node's is never read, and the tree is exactly what the hand's single pass saw.

  private readonly Dictionary<PerlCall, bool> _ownWrites = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<Type, PropertyInfo[]> _walkedTypes = [];

  /// <summary>The calls whose argument reads never touch the field: the print family keeps a local flag,
  /// the block list operators read their arguments without an argument helper.</summary>
  private static readonly string[] FieldFreeCalls = ["print", "printf", "say", "exec", "system", "sort", "map", "grep", "any", "all"];

  private bool? LastWriteIn(IReadOnlyList<PerlExpr>? arguments) {
    if (arguments is null)
      return null;
    bool? result = null;
    foreach (var argument in arguments)
      result = this.LastWriteOf(argument) ?? result;
    return result;
  }

  /// <summary>The last value written to the hand's field while the subtree of <paramref name="node"/> was
  /// read: a deeper read wrote later than its ancestors and a later sibling argument later than its
  /// elders, so the walk takes the last child that wrote before the node's own record.</summary>
  private bool? LastWriteOf(PerlNode node) {
    bool? result = null;
    foreach (var property in this.WalkableProperties(node.GetType())) {
      switch (property.GetValue(node)) {
        case PerlNode child:
          result = this.LastWriteOf(child) ?? result;
          break;
        case IEnumerable sequence:
          foreach (var item in sequence)
            if (item is PerlNode itemNode)
              result = this.LastWriteOf(itemNode) ?? result;
          break;
      }
    }

    if (node is not PerlCall { Builtin: true } call || Array.IndexOf(FieldFreeCalls, call.Name) >= 0
        || call.Name == "require" && call.Arguments is [PerlString { Bareword: true }])
      return result;
    return result ?? (this._ownWrites.TryGetValue(call, out var written) ? written : call.Parenthesized);
  }

  private PropertyInfo[] WalkableProperties(Type type) {
    if (this._walkedTypes.TryGetValue(type, out var cached))
      return cached;
    var properties = type
      .GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Where(static property => property.CanRead && property.Name != "Parenthesized" && property.Name != "Bareword"
          && property.PropertyType != typeof(string)
          && (typeof(PerlNode).IsAssignableFrom(property.PropertyType) || typeof(IEnumerable).IsAssignableFrom(property.PropertyType)))
      .ToArray();
    this._walkedTypes[type] = properties;
    return properties;
  }

  private PerlExpr BlockCall(PerlToken word, BlockHeadInfo? head, List<PerlExpr>? rest, bool parenthesized) {
    var arguments = new List<PerlExpr>();
    if (head?.First is not null)
      arguments.Add(head.First);
    if (rest is not null)
      arguments.AddRange(rest);
    return new PerlCall(word.Text, arguments) { Line = word.Line, Builtin = true, Block = head?.Block, Handle = head?.Handle, Parenthesized = parenthesized };
  }

  private PerlExpr RefuseNotOperand()
    => throw this.UnexpectedAt(this.Peek(), "an operand of not");

  private PerlExpr RefuseBuiltin(PerlToken word)
    => throw new PerlSyntaxException($"syntax error: unexpected '{word.Text}'", word.Line);

  private PerlExpr LoopJumpWord(PerlToken jump, string label) => new PerlJump(jump.Text, label, null) { Line = jump.Line };

  private PerlExpr LoopJumpExpr(PerlToken jump, PerlExpr operand) => new PerlJump(jump.Text, null, operand) { Line = jump.Line };

  private PerlExpr GotoLabel(PerlToken gotoWord, PerlToken label)
    => new PerlJump("goto", null, new PerlString(label.Text) { Line = label.Line, Bareword = true }) { Line = gotoWord.Line };

  private PerlStatement EmptyStatement(PerlToken semi) => new PerlEmpty { Line = semi.Line };

  /// <summary>The name as the hand spells it: a word rooted at the double colon reads from the global package.</summary>
  private static string Rooted(string name) => name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name;

  /// <summary>The <c>CORE::</c> spelling the hand refuses: of nothing, or of a keyword whose feature is off.</summary>
  private PerlExpr RefuseCoreWord(PerlToken word) {
    var name = word.Text[6..];
    if (PerlBuiltins.IsBuiltin(name))
      throw new PerlUnsupportedException($"the switch feature (CORE::{name})", word.Line);
    throw new PerlSyntaxException($"syntax error: CORE::{name} is not a keyword", word.Line);
  }

  /// <summary>The call a word of its own makes with its parentheses — a call of a sub, not of a builtin.</summary>
  private PerlExpr BarewordCall(PerlToken word, List<PerlExpr>? arguments)
    => new PerlCall(Rooted(word.Text), arguments ?? []) { Line = word.Line, Parenthesized = true };

  /// <summary>The indirect call on a class bareword: <c>new Foo LIST</c>, the invocant spelled without its trailing colon pair.</summary>
  private PerlExpr IndirectClassCall(PerlToken word, PerlToken className, List<PerlExpr>? arguments, bool parenthesized) {
    var name = className.Text.EndsWith("::", StringComparison.Ordinal) ? className.Text[..^2] : className.Text;
    var invocant = new PerlString(name) { Line = className.Line, Bareword = true };
    return new PerlMethodCall(invocant, Rooted(word.Text), null, arguments ?? []) { Line = word.Line, Parenthesized = parenthesized };
  }

  /// <summary>The indirect call on the object held in a scalar: <c>method $obj LIST</c>.</summary>
  private PerlExpr IndirectVarCall(PerlToken word, PerlToken invocant, List<PerlExpr>? arguments, bool parenthesized)
    => new PerlMethodCall(this.VarLeaf('$', invocant), Rooted(word.Text), null, arguments ?? []) { Line = word.Line, Parenthesized = parenthesized };

  // ---- the calls of known subs ----

  private PerlExpr KnownCallParens(PerlToken word, List<PerlExpr>? arguments)
    => new PerlCall(Rooted(word.Text), arguments ?? []) { Line = word.Line, Parenthesized = true };

  private PerlExpr KnownCallEmpty(PerlToken word)
    => new PerlCall(Rooted(word.Text), []) { Line = word.Line };

  private PerlExpr KnownCallUnary(PerlToken word, PerlExpr? operand)
    => new PerlCall(Rooted(word.Text), operand is null ? [] : [operand]) { Line = word.Line };

  private PerlExpr KnownCallList(PerlToken word, PerlExpr items)
    => new PerlCall(Rooted(word.Text), this.ArgItems(items)) { Line = word.Line };

  /// <summary>
  /// The block form of a prototype headed by <c>&amp;</c>: the anonymous block first and the rest of the
  /// prototype's slots after it. A known export whose prototype is not known cannot answer what its
  /// brace means — the hand's refusal of the call with a block.
  /// </summary>
  private PerlExpr KnownCallBlock(PerlToken word, PerlExpr block, PerlExpr? rest) {
    var known = this._knownSub!;
    if (known.Prototype is null && known.Imported)
      throw new PerlUnsupportedException($"a call of {Rooted(word.Text)} with a block, whose prototype is not known", word.Line);
    var arguments = new List<PerlExpr> { block };
    if (rest is not null)
      arguments.AddRange(this.ArgItems(rest));
    return new PerlCall(Rooted(word.Text), arguments) { Line = word.Line };
  }

  /// <summary>Opens the unit an anonymous block argument declares in: a nameless unit under the current one, a scope of its own.</summary>
  private AnonBlockOpen BeginAnonBlock(PerlToken brace) {
    var saved = this._unit;
    var unit = new PerlUnit("", saved);
    this._unit = unit;
    this.Mutate(() => this._unit = saved, () => this._unit = unit);
    this.EnterScope();
    return new AnonBlockOpen(saved, unit, brace.Line);
  }

  /// <summary>Closes the anonymous block argument: its unit rides the outer pad, as the block sub perl builds.</summary>
  private PerlExpr CloseAnonBlock(AnonBlockOpen open, List<PerlStatement> statements) {
    var body = new PerlBlock(statements) { Line = open.Line };
    this._unit = open.Saved;
    this.Record(() => this._unit = open.Unit, () => this._unit = open.Saved);
    var owner = this._unit;
    owner.Pad.Add(open.Unit);
    this.Mutate(() => owner.Pad.Remove(open.Unit), () => owner.Pad.Add(open.Unit));
    return new PerlAnonSub(new PerlSub(null, null, [], body, open.Unit) { Line = open.Line });
  }

  /// <summary>
  /// The word where no call form fits, answering as the tail of the hand's <c>ParseBareword</c> does —
  /// its string where the hand returns one, and the hand's own refusal where it throws. Nothing is
  /// consumed here: whatever still has to be parsed is a call form, and those are the rules standing
  /// before this one. A keyword whose rule has not landed yet stays unparsed rather than a bareword.
  /// </summary>
  private PerlExpr? WordValue(PerlToken word) {
    if (word.AutoQuoted)
      return new PerlString(word.Text) { Line = word.Line, Bareword = true };
    var name = word.Text;
    if (KeywordStatements.Contains(name))
      throw new PerlSyntaxException($"syntax error: unexpected '{name}'", word.Line);
    if (name == "dump")
      throw new PerlSyntaxException("syntax error: dump() must be written as CORE::dump() as of Perl 5.30", word.Line);
    if (PendingKeywords.Contains(name))
      return null;
    if (name.EndsWith("::", StringComparison.Ordinal))
      return new PerlString(name[..^2]) { Line = word.Line, Bareword = true };

    var qualified = Rooted(name);
    if (this.Peek().Is("->"))
      return new PerlString(qualified) { Line = word.Line, Bareword = true };

    var lexer = this.ActiveLexer;
    var at = lexer.SkipSpace(word.End);
    var isQualified = name.Contains("::", StringComparison.Ordinal);
    if (at == word.End || this.IsOperatorAfterBareword(lexer.At(at), at))
      return new PerlString(qualified) { Line = word.Line, Bareword = true };
    if (this.IsAmbiguousAfterBareword(lexer.At(at), at)) {
      if (isQualified || this.MayImport)
        throw new PerlUnsupportedException($"'{name} {lexer.At(at)}', whose parse depends on whether a module or BEGIN code defines {name}", word.Line);
      return new PerlString(qualified) { Line = word.Line, Bareword = true };
    }

    this.EnterTerm();
    var next = this.Peek();
    var startsTerm = this.CanStartTermOf(next);
    this.LeaveTerm();
    if (!startsTerm)
      return new PerlString(qualified) { Line = word.Line, Bareword = true };
    if (isQualified || this.MayImport)
      throw new PerlUnsupportedException($"'{name}' followed by a term: a call only if a module or BEGIN code defines {name}", word.Line);
    if (next.Is("{") || next.Is("[") || next.Is("("))
      throw new PerlUnsupportedException($"the bareword {name} followed by '{next.Text}'", word.Line);
    throw new PerlSyntaxException($"syntax error: bareword \"{name}\" followed by a term (\"{Near(next)}\")", word.Line);
  }

  /// <summary>A left fold of one tier's operators; the chain of the comparison tiers is <see cref="FoldChain"/>.</summary>
  private PerlExpr FoldLeft(PerlExpr left, List<Op>? operations) {
    if (operations is null)
      return left;

    foreach (var operation in operations)
      left = new PerlBinary(operation.Operator.Text, left, operation.Right) { Line = operation.Operator.Line };

    return left;
  }

  /// <summary>
  /// The comparisons of one tier (perlop, "Operator Precedence and Associativity"): the relational and
  /// the equality operators chain, <c>&lt;=&gt;</c>, <c>cmp</c> and <c>~~</c> do not combine with any
  /// operator of their tier — the same refusal <c>ParseComparisons</c> raises.
  /// </summary>
  private PerlExpr FoldChain(PerlExpr left, List<Op>? operations) {
    static bool Chains(string op) => op is not ("<=>" or "cmp" or "~~");
    if (operations is null)
      return left;

    if (operations.Count == 1)
      return new PerlBinary(operations[0].Operator.Text, left, operations[0].Right) { Line = operations[0].Operator.Line };

    var operators = new List<string>();
    var operands = new List<PerlExpr> { left };
    foreach (var operation in operations) {
      var text = operation.Operator.Text;
      if (operators.Count > 0 && (!Chains(text) || !Chains(operators[^1])))
        throw this.UnexpectedAt(operation.Operator, "an operator of another precedence level");

      operators.Add(text);
      operands.Add(operation.Right);
    }

    return new PerlComparisonChain(operators, operands) { Line = operations[0].Operator.Line };
  }

  /// <summary>The binding tier: a pattern with no target takes the left side into itself, else the binary form.</summary>
  private PerlExpr FoldBind(PerlExpr left, List<Op>? operations) {
    if (operations is null)
      return left;

    foreach (var operation in operations)
      left = operation.Right is PerlPattern { Target: null } bound
        ? bound with { Target = left, Negated = operation.Operator.Text == "!~", Line = operation.Operator.Line }
        : new PerlBinary(operation.Operator.Text, left, operation.Right) { Line = operation.Operator.Line };

    return left;
  }

  /// <summary>The comma list: separators without an item after them still make the list, as ParseCommaList returns it.</summary>
  private PerlExpr CommaList(PerlExpr first, List<CommaPart>? rest) {
    if (rest is null)
      return first;

    var items = new List<PerlExpr> { first };
    foreach (var part in rest)
      if (part.Item is { } item)
        items.Add(item);

    return new PerlList(items) { Line = first.Line };
  }

  /// <summary>The list a parenthesis makes: the flattened items of its expression, marked as the parenthesis's own.</summary>
  private PerlExpr ParenList(PerlExpr? items, int line)
    => items is null
      ? new PerlList([]) { Line = line, Parenthesized = true }
      : items is PerlList { Parenthesized: false } list
        ? list with { Parenthesized = true }
        : new PerlList([items]) { Line = line, Parenthesized = true };

  private PerlExpr ParenSlice(PerlExpr? items, PerlExpr index, int open, int bracket)
    => new PerlSlice(ParenList(items, open), index, false, false) { Line = bracket };

  /// <summary>The items of an argument list: the flattened commas of its one expression.</summary>
  private List<PerlExpr> ArgItems(PerlExpr expression)
    => expression is PerlList { Parenthesized: false } list ? new(list.Items) : [expression];

  private List<PerlExpr> ArgItemsOf(PerlExpr? items) => items is null ? [] : ArgItems(items);

  /// <summary>The call of <c>&amp;name</c>; a name that starts at the global package reads as rooted there.</summary>
  private PerlCall CodeCall(PerlToken token, List<PerlExpr>? arguments)
    => new(token.Text.StartsWith("::", StringComparison.Ordinal) ? "main" + token.Text : token.Text, arguments) {
      Line = token.Line, Ampersand = true, Parenthesized = arguments is not null
    };

  /// <summary>
  /// A variable before its subscript. The lexical resolves through the scope: declarations declare as
  /// they read and the statement end introduces them, so the lookup answers what the hand's scope
  /// would at the same point of the parse.
  /// </summary>
  private PerlVariable VarLeaf(char sigil, PerlToken token)
    => new(sigil, token.Text, this.Lookup(sigil, token.Text)) { Line = token.Line };

  /// <summary>The version string a <c>v5.36.0</c> token says: its numbers as characters.</summary>
  private string VersionText(string text) {
    var parts = text.TrimStart('v').Replace("_", "", StringComparison.Ordinal).Split('.');
    var chars = new System.Text.StringBuilder();
    foreach (var part in parts)
      chars.Append(char.ConvertFromUtf32(Math.Min(int.Parse(part, CultureInfo.InvariantCulture), 0x10FFFF)));

    return chars.ToString();
  }

  /// <summary>The refusal of the hand parser, same words, same token.</summary>
  private PerlSyntaxException UnexpectedAt(PerlToken token, string wanted)
    => new(token.Kind == PerlTokenKind.End
      ? $"syntax error: missing {wanted} at end of file"
      : $"syntax error near \"{Near(token)}\", expected {wanted}", token.Line);

  private static string Near(PerlToken token) => token.Text.Length > 20 ? token.Text[..20] : token.Text;

  // ---- quoted conversions ----

  bool IQuoteHost.Utf8 => this._scope.Utf8;

  bool IQuoteHost.Feature(string name) => this.Feature(name);

  int IQuoteHost.Line => this.Peek().Line;

  PerlVariable IQuoteHost.Variable(char sigil, string name, int line)
    => new(sigil, name, this.Lookup(sigil, name)) { Line = line };

  PerlSyntaxException IQuoteHost.Error(string message, int line) => new($"syntax error: {message}", line);

  /// <summary>A quoted token in the term reading: a string, a quote-like word, a pattern, a substitution,
  /// a transliteration, a heredoc or a glob — everything the lexer scans whole in one reading.
  /// Whether it is a word list rides a field for the slice alternative's guard, as the sub name does.</summary>
  private PerlToken? ReadQuoteTerm() {
    if (this.Peek() is not { Kind: PerlTokenKind.Quote or PerlTokenKind.Match or PerlTokenKind.Substitute or PerlTokenKind.Transliterate or PerlTokenKind.Heredoc or PerlTokenKind.Glob } token)
      return null;

    var result = this.TokenAt(this.Mark++);
    var saved = this._quotedWords;
    var wordList = token.Keyword == "qw";
    this._quotedWords = wordList;
    this.Record(() => this._quotedWords = saved, () => this._quotedWords = wordList);
    return result;
  }

  /// <summary>Whether the quoted atom just read is a word list — the one the hand lets a subscript take.</summary>
  private bool quoted_words() => this._quotedWords;

  /// <summary>
  /// The quoted atom, converted as the shared <see cref="PerlStrings"/> converts it; the host states only
  /// what the conversion cannot know on its own: this scope, these lexicals, this re-parse.
  /// </summary>
  private PerlExpr QuotedExpr(PerlToken token) => PerlStrings.ParseQuoted(this, token);

  /// <summary>
  /// The slice of a word list, the quoted atom the hand subscripts. Only the list takes a subscript:
  /// any other quoted atom leaves the bracket where it stands, unowned by the expression before it.
  /// </summary>
  private PerlExpr WordsSlice(PerlToken token, PerlExpr? index, int line) {
    var words = PerlStrings.ParseQuoted(this, token);
    if (words is not PerlWords)
      throw this.RaiseSyntaxErrorOnNextToken("expected an operator or ';'");
    return new PerlSlice(words, index ?? new PerlList([]) { Line = line }, false, false) { Line = line };
  }

  /// <summary>The dereference-cast token — <c>$$</c>, <c>$#</c>, <c>@</c>, <c>%</c>, <c>&amp;</c>, <c>*</c> —
  /// read whole in the term reading; its text names the alternative the grammar picks by head guard.</summary>
  private PerlToken? ReadCastTerm() => this.Peek().Kind == PerlTokenKind.Cast ? this.TokenAt(this.Mark++) : null;

  /// <summary>The nested <c>$$</c> of <c>${$x}</c> and <c>$$ro</c>: the one cast text an operand may start with.</summary>
  private PerlToken? ReadCastScalarTerm() => this.Peek() is { Kind: PerlTokenKind.Cast, Text: "$" } ? this.TokenAt(this.Mark++) : null;

  private PerlToken? RefuseCastPeek() => throw this.UnexpectedAt(this.Peek(), "a variable or block after the sigil");

  /// <summary>The word <c>do</c>, never an autoquoted one. The builtin name goes with it: the <c>//</c>
  /// exception the unary-operand guard honors belongs to builtin words, and a stale one would misrule here.</summary>
  private PerlToken? ReadDoWord() => this.ReadKeywordAsBuiltinOperandHost("do");

  /// <summary>The word <c>eval</c>, read as <see cref="ReadDoWord"/> reads <c>do</c>.</summary>
  private PerlToken? ReadEvalWord() => this.ReadKeywordAsBuiltinOperandHost("eval");

  private PerlToken? ReadKeywordAsBuiltinOperandHost(string text) {
    if (this.Peek() is not { Kind: PerlTokenKind.Word, AutoQuoted: false } token || token.Text != text)
      return null;
    var result = this.TokenAt(this.Mark++);
    var saved = this._builtinName;
    this._builtinName = "";
    this.Record(() => this._builtinName = saved, () => this._builtinName = "");
    return result;
  }

  /// <summary>The sigil of the cast about to be read, named in the term reading — <c>%</c>, <c>&amp;</c>
  /// and <c>*</c> are operators in the other one, where only the operand's reading calls them sigils.</summary>
  private bool cast_text(string text) {
    this.EnterTerm();
    var token = this.Peek();
    var result = token is { Kind: PerlTokenKind.Cast } && token.Text == text;
    this.LeaveTerm();
    return result;
  }

  private bool cast_dollar() => this.cast_text("$");

  private bool cast_at() => this.cast_text("@");

  private bool cast_percent() => this.cast_text("%");

  private bool cast_amp() => this.cast_text("&");

  private bool cast_star() => this.cast_text("*");

  private bool cast_last() => this.cast_text("$#");

  private bool tight_index() {
    var token = this.Peek();
    return token.Is("[") && !token.SpaceBefore;
  }

  private bool tight_key() {
    var token = this.Peek();
    return token.Is("{") && !token.SpaceBefore;
  }

  private PerlDeref CastDeref(PerlToken cast, PerlExpr inner, char sigil) => new(sigil, inner) { Line = cast.Line };

  private PerlExpr CastPlain(PerlToken cast, PerlExpr inner) => new PerlDeref(cast.Text[0], inner) { Line = cast.Line };

  /// <summary>A nested <c>$$</c> whose operand took a subscript is no scalar reference: the operand of
  /// a cast is read by the operand rule, and only the plain form of it is a deref the outer cast keeps.</summary>
  private PerlExpr CastNested(PerlToken marker) => throw this.UnexpectedAt(marker, "a scalar");

  /// <summary>The block of <c>@{ ... }</c>: an expression, or statements whose last value is the reference.</summary>
  private PerlExpr DerefBlock(PerlBlock block)
    => block.Statements is [PerlExpressionStatement { Modifier: null } only] ? only.Expression : new PerlDoBlock(block) { Line = block.Line };

  private PerlExpr DoFile(PerlToken word, PerlExpr? file) {
    if (file is null)
      throw this.DoRefusal();
    var call = new PerlCall("do", this.Singleton(file)) { Line = word.Line, Builtin = true };
    this._ownWrites[call] = false;
    return call;
  }

  /// <summary>The parenthesized file of <c>do</c>: the empty list refuses just as the bare form does.</summary>
  private PerlExpr DoFileArgs(PerlToken word, List<PerlExpr> args) {
    if (args.Count == 0)
      throw this.DoRefusal();
    var call = new PerlCall("do", args) { Line = word.Line, Builtin = true };
    this._ownWrites[call] = true;
    return call;
  }

  /// <summary>The call form of <c>eval</c>: the hand's node carries no flag of its own, yet its argument
  /// read wrote the field — the value rides the record for the replay of <see cref="LastWriteIn"/>.</summary>
  private PerlExpr EvalRead(PerlToken word, List<PerlExpr> args, bool parenthesizedRead) {
    var call = new PerlCall("eval", args) { Line = word.Line, Builtin = true };
    this._ownWrites[call] = parenthesizedRead;
    return call;
  }

  private PerlSyntaxException DoRefusal() => this.UnexpectedAt(this.Peek(), "a block or a file after do");

  /// <summary>
  /// Re-parses the code embedded in an interpolated string: the two readings give way to two nested
  /// lexers over the substring, and the nested reading owns its text wholly - the mark, the journals,
  /// the effects and the memo generation are stowed for its span and given back whole, for its
  /// positions are positions in another text. The memo turns over twice: once for the nested parse,
  /// whose entries live under their own state, and once on returning, so no entry crosses the
  /// boundary in either direction. The block form enters a scope of its own, as the hand's does.
  /// </summary>
  PerlExpr IQuoteHost.ParseEmbedded(PerlText text, int start, int end, bool block) {
    var savedMode = this.Mode;
    var savedTerm = this._termLexer;
    var savedOperator = this._operatorLexer;
    var savedTermJournal = this._termJournal.ToArray();
    var savedOperatorJournal = this._operatorJournal.ToArray();
    var savedMark = base.Mark;
    var savedEffects = this._effects.ToArray();
    var savedGeneration = this._pragmaGeneration;
    var savedScope = this._scope;
    var savedUnit = this._unit;
    var savedEmbedded = this._embeddedParse;
    this._embeddedParse = true;
    this._termLexer = new PerlLexer(text, start, end, this._host, nested: true, splitsSmartmatch: false, lastClosesTerm: true);
    this._operatorLexer = new PerlLexer(text, start, end, this._host, nested: true, splitsSmartmatch: false, lastClosesTerm: true);
    this._termJournal.Clear();
    this._operatorJournal.Clear();
    this._effects.Clear();
    this.NextWorld();
    base.Mark = 0;
    try {
      var line = this._operatorLexer.Line;
      if (block) {
        this.EnterScope();
        var statements = this.Statements_rule() ?? [];
        this.ExitScope();
        return new PerlDoBlock(new PerlBlock(statements) { Line = line }) { Line = line };
      }

      var expression = this.Expression_rule();
      this.SwitchMode(OperatorMode);
      var token = this.Peek();
      if (expression is null || token.Kind != PerlTokenKind.End)
        throw this.UnexpectedAt(token, "the end of the interpolated expression");
      return expression;
    } finally {
      this._embeddedParse = savedEmbedded;
      this.Mode = savedMode;
      this._termLexer = savedTerm;
      this._operatorLexer = savedOperator;
      this._termJournal.Clear();
      this._termJournal.AddRange(savedTermJournal);
      this._operatorJournal.Clear();
      this._operatorJournal.AddRange(savedOperatorJournal);
      this._scope = savedScope;
      this._unit = savedUnit;
      base.Mark = savedMark;
      this._effects.Clear();
      this._effects.AddRange(savedEffects);
      this._pragmaGeneration = savedGeneration;
      this.BumpState();
    }
  }

}

/// <summary>An operator with the operand that followed it, one step of a binary tier.</summary>
internal sealed record Op(PerlToken Operator, PerlExpr Right);

/// <summary>One comma-separated part of a comma list; null where the separator ran to the end.</summary>
internal sealed record CommaPart(PerlExpr? Item);

/// <summary>A statement's postfix modifier: the word and its condition.</summary>
internal sealed record ModifierInfo(PerlToken Word, PerlExpr Expression);

/// <summary>The variable list of a declaration: the variables and whether they wore parentheses.</summary>
internal sealed record DeclFormInfo(List<PerlVariable> Variables, bool Parenthesized);

/// <summary>The head of a list-with-block call: its block, its sub-name handle, or its first expression.</summary>
internal sealed record BlockHeadInfo(PerlBlock? Block, PerlExpr? Handle, PerlExpr? First);

/// <summary>
/// The state a statement is stamped with, read at the peek before it: the line of its first token, the
/// package it begins in, and whether <c>use integer</c> holds there.
/// </summary>
internal sealed record HeadInfo(int Line, string Package, bool Integer);

/// <summary>One clause of an if statement: its condition and the block it guards.</summary>
internal sealed record IfClause(PerlExpr Condition, PerlBlock Body);

/// <summary>The loop variables of a for head and the declarator they wear, read before the header parens.</summary>
internal sealed record LoopVarSpec(PerlDeclarator? Declarator, List<PerlVariable> Variables);

/// <summary>The phase a block runs in and the unit its body declares into, swapped by the open and given back by the close.</summary>
internal sealed record PhaseOpenInfo(string Phase, PerlUnit Saved);

/// <summary>The variable a catch binds and the block it guards.</summary>
internal sealed record CatchInfo(PerlVariable Variable, PerlBlock Body);

/// <summary>The unit an anonymous block argument declares in, the unit it gave way to, and the brace's line.</summary>
internal sealed record AnonBlockOpen(PerlUnit Saved, PerlUnit Unit, int Line);

/// <summary>The prototype, signature and attributes a sub head read.</summary>
internal sealed record SubParts(string? Prototype, List<PerlParameter>? Signature, List<string> Attributes);

/// <summary>The paren after a sub head: a prototype or a signature, whichever the feature says it is.</summary>
internal sealed record ProtoSigInfo(string? Prototype, List<PerlParameter>? Signature);

/// <summary>The default of a signature parameter: the operator that set it and the value behind it.</summary>
internal sealed record SigDefaultInfo(string Op, PerlExpr? Value);
