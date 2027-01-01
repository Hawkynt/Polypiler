using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>The hand-written half's <c>use</c> and <c>no</c> with the pragmas they apply, the subs with their heads, and the variable declarations.</summary>
internal sealed partial class PerlGrammarParser {

  // ---------------------------------------------------------------- use / no

  private readonly Stack<(bool No, int Line)> _uses = new();
  private readonly Stack<PerlUnit> _importUnits = new();

  private PerlToken? ReadUseVersion() {
    var token = this.PeekTerm();
    return token.Kind is PerlTokenKind.Number or PerlTokenKind.Version ? this.NextTerm() : null;
  }

  private PerlToken ReadUseModule() {
    var token = this.PeekTerm();
    var module = this.ReadIdentifier() ?? throw this.Unexpected(token, "a module name or version");
    if (PerlPragmas.ChangesGrammar(module))
      throw new PerlUnsupportedException($"the module {module}, which changes the grammar of the file", this._uses.Peek().Line);
    return new PerlToken(PerlTokenKind.Word, module, 0, 0, 0);
  }

  private PerlToken? ReadUseModuleVersion() {
    var next = this.PeekTerm();
    return next.Kind is PerlTokenKind.Number or PerlTokenKind.Version && !this.FollowedByComma(next.End) ? this.NextTerm() : null;
  }

  private bool imports_follow() {
    var token = this.PeekTerm();
    return !token.Is(";") && !token.Is("}") && token.Kind != PerlTokenKind.End;
  }

  private PerlToken OpenImports() {
    this._importUnits.Push(this._unit);
    this._unit = new PerlUnit("BEGIN", this._unit);
    return NoToken;
  }

  private PerlExpr CloseImports(PerlExpr imports) {
    this._unit = this._importUnits.Pop();
    return imports;
  }

  private PerlStatement UseVersionStatement(PerlToken version) {
    var (no, _) = this._uses.Pop();
    if (!no)
      this.UseVersion(version.Text);
    return new PerlUse(no, null, version.Text, null);
  }

  private PerlStatement UseModuleStatement(PerlToken module, PerlToken? version, PerlExpr? imports) {
    var (no, line) = this._uses.Pop();
    var empty = imports is PerlList { Items.Count: 0, Parenthesized: true };
    this.ApplyPragma(no, module.Text, imports, empty, line);
    return new PerlUse(no, module.Text, version?.Text, imports) { EmptyImports = empty };
  }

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
    foreach (var name in names) {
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

  private static string? ConstantString(PerlExpr expression) => expression is PerlString s ? s.Value : null;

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

  // ---------------------------------------------------------------- subs

  /// <summary>A sub whose head or body is being read: the unit it opens, and what its head declares.</summary>
  private sealed class SubFrame(string name, bool named, int nameLine, int line, PerlUnit saved, PerlUnit unit) {

    public string Name { get; } = name;

    public bool Named { get; } = named;

    public int NameLine { get; } = nameLine;

    public int Line { get; } = line;

    public PerlUnit Saved { get; } = saved;

    public PerlUnit Unit { get; } = unit;

    public List<string> Attributes { get; } = [];

    public string? Prototype { get; set; }

    public List<PerlParameter>? Signature { get; set; }

    public bool SignatureClosed { get; set; }

    public char PlaceholderSigil { get; set; }

    public bool PlaceholderDefault { get; set; }

    public PerlParameter? Parameter { get; set; }

  }

  private readonly Stack<SubFrame> _frames = new();
  private string _pendingSubName = "";
  private int _pendingSubLine;
  private bool _pendingSubNamed;
  private string _closedSubName = "";
  private int _closedSubLine;

  private void PendSub(string name, int line, bool named) {
    this._pendingSubName = name;
    this._pendingSubLine = line;
    this._pendingSubNamed = named;
  }

  /// <summary>The name after <c>sub</c>, read raw; a phase name before a block is the phase block.</summary>
  private PerlToken ReadSubName() {
    var line = this.Line;
    var raw = this.ReadIdentifier()!;
    this.PendSub(raw, line, named: true);
    return new PerlToken(PerlTokenKind.Word, raw, 0, 0, line);
  }

  /// <summary>Opens the unit and the scope of a sub, over its head and body.</summary>
  private PerlToken OpenSub() {
    var raw = this._pendingSubName;
    var named = this._pendingSubNamed;
    var name = !named ? "" : raw.Contains("::", StringComparison.Ordinal) ? raw : this.Package + "::" + raw;
    var unit = new PerlUnit(name, this._unit);
    this._frames.Push(new SubFrame(name, named, this._pendingSubLine, this.Line, this._unit, unit));
    this._pendingSubName = "";
    this._unit = unit;
    this.PushScope();
    return NoToken;
  }

  private PerlToken ReadSubAttributes() {
    this.ParseAttributes(this._frames.Peek().Attributes);
    return NoToken;
  }

  private bool signatures_on() => this.PeekTerm().Is("(") && this.Feature("signatures");

  private PerlToken? ReadPrototype() {
    if (!this.PeekTerm().Is("("))
      return null;
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var (body, after) = this._lexer.ScanDelimited(at);
    this._lexer.Position = after;
    this._frames.Peek().Prototype = new string([.. body.Value.Where(c => !char.IsWhiteSpace(c))]);
    return NoToken;
  }

  /// <summary>The end of a sub's head: a <c>prototype(...)</c> attribute counts, and a named sub is known from here on.</summary>
  private void FinishSubHead() {
    var frame = this._frames.Peek();
    if (frame.Attributes.FirstOrDefault(a => a.StartsWith("prototype(", StringComparison.Ordinal)) is { } declared)
      frame.Prototype = declared[10..^1].Replace(" ", "", StringComparison.Ordinal);
    if (frame.Named)
      this._subs[frame.Name] = new KnownSub(frame.Prototype, false);
  }

  private PerlToken OpenSubBody() {
    this.FinishSubHead();
    this.Introduce();
    return NoToken;
  }

  /// <summary>A sub without a body: a forward declaration ends its statement; an anonymous sub needs one.</summary>
  private PerlToken ReadNamedSubEnd() {
    this.FinishSubHead();
    if (!this._frames.Peek().Named)
      throw this.Unexpected(this.PeekTerm(), "a sub body");
    this.EndStatement();
    return NoToken;
  }

  private PerlSub CloseSub(SubBodyInfo body) {
    var frame = this._frames.Pop();
    this.PopScope();
    this._unit = frame.Saved;
    this._closedSubName = frame.Name;
    this._closedSubLine = frame.NameLine;
    return new PerlSub(frame.Prototype, frame.Signature, frame.Attributes, body.Body, frame.Unit) { Line = frame.Line };
  }

  private PerlStatement NamedSubDeclaration(PerlSub sub) {
    var qualified = this._closedSubName;
    if (sub.Body is not null) {
      var declaration = new PerlSubDeclaration(qualified, sub) { Line = this._closedSubLine, Package = this.Package };
      this._defined.RemoveAll(d => d.Name == qualified);
      if (!IsConstantSub(sub))
        this._defined.Add(declaration);
      else
        this.Constants[qualified] = ((PerlExpressionStatement)sub.Body.Statements[0]).Expression;
    }
    return new PerlSubDeclaration(qualified, sub);
  }

  private PerlToken? ReadAnonSubWord() {
    var token = this.ReadWordOf(WordClass.Sub);
    if (token is not null)
      this.PendSub("", 0, named: false);
    return token;
  }

  private PerlExpr AnonSubExpression(PerlToken word, PerlSub sub) {
    if (sub.Body is not null && !(sub.Attributes.Contains("const") && sub.Body.Statements is [PerlExpressionStatement { Modifier: null, Expression: var value }] && IsConstantExpression(value)))
      this._unit.Pad.Add(sub.Unit);
    return new PerlAnonSub(sub) { Line = word.Line };
  }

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

  // ---------------------------------------------------------------- signatures

  private PerlToken OpenSignature() {
    var frame = this._frames.Peek();
    frame.Signature = [];
    frame.SignatureClosed = false;
    return NoToken;
  }

  private bool signature_continues() => !this._frames.Peek().SignatureClosed && this.RawNext() != ')';

  /// <summary>An anonymous parameter, read raw: a bare sigil before <c>,</c>, <c>)</c> or <c>=</c>.</summary>
  private PerlToken? ReadSignaturePlaceholder() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var sigil = this._lexer.At(at);
    var follow = this._lexer.At(this._lexer.SkipSpace(at + 1));
    if (!(sigil is '$' or '@' or '%' && follow is ',' or ')' or '='))
      return null;
    var line = this._lexer.LineAt(at);
    this._lexer.Position = at + 1;
    var frame = this._frames.Peek();
    frame.PlaceholderSigil = sigil;
    frame.PlaceholderDefault = follow == '=';
    if (follow == '=')
      this._lexer.Position = this._lexer.SkipSpace(at + 1) + 1;
    return new PerlToken(PerlTokenKind.Operator, sigil.ToString(), at, at + 1, line);
  }

  private bool placeholder_default() => this._frames.Peek().PlaceholderDefault;

  private PerlToken AddPlaceholder(PerlToken placeholder, DefaultInfo? value) {
    var parameter = new PerlParameter(null, placeholder.Text[0], null, null) { Line = placeholder.Line };
    if (value is not null)
      parameter = parameter with { DefaultOperator = "=", Default = value.Value };
    this.AddParameter(this._frames.Peek().Signature!, parameter);
    return placeholder;
  }

  private PerlParameter ReadSignatureToken() {
    var token = this.NextTerm();
    var line = token.Line;
    PerlParameter parameter;
    if (token.Kind == PerlTokenKind.Variable && token.Sigil is '$' or '@' or '%' && IsLexicalName(token.Text)) {
      var lexical = this.Declare(token.Sigil, token.Text, PerlDeclarator.My);
      var variable = new PerlVariable(token.Sigil, token.Text, lexical) { Line = line };
      parameter = new PerlParameter(variable, token.Sigil, null, null) { Line = line };
    } else if (token.Is("$") || token.Is("@") || token.Is("%") || token.Kind == PerlTokenKind.Cast && token.Text is "$" or "@" or "%") {
      parameter = new PerlParameter(null, token.Text[0], null, null) { Line = line };
    } else {
      throw this.Unexpected(token, "a signature parameter");
    }
    this._frames.Peek().Parameter = parameter;
    return parameter;
  }

  private bool signature_default() => this._frames.Peek().Parameter!.Sigil == '$' && this.PeekOperator().Text is "=" or "//=" or "||=";

  private PerlToken AddSignatureParameter(PerlParameter parameter, DefaultInfo? value) {
    if (value is not null)
      parameter = parameter with { DefaultOperator = value.Operator, Default = value.Value };
    this.AddParameter(this._frames.Peek().Signature!, parameter);
    this.Introduce();
    return NoToken;
  }

  private PerlToken ReadSignatureSeparator() {
    if (!this.AcceptOperator(",")) {
      this._frames.Peek().SignatureClosed = true;
      return NoToken;
    }
    while (this.RawNext() == ',')
      this._lexer.Position = this._lexer.SkipSpace(this._lexer.Position) + 1;
    return NoToken;
  }

  private PerlToken CloseSignature(PerlToken open) => open;

  /// <summary>Adds a parameter in the order perl requires: mandatory before optional, the slurpy one last and alone.</summary>
  private void AddParameter(List<PerlParameter> parameters, PerlParameter parameter) {
    if (parameters.Count > 0 && parameters[^1].Sigil != '$')
      throw this.Error(parameter.Sigil == '$' ? "Slurpy parameter not last" : "Multiple slurpy parameters not allowed", parameter.Line);
    if (parameter.Sigil == '$' && parameter.DefaultOperator is null && parameters.Exists(p => p.DefaultOperator is not null))
      throw this.Error("Mandatory parameter follows optional parameter", parameter.Line);
    parameters.Add(parameter);
  }

  // ---------------------------------------------------------------- the block of a sub called with one

  private readonly Stack<(int Line, PerlUnit Saved, PerlUnit Unit)> _anonBlocks = new();

  private PerlToken OpenAnonBlock() {
    var unit = new PerlUnit("", this._unit);
    this._anonBlocks.Push((this.Line, this._unit, unit));
    this._unit = unit;
    this.PushScope();
    return NoToken;
  }

  private PerlExpr CloseAnonBlock(PerlBlock body) {
    var (line, saved, unit) = this._anonBlocks.Pop();
    this.PopScope();
    this._unit = saved;
    var sub = new PerlSub(null, null, [], body, unit) { Line = line };
    this._unit.Pad.Add(unit);
    return new PerlAnonSub(sub) { Line = line };
  }

  // ---------------------------------------------------------------- declarations

  private string _declWord = "";
  private int _declLine;
  private PerlDeclarator _declKind;
  private bool _declOpen;

  /// <summary>What may not follow a declarator: a lexical sub, a declared reference.</summary>
  private PerlToken CheckDeclaration() {
    var token = this.PeekTerm();
    if (token.Kind == PerlTokenKind.Word && token.Text == "sub")
      throw new PerlUnsupportedException($"lexical subs ({this._declWord} sub)", this._declLine);
    if (token.Is("\\"))
      throw new PerlUnsupportedException("declared references", this._declLine);
    return NoToken;
  }

  private PerlToken OpenDeclarationList() {
    this._declOpen = true;
    return NoToken;
  }

  private bool declaration_open() => this._declOpen;

  private PerlVariable ReadDeclarationItem() {
    var item = this.NextTerm();
    if (item.Kind == PerlTokenKind.Word && item.Text == "undef")
      return new PerlVariable('$', "", null) { Line = item.Line };
    return this.DeclareVariable(item, this._declKind);
  }

  private PerlToken ReadDeclarationSeparator() {
    if (!this.AcceptOperator(",") && !this.AcceptOperator("=>"))
      this._declOpen = false;
    return NoToken;
  }

  private PerlVariable ReadDeclaredVariable() => this.DeclareVariable(this.NextTerm(), this._declKind);

  private PerlToken ReadAttributes() {
    this.ParseAttributes([]);
    return NoToken;
  }

  private List<PerlVariable> Declared(IReadOnlyList<DeclItem> items) {
    var variables = new List<PerlVariable>();
    foreach (var item in items)
      if (item.Variable is { } variable)
        variables.Add(variable);
    return variables;
  }

  private PerlVariable DeclareVariable(PerlToken token, PerlDeclarator kind) {
    if (token.Kind == PerlTokenKind.Cast && token.Text == "\\")
      throw new PerlUnsupportedException("declared references", token.Line);
    if (token.Kind != PerlTokenKind.Variable || token.Sigil is not ('$' or '@' or '%'))
      throw this.Unexpected(token, "a variable to declare");
    if (!IsLexicalName(token.Text) && !(kind == PerlDeclarator.Our && token.Text.Length > 0))
      throw this.Error($"Can't use global {token.Sigil}{token.Text} in \"{kind.ToString().ToLowerInvariant()}\"", token.Line);
    var lexical = this.Declare(token.Sigil, token.Text, kind);
    return new PerlVariable(token.Sigil, token.Text, lexical) { Line = token.Line };
  }

}
