using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The LR reading of Perl 5 (#1676, ADR 1001), measured beside the frontend's parser
/// (<see cref="PerlGrammarParser"/>) and not used by it. The tables of <c>perl.y</c> drive the parse
/// (<see cref="LrEngine"/>); this class is the state the reductions and the lexer share. It resolves
/// lexical variables while it parses, as perl does - a <c>my</c> variable becomes visible after its
/// statement or after the condition of a compound statement - follows the lexical pragmas that change
/// the grammar (<c>use feature</c>, feature bundles of <c>use VERSION</c>, <c>use utf8</c>,
/// <c>use integer</c>, <c>use constant</c>, <c>use subs</c>) and knows the subs declared before a call,
/// with their prototypes. What it cannot decide without running the file - a source filter, a keyword
/// plugin, a call whose parse depends on a sub a module may import - it refuses by name.
/// </summary>
internal sealed partial class PerlLrParser : IPerlLexerHost {

  private sealed class Scope {

    public Scope(Scope? parent) {
      this.Parent = parent;
      if (parent is null) {
        this.Features = new HashSet<string>(PerlPragmas.DefaultFeatures, StringComparer.Ordinal);
        return;
      }
      this.Features = parent.Features;
      this.Integer = parent.Integer;
      this.Utf8 = parent.Utf8;
      this.Package = parent.Package;
    }

    public Scope? Parent { get; }

    public Dictionary<string, PerlLexical> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>The lexicals declared in this scope that are not visible yet.</summary>
    public List<PerlLexical> Pending { get; } = [];

    public HashSet<string> Features { get; set; }

    public bool Integer { get; set; }

    public bool Utf8 { get; set; }

    public string Package { get; set; } = "main";

  }

  private sealed record KnownSub(string? Prototype, bool Imported);

  private readonly string _file;
  private PerlLexer _lexer;
  private Scope _scope = new(null);
  private PerlUnit _unit;

  /// <summary>The entries of the package variables the file names.</summary>
  private readonly PerlPackageVariables _packageVariables;
  private readonly Dictionary<string, KnownSub> _subs = new(StringComparer.Ordinal);
  private readonly List<PerlSubDeclaration> _defined = [];
  private readonly HashSet<string> _unknownImporters = new(StringComparer.Ordinal);
  private bool _beginCode;
  private readonly HashSet<string> _usedModules = new(StringComparer.Ordinal);

  private PerlLrParser(string file, string source) {
    this._file = file;
    this._unit = new PerlUnit("main", null);
    this._packageVariables = new PerlPackageVariables(this._unit);
    this._lexer = new PerlLexer(new PerlText(source, 1), 0, source.Length, this, nested: false);
    foreach (var (name, prototype) in PerlPragmas.CoreFunctions)
      this._subs[name] = new KnownSub(prototype, false);
  }

  /// <summary>Refuses a <c>#!</c> line naming switches that change the program: no parse of the text alone follows them.</summary>
  private static void RefuseSwitches(string source) {
    if (source.StartsWith("#!", StringComparison.Ordinal)) {
      var end = source.IndexOf('\n');
      var shebang = end < 0 ? source : source[..end];
      if (shebang.Contains("perl", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(shebang, @"\s-[A-Za-z0-9]*[npaFl0xiE]"))
        throw new PerlUnsupportedException("command-line switches on the #! line that change the program", 1);
    }
  }

  /// <summary>The constants <c>use constant</c> declared, by qualified name, with their values.</summary>
  public Dictionary<string, PerlExpr?> Constants { get; } = new(StringComparer.Ordinal);

  bool IPerlLexerHost.ApostropheSeparates => this._scope.Features.Contains("apostrophe_as_package_separator");

  bool IPerlLexerHost.Utf8 => this._scope.Utf8;

  private string Package => this._scope.Package;

  private bool Feature(string name) => this._scope.Features.Contains(name);

  /// <summary>Whether a module of unknown exports, or BEGIN-time code, may have defined subs this parse cannot see.</summary>
  private bool MayImport => this._unknownImporters.Count > 0 || this._beginCode;

  // ---- tokens ----

  private PerlToken PeekTerm() => this._lexer.Peek(term: true);

  private PerlToken PeekOperator() => this._lexer.Peek(term: false);

  private PerlToken NextTerm() => this._lexer.Next(term: true);

  private PerlToken NextOperator() => this._lexer.Next(term: false);

  private bool AcceptOperator(string text) {
    if (!this.PeekOperator().Is(text))
      return false;
    this.NextOperator();
    return true;
  }

  private bool AcceptTerm(string text) {
    if (!this.PeekTerm().Is(text))
      return false;
    this.NextTerm();
    return true;
  }

  private void ExpectOperator(string text) {
    var token = this.PeekOperator();
    if (!token.Is(text))
      throw this.Unexpected(token, $"'{text}'");
    this.NextOperator();
  }

  private PerlSyntaxException Unexpected(PerlToken token, string wanted)
    => new(token.Kind == PerlTokenKind.End
      ? $"syntax error: missing {wanted} at end of file"
      : $"syntax error near \"{Near(token)}\", expected {wanted}", token.Line);

  private static string Near(PerlToken token) => token.Text.Length > 20 ? token.Text[..20] : token.Text;

  private PerlSyntaxException Error(string message, int line) => new($"syntax error: {message}", line);

  private int Line => this._lexer.Line;

  // ---- scopes and lexicals ----

  private PerlLexical Declare(char sigil, string name, PerlDeclarator kind) {
    var lexical = new PerlLexical(sigil, name, kind, this._unit, this.Package);
    this._unit.Lexicals.Add(lexical);
    this._unit.Pad.Add(lexical);
    this._scope.Pending.Add(lexical);
    return lexical;
  }

  /// <summary>Makes the lexicals declared so far visible, as perl does at the end of a statement or after a condition.</summary>
  private void Introduce() {
    foreach (var lexical in this._scope.Pending)
      this._scope.Names[lexical.PadName] = lexical;
    this._scope.Pending.Clear();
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

  private PerlVariable Variable(char sigil, string name, int line)
    => new(sigil, name, this.Lookup(sigil, name) ?? this._packageVariables.Entry(sigil, name, this.Package)) { Line = line };

  // ---- statements ----

  private static readonly HashSet<string> _statementKeywords = new(StringComparer.Ordinal) {
    "if", "unless", "while", "until", "for", "foreach", "sub", "package", "use", "no", "format", "do", "eval", "my", "our",
    "local", "return", "print", "else", "elsif", "continue", "BEGIN", "END", "INIT", "CHECK", "UNITCHECK", "and", "or", "not",
    "xor", "x", "lt", "gt", "le", "ge", "eq", "ne", "cmp", "q", "qq", "qw", "qr", "qx", "m", "s", "tr", "y", "default"
  };

  private bool IsLabel(PerlToken token) {
    if (_statementKeywords.Contains(token.Text) || token.Text.Contains("::", StringComparison.Ordinal))
      return false;
    var after = this._lexer.SkipSpace(token.End);
    return this._lexer.At(after) == ':' && this._lexer.At(after + 1) != ':';
  }

  private bool NextIsIdentifier(int position) {
    var at = this._lexer.SkipSpace(position);
    var c = this._lexer.At(at);
    return PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && this._lexer.At(at + 1) == ':';
  }

  private bool NextIs(int position, char c) => this._lexer.At(this._lexer.SkipSpace(position)) == c;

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
    "skip_all_without_unicode_tables", "set_up_inc", "is_miniperl", "diag", "note", "ok", "is", "pass", "fail", "BAIL_OUT", "watchdog"
  };

  /// <summary>Reads an identifier at the position directly, without the term/operator lexing; <see langword="null"/> if none.</summary>
  private string? ReadIdentifier() {
    var start = this._lexer.SkipSpace(this._lexer.Position);
    var c = this._lexer.At(start);
    if (c == '\'' && this.Feature("apostrophe_as_package_separator") && PerlLexer.IsIdentifierStart(this._lexer.At(start + 1), this._scope.Utf8)) {
      var rest = this._lexer.ScanIdentifier(start + 1);
      this._lexer.Position = rest;
      return "main::" + this._lexer.IdentifierText(start + 1, rest);
    }
    if (!(PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && this._lexer.At(start + 1) == ':'))
      return null;
    var end = this._lexer.ScanIdentifier(start);
    this._lexer.Position = end;
    var text = this._lexer.IdentifierText(start, end);
    return text.StartsWith("::", StringComparison.Ordinal) ? "main" + text : text;
  }

  // ---- subs ----

  /// <summary>Whether perl makes a sub a constant (perlsub, "Constant Functions"): an empty prototype and a body of one constant expression.</summary>
  private static bool IsConstantSub(PerlSub sub)
    => sub.Prototype == "" && sub.Body!.Statements is [PerlExpressionStatement { Modifier: null, Expression: var value }] && IsConstantExpression(value);

  /// <summary>The binary operators perl does not fold even between constants: matches, the logical operators and the ranges.</summary>
  private static readonly HashSet<string> _unfoldedOperators = new(StringComparer.Ordinal) { "=~", "!~", "&&", "||", "//", "and", "or", "xor", "..", "..." };

  /// <summary>The unary operators perl folds.</summary>
  private static readonly HashSet<string> _foldedUnaryOperators = new(StringComparer.Ordinal) { "-", "!", "~" };

  private static bool IsConstantExpression(PerlExpr expression) => expression switch {
    PerlNumber or PerlString => true,
    PerlCall { Name: "undef", Arguments.Count: 0 } => true,
    PerlUnary { Operand: { } operand } unary when _foldedUnaryOperators.Contains(unary.Operator) => IsConstantExpression(operand),
    PerlBinary binary when !_unfoldedOperators.Contains(binary.Operator) => IsConstantExpression(binary.Left) && IsConstantExpression(binary.Right),
    PerlList { Items: [var only], Parenthesized: true } => IsConstantExpression(only),
    _ => false
  };

  private void ParseAttributes(List<string> attributes) {
    while (this._lexer.At(this._lexer.SkipSpace(this._lexer.Position)) == ':' && this._lexer.At(this._lexer.SkipSpace(this._lexer.Position) + 1) != ':') {
      this._lexer.Position = this._lexer.SkipSpace(this._lexer.Position) + 1;
      while (true) {
        var name = this.ReadIdentifier();
        if (name is null)
          break;
        var at = this._lexer.Position;
        if (this._lexer.At(at) == '(') {
          var (body, after) = this._lexer.ScanDelimited(at);
          this._lexer.Position = after;
          name += "(" + body.Value + ")";
        }
        attributes.Add(name);
        var next = this._lexer.SkipSpace(this._lexer.Position);
        if (this._lexer.At(next) == ':' && this._lexer.At(next + 1) != ':')
          this._lexer.Position = next + 1;
      }
    }
  }

  private string ReadPrototype() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var (body, after) = this._lexer.ScanDelimited(at);
    this._lexer.Position = after;
    return new string([.. body.Value.Where(c => !char.IsWhiteSpace(c))]);
  }

  /// <summary>Adds a parameter in the order perl requires: mandatory before optional, the slurpy one last and alone.</summary>
  private void AddParameter(List<PerlParameter> parameters, PerlParameter parameter) {
    if (parameters.Count > 0 && parameters[^1].Sigil != '$')
      throw this.Error(parameter.Sigil == '$' ? "Slurpy parameter not last" : "Multiple slurpy parameters not allowed", parameter.Line);
    if (parameter.Sigil == '$' && parameter.DefaultOperator is null && parameters.Exists(p => p.DefaultOperator is not null))
      throw this.Error("Mandatory parameter follows optional parameter", parameter.Line);
    parameters.Add(parameter);
  }

  // ---- use / no ----

  private bool FollowedByComma(int position) {
    var at = this._lexer.SkipSpace(position);
    return this._lexer.At(at) == ',' || this._lexer.At(at) == '=' && this._lexer.At(at + 1) == '>';
  }

  private void UseVersion(string version) {
    var minor = PerlPragmas.MinorVersion(version);
    if (minor < 0)
      throw this.Error($"Perl {version} required--this is only v5.42", this.Line);
    if (minor > 42)
      throw this.Error($"Perl {version} required--this is only v5.42", this.Line);
    if (minor >= 10)
      this._scope.Features = new HashSet<string>(PerlPragmas.Bundle(minor), StringComparer.Ordinal);
    if (minor >= 39)
      foreach (var name in PerlPragmas.BuiltinBundle)
        this.ImportBuiltin(name);
  }

  private void ApplyPragma(bool no, string module, PerlExpr? imports, bool empty, int line) {
    var words = ConstantWords(imports);
    switch (module) {
      case "feature" or "experimental":
        this.ApplyFeatures(no, words ?? [], module == "experimental");
        return;
      case "integer":
        this._scope.Integer = !no;
        return;
      case "utf8":
        this._scope.Utf8 = !no;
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
          this._subs[this.Qualify(name)] = new KnownSub(null, false);
        return;
    }
    this._usedModules.Add(module);
    if (no || PerlPragmas.IsQuiet(module))
      return;
    if (empty)
      return;
    var defaults = PerlPragmas.DefaultExports(module);
    if (module is "Test::More" or "Test::Simple" && defaults is not null) {
      foreach (var name in defaults)
        this._subs[this.Qualify(name)] = new KnownSub(PerlPragmas.ExportedPrototype(module, name), true);
      return;
    }
    if (imports is null) {
      if (defaults is null) {
        this._unknownImporters.Add(module);
        return;
      }
      foreach (var name in defaults)
        this._subs[this.Qualify(name)] = new KnownSub(PerlPragmas.ExportedPrototype(module, name), true);
      return;
    }
    if (words is null) {
      this._unknownImporters.Add(module);
      return;
    }
    foreach (var word in words) {
      if (word.Length == 0)
        continue;
      if (word[0] is ':' or '-' or '!' or '/' || char.IsAsciiDigit(word[0])) {
        this._unknownImporters.Add(module);
        continue;
      }
      if (word[0] is '$' or '@' or '%' or '*')
        continue;
      var name = word[0] == '&' ? word[1..] : word;
      this._subs[this.Qualify(name)] = new KnownSub(PerlPragmas.ExportedPrototype(module, name), true);
    }
  }

  /// <summary>A function of <c>builtin</c> imported lexically, as <c>use builtin</c> and <c>use v5.40</c> do: a <c>state &amp;name</c> in the pad.</summary>
  private void ImportBuiltin(string name) {
    var lexical = this.Declare('&', name, PerlDeclarator.State);
    this._scope.Names[lexical.PadName] = lexical;
    this._scope.Pending.Remove(lexical);
    this._subs[this.Qualify(name)] = new KnownSub(name is "true" or "false" or "inf" or "nan" ? "" : "$", false);
  }

  private string Qualify(string name) => name.Contains("::", StringComparison.Ordinal) ? name : this.Package + "::" + name;

  private void ApplyFeatures(bool no, IReadOnlyList<string> names, bool experimental) {
    var features = new HashSet<string>(this._scope.Features, StringComparer.Ordinal);
    foreach (var raw in names) {
      var name = raw;
      if (name.StartsWith(':')) {
        var bundle = PerlPragmas.NamedBundle(name[1..]) ?? throw this.Error($"Feature bundle \"{name[1..]}\" is not supported by Perl 5.42", this.Line);
        if (no)
          features.ExceptWith(bundle);
        else
          features.UnionWith(bundle);
        continue;
      }
      if (!PerlPragmas.AllFeatures.Contains(name)) {
        if (experimental || name is "postderef" or "lexical_subs" or "array_base")
          continue;
        throw this.Error($"Feature \"{name}\" is not supported by Perl 5.42", this.Line);
      }
      if (no)
        features.Remove(name);
      else
        features.Add(name);
    }
    if (no && names.Count == 0)
      features = new HashSet<string>(PerlPragmas.DefaultFeatures, StringComparer.Ordinal);
    this._scope.Features = features;
  }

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
    this._subs[qualified] = new KnownSub("", false);
    this.Constants[qualified] = value;
  }

  private static string? ConstantString(PerlExpr expression) => expression switch {
    PerlString s => s.Value,
    _ => null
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

}
