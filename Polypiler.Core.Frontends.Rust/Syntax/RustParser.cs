using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Rust.Syntax;

/// <summary>
/// The parser of the subset of Rust the frontend imports, generated from <c>rust.pgram</c> - the grammar
/// of The Rust Reference - into <c>RustParser.g.cs</c>. This is the hand-written half: the lexer as the
/// token source, the tokens the grammar reads by method, the frontend's messages for a missing item,
/// the hooks and predicates of the decisions the grammar makes on what it has read, and the helpers the
/// actions build the nodes of <c>Ast.cs</c> with. A construct of the language outside the subset is
/// read as far as is needed to skip it and becomes a <see cref="Refusal"/> naming it; text that is no
/// Rust at all is a <see cref="RustSyntaxException"/>.
/// </summary>
internal sealed partial class RustParser {

  /// <summary>The rules a parse may nest: deeper than any source, so that one nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 200_000;

  /// <summary>The attributes any item may carry: they change nothing the import observes.</summary>
  private static readonly HashSet<string> _accepted = ["inline", "must_use", "allow", "warn", "deny", "forbid", "expect", "doc", "cold", "track_caller"];

  /// <summary>The attributes only a function may carry; on any other item rustc rejects them (E0518).</summary>
  private static readonly HashSet<string> _functionOnly = ["inline", "cold", "track_caller"];

  /// <summary>The macros the frontend imports.</summary>
  private static readonly HashSet<string> _macros = [
    "assert", "assert_eq", "assert_ne", "debug_assert", "debug_assert_eq", "debug_assert_ne",
    "panic", "unreachable", "unimplemented", "todo", "vec", "format"
  ];

  /// <summary>The identifiers a primary expression starts with that are no path: the keywords of the expressions.</summary>
  private static readonly HashSet<string> _expressionKeywords = ["true", "false", "if", "match", "loop", "while", "for", "return", "break", "continue", "unsafe", "yield", "move", "let"];

  /// <summary>The keywords an item starts with inside a block, besides <c>fn</c>, <c>pub</c> and the qualifiers of a function.</summary>
  private static readonly HashSet<string> _itemKeywords = ["use", "mod", "struct", "enum", "impl", "trait", "union", "extern", "macro_rules", "type"];

  /// <summary>The punctuation an expression may start with, <c>{</c> aside.</summary>
  private static readonly HashSet<string> _expressionStarts = ["(", "-", "!", "*", "&", "&&", "[", "|", "||"];

  private readonly List<Token> _list;
  private readonly Stack<List<Attribute>> _attributes = new();
  private readonly Stack<GenericsParts> _generics = new();
  private readonly Stack<bool> _heads = new();
  private readonly Stack<PathExpr> _paths = new();
  private readonly Stack<bool> _restrictions = new();

  /// <summary>Whether a struct expression is not allowed here: in the head of <c>if</c>, <c>while</c>, <c>match</c> and <c>for</c>.</summary>
  private bool _noStruct;

  private int _angleStart;
  private int _angleDepth;

  private RustParser(List<Token> tokens) : base(new ListSource(tokens)) {
    this._list = tokens;
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Parses a source file on the calling thread.</summary>
  /// <param name="source">The text of the file.</param>
  /// <exception cref="RustSyntaxException">The text is not valid Rust.</exception>
  public static SourceFile Parse(string source) {
    var tokens = Lexer.Tokens(source);
    for (var index = 0; index < tokens.Count; ++index)
      tokens[index].Index = index;

    return new RustParser(tokens).ParseFile();
  }

  /// <summary>The tokens of the lexer, the last one, the end, again after it.</summary>
  private sealed class ListSource(List<Token> tokens) : ITokenSource<Token> {

    private int _next;

    public Token Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private Token? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  private Token Ahead(int offset) => this.TokenAt(this.Mark + offset);

  /// <summary>A keyword: an identifier spelled as it, not written raw.</summary>
  protected override Token? ExpectKeyword(string text) => this.Take(this.Peek().Is(text));

  /// <summary>Punctuation spelled as it.</summary>
  protected override Token? ExpectOperator(string text) => this.Take(this.Peek().Is(text));

  private Token? Identifier() => this.Take(this.Peek().Kind == TokenKind.Identifier);

  private Token? NotEnd() => this.Take(this.Peek().Kind != TokenKind.End);

  private Token? Comparison() => this.Take(this.Peek() is { Kind: TokenKind.Punctuation, Text: "==" or "!=" or "<" or ">" or "<=" or ">=" });

  private Token? Shift() => this.Take(this.Peek() is { Kind: TokenKind.Punctuation, Text: "<<" or ">>" });

  private Token? Additive() => this.Take(this.Peek() is { Kind: TokenKind.Punctuation, Text: "+" or "-" });

  private Token? Multiplicative() => this.Take(this.Peek() is { Kind: TokenKind.Punctuation, Text: "*" or "/" or "%" });

  private Token? Assignment() => this.Take(this.Peek() is { Kind: TokenKind.Punctuation, Text: "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or "<<=" or ">>=" });

  /// <summary>The token at the position, consumed by nothing: what a node's place is taken from.</summary>
  private Token Here() => this.Peek();

  /// <summary>
  /// Closes generic arguments: a <c>&gt;</c>, or the first half of a <c>&gt;&gt;</c>, <c>&gt;=</c> or
  /// <c>&gt;&gt;=</c>, which then becomes the rest of the token, one column on, and is not consumed.
  /// </summary>
  private Token? CloseAngle() {
    var token = this.Peek();
    if (token.Is(">"))
      return this.TokenAt(this.Mark++);

    if (token is not { Kind: TokenKind.Punctuation, Text: ">>" or ">=" or ">>=" }) {
      this.Fail();
      return null;
    }

    token.Text = token.Text[1..];
    token.At = new Span(token.At.Line, token.At.Column + 1);
    return token;
  }

  // ---------------------------------------------------------------------------------------------
  // Errors: the frontend's messages

  private RustSyntaxException Error(string message) => new(message, this.Peek().At);

  /// <summary>A token that must follow.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Error($"expected '{expected}', found {this.Peek()}");

  /// <summary>A construct that must follow, by the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "ItemKind" => this.Error($"expected item, found {this.Peek()}"),
    "Primary" => this.Error($"expected expression, found {this.Peek()}"),
    "LiteralBound" => this.Error($"expected pattern, found {this.Peek()}"),
    "StatementEnd" => this.Error($"expected ';', found {this.Peek()}"),
    "ArmComma" => this.Error($"expected ',' after a match arm, found {this.Peek()}"),
    "CLOSE" => this.Error($"expected '>', found {this.Peek()}"),
    "Tree" => this.Error("unexpected end of file"),
    "UnclosedBrace" => this.Error("this file contains an unclosed delimiter"),
    "AttrClose" => this.Error("unterminated attribute"),
    "AngleFirst" or "AngleToken" => this.Error("unclosed '<'"),
    "NotChained" => this.Error("comparison operators cannot be chained"),
    "FnTypeSkip" => this.Error("expected 'fn'"),
    "ChainTree" => this.Error("expected '{'"),
    "ClosureParam" => this.Error("unterminated closure parameters"),
    "BoundedBound" => this.Error("inclusive range with no end"),
    "LabelTarget" => this.Error($"expected a loop or a block after the label '{this.TokenAt(this.Mark - 2).Text}"),
    "LoopRest" => this.Error($"expected 'loop', found {this.Peek()}"),
    "WhileRest" => this.Error($"expected 'while', found {this.Peek()}"),
    "ForRest" => this.Error($"expected 'for', found {this.Peek()}"),
    // Every other forced construct is an identifier, or a rule that never fails.
    _ => this.Error($"expected identifier, found {this.Peek()}")
  };

  /// <summary>A source nested past <see cref="MaxNesting"/> rules.</summary>
  protected override Exception NestingExceeded() => this.Error($"the source nests deeper than {MaxNesting} levels");

  /// <summary>A delimited group whose closing delimiter the file never has.</summary>
  private Token Closed(Token open, Token? close) => close ?? throw new RustSyntaxException($"unclosed delimiter '{open.Text}'", open.At);

  // ---------------------------------------------------------------------------------------------
  // Hooks and predicates

  private void EnterNostruct() {
    this._restrictions.Push(this._noStruct);
    this._noStruct = true;
  }

  private void LeaveNostruct() => this._noStruct = this._restrictions.Pop();

  private void EnterStructs() {
    this._restrictions.Push(this._noStruct);
    this._noStruct = false;
  }

  private void LeaveStructs() => this._noStruct = this._restrictions.Pop();

  private bool structs_allowed() => !this._noStruct;

  /// <summary>Whether a qualifier of a function is next: <c>fn</c> follows within the qualifiers and an ABI string.</summary>
  private bool function_qualifier() => this.Peek() is { Kind: TokenKind.Identifier, Text: "const" or "unsafe" or "async" or "extern" } && this.FunctionAhead();

  private bool FunctionAhead() {
    for (var offset = 0; offset < 4; ++offset) {
      var token = this.Ahead(offset);
      if (token.Is("fn"))
        return true;

      if (!(token.Kind == TokenKind.String || token.Text is "const" or "unsafe" or "async" or "extern"))
        return false;
    }

    return false;
  }

  private bool after_extern() => this.TokenAt(this.Mark - 1).Text == "extern";

  /// <summary>Whether an item starts at the token inside a block.</summary>
  private bool item_ahead() {
    var token = this.Peek();
    if (token.Is("fn") || token.Is("pub"))
      return true;

    if (token is not { Kind: TokenKind.Identifier, Raw: false } || this.Ahead(1).Is("!") || this.Ahead(1).Is("::"))
      return false;

    return _itemKeywords.Contains(token.Text)
      || (token.Text == "static" && this.Ahead(1).Kind == TokenKind.Identifier)
      || (token.Text is "const" or "unsafe" or "async" && this.FunctionAhead());
  }

  /// <summary>Whether a <c>const</c> item is next in a block: <c>const NAME:</c>.</summary>
  private bool const_statement() => this.Peek().Is("const") && this.Ahead(1).Kind == TokenKind.Identifier && this.Ahead(2).Is(":");

  /// <summary>Whether an expression may start at the token.</summary>
  private bool starts_expression() {
    var token = this.Peek();
    return token.Kind switch {
      TokenKind.Punctuation => _expressionStarts.Contains(token.Text) || (token.Text == "{" && !this._noStruct),
      TokenKind.Identifier => token.Text is not ("as" or "else"),
      TokenKind.End => false,
      _ => true
    };
  }

  /// <summary>Whether a value follows a <c>return</c> or a <c>break</c>.</summary>
  private bool value_follows() => !(this.Peek().Is(";") || this.Peek().Is("}") || this.Peek().Is(",") || this.Peek().Is(")") || this.Peek().Is("]")) && this.starts_expression();

  private bool yield_value() => this.starts_expression() && !this.Peek().Is("}") && !this.Peek().Is(";");

  /// <summary>Whether a path starts at the token: an identifier that is no keyword of an expression, or a raw one.</summary>
  private bool path_start() {
    var token = this.Peek();
    if (token.Kind != TokenKind.Identifier)
      return false;

    if (token.Raw)
      return true;

    return token.Text switch {
      "async" or "gen" => !(this.Ahead(1).Is("{") || this.Ahead(1).Is("move")),
      "try" => !this.Ahead(1).Is("{"),
      _ => !_expressionKeywords.Contains(token.Text)
    };
  }

  private bool after_await() => this.TokenAt(this.Mark - 1).Text == "await";

  private bool known_macro() {
    var path = this._paths.Peek();
    return _macros.Contains(path.Segments[^1]) && (path.Segments.Count == 1 || path.Segments is ["std" or "core", _]);
  }

  private bool vec_macro() => this._paths.Peek().Segments[^1] == "vec";

  /// <summary>Whether a binding pattern is next: <c>ref</c>, <c>mut</c> or a name that no path, tuple struct or struct pattern goes on from.</summary>
  private bool binding_ahead() {
    var token = this.Peek();
    return (token.Is("ref") || token.Is("mut") || (token.Kind == TokenKind.Identifier && token.Text is not ("true" or "false")))
      && !this.Ahead(1).Is("::") && !this.Ahead(1).Is("(") && !this.Ahead(1).Is("{");
  }

  private bool path_pattern_ahead()
    => this.Peek() is { Kind: TokenKind.Identifier, Text: not ("true" or "false") } && (this.Ahead(1).Is("(") || this.Ahead(1).Is("{") || this.Ahead(1).Is("::"));

  /// <summary>Whether a range pattern has an upper bound here.</summary>
  private bool range_bounded() {
    var token = this.Peek();
    return token.Kind is TokenKind.Integer or TokenKind.Float or TokenKind.Character || token.Is("-")
      || (token.Kind == TokenKind.Identifier && token.Text is not ("if" or "true" or "false"));
  }

  private bool path_bound() => this.Peek() is { Kind: TokenKind.Identifier, Text: not ("true" or "false") };

  private bool text_loop() => this.Peek().Text == "loop";

  private bool text_while() => this.Peek().Text == "while";

  private bool text_for() => this.Peek().Text == "for";

  private bool text_brace() => this.Peek().Text == "{";

  /// <summary>Whether the type parameter a where clause starts with is one of the item's.</summary>
  private bool where_parameter() {
    var name = this.Peek().Text;
    return this.Peek().Kind == TokenKind.Identifier && this.Ahead(1).Is(":") && this._generics.Peek().Parameters.Any(parameter => parameter.Name == name);
  }

  private bool head_refused() => this._heads.Peek();

  /// <summary>Whether the skipped angles hold lifetimes only, which the subset refuses as before generics.</summary>
  private bool lifetimes_only() {
    var inside = this._list.Skip(this._angleStart + 1).Take(this.Mark - this._angleStart - 2).ToList();
    return inside.Count > 0 && inside.All(token => token.Kind == TokenKind.Lifetime || token.Is(",") || token.Is(":") || token.Is("+"));
  }

  private bool angles_open() => this._angleDepth > 0;

  private static int AngleDepth(Token token) => token.Kind != TokenKind.Punctuation ? 0 : token.Text switch { "<" => 1, ">" => -1, ">>" => -2, _ => 0 };

  private Token AngleFirst(Token token) {
    this._angleStart = token.Index;
    this._angleDepth = AngleDepth(token);
    return token;
  }

  private Token Angle(Token token) {
    this._angleDepth += AngleDepth(token);
    return token;
  }

  /// <summary>Whether the parenthesised form of a closure trait follows a path type: after a segment without generic arguments.</summary>
  private bool type_parens() => this.Peek().Is("(") && !this.TokenAt(this.Mark - 1).Is(">");

  // ---------------------------------------------------------------------------------------------
  // Attributes

  private List<Attribute> PushAttributes(List<Attribute> attributes) {
    this._attributes.Push(attributes);
    return attributes;
  }

  /// <summary>An attribute: the identifier after its <c>[</c> and the text of its arguments in its first parentheses, split at their commas.</summary>
  private Attribute AttributeOf(Token start, Token close) {
    var name = start.Kind == TokenKind.Identifier ? start.Text : "?";
    var arguments = new List<string>();
    var current = new StringBuilder();
    var inner = 0;
    for (var index = start.Index; index < close.Index; ++index) {
      var token = this._list[index];
      if (token.Is("(")) {
        if (++inner == 1)
          continue;
      } else if (token.Is(")")) {
        if (--inner == 0)
          continue;
      }

      if (inner == 1 && token.Is(",")) {
        arguments.Add(current.ToString());
        current.Clear();
        continue;
      }

      if (inner >= 1)
        current.Append(token.Kind == TokenKind.String ? "\"" + token.Text + "\"" : token.Text);
    }

    if (current.Length > 0)
      arguments.Add(current.ToString());

    return new Attribute(name, arguments, start.At);
  }

  /// <summary>Whether an attribute is one an item of every kind may carry.</summary>
  private static bool IsNeutral(Attribute attribute) => _accepted.Contains(attribute.Name) && !_functionOnly.Contains(attribute.Name);

  /// <summary>The refusal of the first attribute an item does not accept, or <see langword="null"/>.</summary>
  private static Refusal? Refused(IEnumerable<Attribute> attributes, Func<Attribute, bool> accepts) {
    var refused = attributes.FirstOrDefault(attribute => !IsNeutral(attribute) && !accepts(attribute));
    if (refused is null)
      return null;

    var code = refused.Name is "derive" or "repr" ? RustFrontend.UnsupportedDerive : RustFrontend.UnsupportedAttribute;
    var construct = refused.Name is "derive" or "repr" or "cfg" ? $"{refused.Name}({string.Join(", ", refused.Arguments)})" : refused.Name;
    return new Refusal(code, construct, refused.At);
  }

  private static bool IsTestConfiguration(Attribute attribute) => attribute is { Name: "cfg", Arguments: ["test"] };

  /// <summary>The items of a file or a module: the refusals of its inner attributes, then its items.</summary>
  private List<Item> Items(List<Attribute> inner, List<Item> items) {
    var all = new List<Item>();
    foreach (var attribute in inner) {
      if (!_accepted.Contains(attribute.Name))
        all.Add(new RefusedItem(new Refusal(RustFrontend.UnsupportedAttribute, attribute.Name, attribute.At)));
    }

    all.AddRange(items);
    return all;
  }

  // ---------------------------------------------------------------------------------------------
  // Items

  private Item ItemOf(Token start, List<Attribute> attributes, Visibility? visibility, ItemRest rest) {
    this._attributes.Pop();
    return rest.Kind.Build(new ItemContext(start.At, visibility?.IsPublic == true, visibility is not null, attributes, rest.Qualifiers));
  }

  private static ItemBuilder Refuse(string code, string construct) => new(context => new RefusedItem(new Refusal(code, construct, context.At)));

  private ItemBuilder FunctionItemOf(FunctionParts parts) => new(context => {
    var refused = Refused(context.Attributes, attribute => attribute.Name == "test" || IsTestConfiguration(attribute) || _functionOnly.Contains(attribute.Name));
    var function = Function(context.At, context.Qualifiers, parts, false);
    if (function is not Syntax.FunctionItem item)
      return function;

    if (refused is not null)
      return new RefusedItem(refused);

    return new FunctionItem(item.At, item.Name, item.Parameters, item.ReturnType, item.Body) {
      IsPublic = context.IsPublic, IsVisible = context.IsVisible, Receiver = item.Receiver, MutableReceiver = item.MutableReceiver,
      ReceiverAt = item.ReceiverAt, IsTest = context.Attributes.Any(attribute => attribute.Name == "test"), Generics = item.Generics
    };
  });

  private FunctionParts Function(Token name, GenericsParts generics, FnParams parameters, TypeRef? returns, WhereParts where, FnBody body) {
    this._generics.Pop();
    return new(name, generics, parameters, returns, where, body.Body);
  }

  /// <summary>A function from its parts: the first construct it has outside the subset refuses it.</summary>
  private static Item Function(Span at, IReadOnlyList<Token> qualifiers, FunctionParts parts, bool inTrait) {
    var name = parts.Name.Text;
    Refusal? refused = null;
    if (qualifiers.Any(qualifier => qualifier.Text == "async"))
      refused = new Refusal(RustFrontend.Coroutine, "async fn", at);
    else if (qualifiers.FirstOrDefault(qualifier => qualifier.Text is "unsafe" or "extern") is { } qualifier)
      refused = new Refusal(RustFrontend.UnsupportedFunction, $"{qualifier.Text} fn", at);

    refused ??= parts.Generics.Refusal?.Invoke($"fn {name}");
    var receiver = parts.Parameters.Receiver;
    refused ??= receiver?.Lifetime;
    if (receiver?.Type is not null)
      refused ??= new Refusal(RustFrontend.UnsupportedFunction, "typed self", parts.Parameters.ReceiverAt);

    var parameters = new List<Parameter>();
    foreach (var parameter in parts.Parameters.Parameters) {
      if (parameter.Parameter is { } kept)
        parameters.Add(kept);
      else
        refused ??= new Refusal(RustFrontend.UnsupportedFunction, "variadic fn", parameter.Variadic!.Value);
    }

    refused ??= parts.Where.Refusal;
    var generics = parts.Where.Join(parts.Generics.Parameters);
    var kind = receiver?.Kind ?? ReceiverKind.None;
    var mutable = receiver?.Mutable == true;
    if (parts.Body is not { } body) {
      if (!inTrait)
        return new RefusedItem(refused ?? new Refusal(RustFrontend.UnsupportedFunction, "fn without a body", at));

      return refused is null
        ? new FunctionItem(at, name, parameters, parts.Returns, new Block(at, [], null)) { Receiver = kind, MutableReceiver = mutable, ReceiverAt = parts.Parameters.ReceiverAt, Generics = generics, IsRequired = true }
        : new RefusedItem(refused);
    }

    return refused is null
      ? new FunctionItem(at, name, parameters, parts.Returns, body) { Receiver = kind, MutableReceiver = mutable, ReceiverAt = parts.Parameters.ReceiverAt, Generics = generics }
      : new RefusedItem(refused);
  }

  private GenericsParts PushGenerics(GenericsParts? generics) {
    generics ??= GenericsParts.None;
    this._generics.Push(generics);
    return generics;
  }

  private ItemBuilder ConstantItem(ConstParts parts, bool isStatic) => new(context => {
    if (Refused(context.Attributes, _ => false) is { } refused)
      return new RefusedItem(refused);

    return new ConstItem(context.At, parts.Name.Text, parts.Type, parts.Value) { IsStatic = isStatic, IsPublic = context.IsPublic, IsVisible = context.IsVisible };
  });

  private ItemBuilder Struct(Token name, GenericsParts generics, WhereParts where, StructBody body) {
    this._generics.Pop();
    return new(context => {
      var refused = Refused(context.Attributes, attribute => attribute.Name is "derive" or "repr") ?? generics.Refusal?.Invoke($"struct {name.Text}") ?? where.Refusal ?? body.Where?.Refusal;
      if (refused is not null)
        return new RefusedItem(refused);

      var fields = body.Fields.Select((field, index) => new FieldDeclaration(field.Name?.Text ?? index.ToString(CultureInfo.InvariantCulture), field.Type, field.Visibility is not null, field.Start.At)).ToList();
      var joined = body.Where is { } second ? second.Join(where.Join(generics.Parameters)) : where.Join(generics.Parameters);
      return new StructItem(context.At, name.Text, body.Form, fields, context.Attributes) { IsPublic = context.IsPublic, IsVisible = context.IsVisible, Generics = joined };
    });
  }

  private static ItemBuilder Enum(Token name, Token? generics, List<VariantPart> variants) => new(context => {
    var refused = Refused(context.Attributes, attribute => attribute.Name is "derive" or "repr");
    if (generics is not null)
      refused ??= new Refusal(RustFrontend.UnsupportedGeneric, $"enum {name.Text}<...>", generics.At);

    foreach (var variant in variants) {
      refused ??= Refused(variant.Attributes, attribute => attribute.Name == "default");
      if (variant.Data is not null)
        refused ??= new Refusal(RustFrontend.DataEnum, name.Text, context.At);
    }

    if (refused is not null)
      return new RefusedItem(refused);

    var declarations = variants.Select(variant => new VariantDeclaration(variant.Name.Text, variant.Discriminant, variant.Attributes.Any(attribute => attribute.Name == "default"), variant.Start.At)).ToList();
    return new EnumItem(context.At, name.Text, declarations, context.Attributes) { IsPublic = context.IsPublic, IsVisible = context.IsVisible };
  });

  private TraitHead PushHead(TraitHead head) {
    var attributes = this._attributes.Peek();
    this._heads.Push(Refused(attributes, _ => false) is not null || head.Generics.Refusal is not null || head.Supertraits?.Refusal is not null || head.Where is not null);
    return head;
  }

  private ImplHead PushHead(ImplHead head) {
    var attributes = this._attributes.Peek();
    this._heads.Push(Refused(attributes, _ => false) is not null || head.Generics.Refusal is not null || head.Negative is not null || head.IsDrop || head.Where.Refusal is not null);
    return head;
  }

  private ItemBuilder Trait(Token name, TraitHead head, List<Item> items) {
    this._heads.Pop();
    this._generics.Pop();
    return new(context => {
      var refused = Refused(context.Attributes, _ => false) ?? head.Generics.Refusal?.Invoke($"trait {name.Text}") ?? head.Supertraits?.Refusal;
      if (head.Where is not null)
        refused ??= new Refusal(RustFrontend.UnsupportedGeneric, "where clause of a trait", head.Where.At);

      if (refused is not null)
        return new RefusedItem(refused);

      return new TraitItem(context.At, name.Text, items) { Supertraits = head.Supertraits?.Bounds ?? [], Generics = head.Generics.Parameters, IsPublic = context.IsPublic, IsVisible = context.IsVisible };
    });
  }

  private Item TraitMember(Token start, List<Attribute> attributes, object member) {
    this._attributes.Pop();
    return member switch {
      AssocParts type => AssociatedType(start.At, type),
      FunctionParts function => Refused(attributes, attribute => _functionOnly.Contains(attribute.Name)) is { } refused ? new RefusedItem(refused) : Function(start.At, [], function, true),
      _ => new RefusedItem(new Refusal(RustFrontend.UnsupportedTrait, "trait item other than a method or an associated type", start.At))
    };
  }

  private static Item AssociatedType(Span at, AssocParts parts) => parts.IsSkipped
    ? new RefusedItem(new Refusal(RustFrontend.UnsupportedTrait, $"associated type {parts.Name!.Text} with generics or bounds", at))
    : new AssociatedTypeItem(at, parts.Name!.Text, parts.Type);

  private ItemBuilder Impl(ImplHead head, List<Item> items) {
    this._heads.Pop();
    this._generics.Pop();
    return new(context => {
      var refused = Refused(context.Attributes, _ => false) ?? head.Generics.Refusal?.Invoke("impl");
      if (head.Negative is not null)
        refused ??= new Refusal(RustFrontend.UnsupportedTrait, "negative impl", context.At);

      if (head.IsDrop)
        refused ??= new Refusal(RustFrontend.Destructor, head.Target!.Text, context.At);

      refused ??= head.Where.Refusal;
      if (refused is not null)
        return new RefusedItem(refused);

      var type = head.Target ?? head.Type;
      return new ImplItem(context.At, type, items) { Trait = head.Target is null ? null : head.Type, Generics = head.Where.Join(head.Generics.Parameters) };
    });
  }

  private Item ImplMember(Token start, List<Attribute> attributes, Visibility? visibility, object member) {
    this._attributes.Pop();
    if (member is AssocParts type)
      return AssociatedType(start.At, type);

    var rest = (ItemRest)member;
    var item = rest.Kind.Build(new ItemContext(start.At, visibility?.IsPublic == true, visibility is not null, attributes, rest.Qualifiers));
    return item is Syntax.FunctionItem or ConstItem or RefusedItem ? item : new RefusedItem(new Refusal(RustFrontend.Unsupported, "item in an impl block", start.At));
  }

  private static ItemBuilder Module(Token name, ModuleBody body) => new(context => {
    var refused = Refused(context.Attributes, IsTestConfiguration);
    if (refused is not null)
      return new RefusedItem(refused);

    return new ModuleItem(context.At, name.Text, body.Items) { IsPublic = context.IsPublic, IsVisible = context.IsVisible, TestOnly = context.Attributes.Any(IsTestConfiguration) };
  });

  private static ItemBuilder Use(UseNode tree) => new(context => {
    var paths = new List<UsePath>();
    Flatten(tree, [], paths);
    var refused = Refused(context.Attributes, _ => false);
    return refused is not null ? new RefusedItem(refused) : new UseItem(context.At, paths) { IsPublic = context.IsPublic, IsVisible = context.IsVisible };
  });

  private static void Flatten(UseNode tree, List<string> prefix, List<UsePath> paths) {
    if (tree.Group is { } group) {
      foreach (var inner in group)
        Flatten(inner, [.. prefix], paths);

      return;
    }

    if (tree.Segments is not { } names) {
      paths.Add(new UsePath(prefix, null, true, tree.Start.At));
      return;
    }

    var segments = new List<string>(prefix);
    segments.AddRange(names.Select(name => name.Text));
    if (tree.End!.Nested is { } nested)
      Flatten(nested, segments, paths);
    else
      paths.Add(new UsePath(segments, tree.End.Alias?.Text, false, tree.Start.At));
  }

  // ---------------------------------------------------------------------------------------------
  // Statements

  private Element AttributeStatement(List<Attribute> attributes) {
    var attribute = attributes[0];
    if (_accepted.Contains(attribute.Name))
      return Element.Empty;

    return new Element(new RefusedStatement(new Refusal(RustFrontend.UnsupportedAttribute, attribute.Name == "cfg" ? $"cfg({string.Join(", ", attribute.Arguments)})" : attribute.Name, attribute.At)), null);
  }

  private static Element ItemStatement(Token start, Item item) => new(item switch {
    Syntax.FunctionItem function => new FunctionStatement(function),
    ConstItem constant => new ConstStatement(constant),
    RefusedItem refused => new RefusedStatement(refused.Refusal),
    _ => new RefusedStatement(new Refusal(RustFrontend.UnsupportedFunction, "nested item", start.At))
  }, null);

  // ---------------------------------------------------------------------------------------------
  // Expressions

  private static Expr Fold(Expr left, List<Operation>? operations) {
    if (operations is null)
      return left;

    foreach (var operation in operations)
      left = new BinaryExpr(operation.Op.At, operation.Op.Text, left, operation.Right);

    return left;
  }

  private static Expr CastAll(Expr operand, List<CastPart>? casts) {
    if (casts is null)
      return operand;

    foreach (var cast in casts)
      operand = new CastExpr(cast.Keyword.At, operand, cast.Type);

    return operand;
  }

  private static Expr Reference(Token token, bool mutable, Expr operand) {
    var reference = new ReferenceExpr(token.At, mutable, operand);
    return token.Text == "&&" ? new ReferenceExpr(token.At, false, reference) : reference;
  }

  internal static Expr Postfix(Expr expression, List<PostfixOp>? operations) {
    if (operations is null)
      return expression;

    foreach (var operation in operations) {
      var token = operation.Token!;
      expression = operation.Kind switch {
        PostfixKind.Field => new FieldExpr(token.At, expression, token.Text),
        PostfixKind.Await => new RefusedExpr(new Refusal(RustFrontend.Coroutine, ".await", token.At)),
        PostfixKind.Method => new MethodCallExpr(token.At, expression, token.Text, operation.Arguments!) { Generics = (IReadOnlyList<TypeRef>?)operation.Generics ?? [] },
        PostfixKind.Call => new CallExpr(token.At, expression, operation.Arguments!),
        PostfixKind.Index => new IndexExpr(token.At, expression, operation.Index!),
        _ => new TryExpr(token.At, expression)
      };
    }

    return expression;
  }

  private static Expr StringOf(Token token)
    => token.Byte ? new ByteStringLiteral(token.At, [.. token.Text.Select(unit => (byte)unit)]) : new StringLiteral(token.At, token.Text);

  private PathExpr PushPath(Token start, Token? global, Token first, List<PathSegment>? segments) {
    var names = new List<string>();
    // `::name` names an external crate (2018 edition and later); `::std` is `std`.
    if (global is not null && first.Text is not ("std" or "core" or "alloc"))
      names.Add("");

    names.Add(first.Text);
    var generics = new Dictionary<int, IReadOnlyList<TypeRef>>();
    foreach (var segment in segments ?? []) {
      if (segment.Generics is { } arguments)
        generics[names.Count - 1] = arguments;
      else
        names.Add(segment.Name!.Text);
    }

    var path = new PathExpr(start.At, names) { Generics = generics };
    this._paths.Push(path);
    return path;
  }

  /// <summary>A path, a macro call or a struct expression, as what follows the path says.</summary>
  private Expr PathExpression(PathExpr path, object tail) {
    this._paths.Pop();
    return tail switch {
      MacroArguments { IsRefused: true } => new RefusedExpr(new Refusal(RustFrontend.UnsupportedMacro, path.Text + "!", path.At)),
      MacroArguments macro => new MacroExpr(path.At, path.Segments[^1], macro.Items, macro.Repeat),
      StructLiteral literal => new StructExpr(path.At, path, literal.Fields.Select(field => (field.Name, field.Value, field.At)).ToList(), literal.Base),
      _ => path
    };
  }

  /// <summary>
  /// A qualified path: <c>&lt;T&gt;::f</c> of a path type <c>T</c> is the path <c>T::f</c>, its generic
  /// arguments those of <c>T</c>'s last segment, and is checked as that path. <c>&lt;T as Tr&gt;::f</c>
  /// names an item of a trait implementation and is refused (<c>PLY1540</c>); so is the path of a type
  /// that is no path, <c>&lt;[u8]&gt;::len</c> (<c>PLY1502</c>).
  /// </summary>
  private static Expr QualifiedPath(Token open, TypeRef type, TypeRef? trait, List<PathSegment> pieces) {
    var segments = type.Shape == TypeShape.Path ? type.Name.Split("::").ToList() : [];
    var generics = new Dictionary<int, IReadOnlyList<TypeRef>>();
    if (type.Arguments.Count > 0)
      generics[segments.Count - 1] = type.Arguments;

    var rest = new List<string>();
    foreach (var piece in pieces) {
      if (piece.Generics is { } arguments)
        generics[segments.Count + rest.Count - 1] = arguments;
      else
        rest.Add(piece.Name!.Text);
    }

    var text = $"<{type.Text}{(trait is null ? "" : " as " + trait.Text)}>::{string.Join("::", rest)}";
    if (trait is not null)
      return new RefusedExpr(new Refusal(RustFrontend.UnsupportedTrait, $"qualified path {text}", open.At));

    if (type.Shape != TypeShape.Path)
      return new RefusedExpr(new Refusal(RustFrontend.Unsupported, $"qualified path {text}", open.At));

    return new PathExpr(open.At, [.. segments, .. rest]) { Generics = generics };
  }

  private static Expr Labelled(Token label, object target) => target switch {
    LoopParts loop => new LoopExpr(label.At, label.Text, loop.Body),
    WhileParts loop => loop.Of(label.Text, label.At),
    ForParts loop => new ForExpr(label.At, label.Text, loop.Pattern, loop.Iterable, loop.Body),
    _ => new BlockExpr(label.At, (Block)target, label.Text)
  };

  // ---------------------------------------------------------------------------------------------
  // Patterns

  private Pattern TupleOf(Token open, List<Pattern> elements, Token close)
    => elements.Count == 1 && !this._list[close.Index - 1].Is(",") ? elements[0] : new TuplePattern(open.At, elements);

  private static Pattern ReferencePatternOf(Token token, bool mutable, Pattern inner) {
    var reference = new ReferencePattern(token.At, inner, mutable);
    return token.Text == "&&" ? new ReferencePattern(token.At, reference, false) : reference;
  }

  private static Pattern Binding(Token name, object tail) => tail switch {
    Pattern => new RefusedPattern(new Refusal(RustFrontend.UnsupportedPattern, $"{name.Text} @ ...", name.At)),
    RangeBounds range => new RangePattern(name.At, new PathExpr(name.At, [name.Text]), range.High, range.Inclusive),
    _ => new IdentifierPattern(name.At, name.Text, false)
  };

  private static Pattern PathPattern(PathExpr path, object tail) => tail switch {
    List<Pattern> elements => new TupleStructPattern(path.At, path, elements),
    StructPatternParts structure => new StructPattern(path.At, path, structure.Fields.Select(field => (field.Name, field.Pattern)).ToList(), structure.Rest),
    RangeBounds range => new RangePattern(path.At, path, range.High, range.Inclusive),
    _ => new LiteralPattern(path.At, path)
  };

  // ---------------------------------------------------------------------------------------------
  // Types

  /// <summary>A type with its text: the tokens it was read from, a '>' it closed with as half of a '>>' added back.</summary>
  private TypeRef Recorded(Token start, TypeRef type) {
    var builder = new StringBuilder();
    for (var index = start.Index; index < this.Mark; ++index) {
      var token = this._list[index];
      builder.Append(token.Kind switch {
        TokenKind.Lifetime => "'" + token.Text + " ",
        TokenKind.Identifier when token.Text is "mut" or "const" or "dyn" or "impl" or "unsafe" or "extern" => token.Text + " ",
        TokenKind.Punctuation when token.Text is "," or ";" => token.Text + " ",
        TokenKind.Punctuation when token.Text == "->" => " -> ",
        TokenKind.Punctuation when token.Text == "=" => " = ",
        TokenKind.String => "\"" + token.Text + "\" ",
        _ => token.Text
      });
    }

    var text = builder.ToString().TrimEnd();
    var open = text.Count(character => character == '<') - text.Count(character => character == '>') + (text.Length - text.Replace("->", "", StringComparison.Ordinal).Length) / 2;
    return type with { Text = open > 0 ? text + new string('>', open) : text };
  }

  private TypeRef TupleType(Token open, List<TypeRef> elements, Token close)
    => elements.Count == 1 && !this._list[close.Index - 1].Is(",") ? elements[0]
      : new TypeRef("(" + string.Join(", ", elements.Select(element => element.Text)) + ")", open.At) { Shape = TypeShape.Tuple, Arguments = elements };

  private static TypeRef ArrayType(Token open, TypeRef element, object tail) => tail is Expr length
    ? new TypeRef($"[{element.Text}; _]", open.At) { Shape = TypeShape.Array, Element = element, Length = length }
    : new TypeRef($"[{element.Text}]", open.At) { Shape = TypeShape.Slice, Element = element };

  private static TypeRef ReferenceType(Token token, Token? lifetime, bool mutable, TypeRef target) {
    var reference = new TypeRef("&" + (mutable ? "mut " : "") + target.Text, token.At) { Shape = TypeShape.Reference, Element = target, Mutable = mutable, Lifetime = lifetime?.Text };
    return token.Text == "&&" ? new TypeRef("&" + reference.Name, token.At) { Shape = TypeShape.Reference, Element = reference with { Text = reference.Name } } : reference;
  }

  private static TypeRef PointerType(Token token, bool mutable, TypeRef target)
    => new((mutable ? "*mut " : "*const ") + target.Text, token.At) { Shape = TypeShape.Pointer, Element = target, Mutable = mutable };

  private static TypeRef FunctionType(Token start, List<TypeRef> parameters, TypeRef? result) {
    var plain = start.Is("fn");
    return new TypeRef(plain ? "fn(...)" : "unsafe fn(...)", start.At) { Shape = plain ? TypeShape.Function : TypeShape.Pointer, Arguments = parameters, Element = result };
  }

  private static TypeRef TraitType(Token keyword, TypeRef first, List<object> more) {
    var traits = new List<TypeRef> { first };
    var bounds = new List<string> { first.Text };
    foreach (var bound in more) {
      if (bound is TypeRef trait) {
        traits.Add(trait);
        bounds.Add(trait.Text);
      } else {
        bounds.Add("'" + ((Token)bound).Text);
      }
    }

    return new TypeRef(keyword.Text + " " + string.Join(" + ", bounds), keyword.At) { Shape = TypeShape.Trait, Arguments = traits };
  }

  private static TypeRef PathType(Token start, bool global, Token first, List<TypeRef>? arguments, List<TypeSegment>? segments, Token? parens) {
    var names = new List<string>();
    if (global && first.Text is not ("std" or "core" or "alloc"))
      names.Add("");

    names.Add(first.Text);
    var all = new List<TypeRef>(arguments ?? []);
    foreach (var segment in segments ?? []) {
      names.Add(segment.Name.Text);
      all.AddRange(segment.Arguments ?? []);
    }

    if (parens is not null)
      return new TypeRef(string.Join("::", names) + "(...)", start.At) { Shape = TypeShape.Trait };

    return new TypeRef(string.Join("::", names), start.At) { Arguments = all };
  }

}

// ---------------------------------------------------------------------------------------------------
// The parts the actions build nodes from

/// <summary><c>pub</c>, or <c>pub(crate)</c> and its kin, which make an item visible but not public.</summary>
internal sealed record Visibility(bool IsPublic) {

  public static Visibility Public { get; } = new(true);

  public static Visibility Restricted { get; } = new(false);

}

/// <summary>What an item is given from before its keyword: where it starts, its visibility, its attributes and the qualifiers of a function.</summary>
internal sealed record ItemContext(Span At, bool IsPublic, bool IsVisible, List<Attribute> Attributes, List<Token> Qualifiers);

/// <summary>An item read up to its end, made once its context is known.</summary>
internal sealed record ItemBuilder(Func<ItemContext, Item> Build);

/// <summary>An item after its visibility: the qualifiers of a function and the item.</summary>
internal sealed record ItemRest(List<Token> Qualifiers, ItemBuilder Kind);

/// <summary>The name, type and value of a <c>const</c> or a <c>static</c>.</summary>
internal sealed record ConstParts(Token Name, TypeRef Type, Expr Value);

/// <summary>A generic parameter, or the refusal of one, which names the item it belongs to.</summary>
internal sealed record GenericParam(GenericParameter? Parameter, Func<string, Refusal>? Refusal) {

  public static GenericParam Lifetime(Token lifetime, BoundsParts? bounds, Token? @default)
    => new(null, owner => new Refusal(RustFrontend.UnsupportedLifetime, $"lifetime parameters of {owner}", lifetime.At));

  public static GenericParam Const(Token keyword, Token? @default)
    => new(null, owner => new Refusal(RustFrontend.UnsupportedGeneric, $"const generic parameter of {owner}", keyword.At));

  public static GenericParam Type(Token name, BoundsParts? bounds, Token? @default) {
    Func<string, Refusal>? refused = null;
    if (bounds?.Refusal is { } bound)
      refused = _ => bound;
    else if (@default is not null)
      refused = owner => new Refusal(RustFrontend.UnsupportedGeneric, $"default type parameter of {owner}", @default.At);

    return new(new GenericParameter(name.Text, name.At) { Bounds = bounds?.Bounds ?? [] }, refused);
  }

}

/// <summary>The generic parameters of an item and the refusal of the first one outside the subset.</summary>
internal sealed record GenericsParts(List<GenericParameter> Parameters, Func<string, Refusal>? Refusal) {

  public static GenericsParts None { get; } = new([], null);

  public static GenericsParts LifetimesOnly(Span at)
    => new([], owner => new Refusal(RustFrontend.UnsupportedLifetime, owner == "impl" ? "impl<'a>" : $"lifetime parameters of {owner}", at));

  public static GenericsParts Of(List<GenericParam> parameters)
    => new([.. parameters.Where(parameter => parameter.Parameter is not null).Select(parameter => parameter.Parameter!)], parameters.FirstOrDefault(parameter => parameter.Refusal is not null)?.Refusal);

}

/// <summary>A bound: a trait, or the refusal of what the subset does not bound by, or nothing (<c>?Sized</c>).</summary>
internal sealed record Bound(TypeRef? Type, Refusal? Refusal) {

  public static Bound None { get; } = new(null, null);

  public static Bound Refused(Refusal refusal) => new(null, refusal);

}

/// <summary>The traits of bounds and the refusal of the first bound outside the subset.</summary>
internal sealed record BoundsParts(List<TypeRef> Bounds, Refusal? Refusal) {

  public static BoundsParts Of(List<Bound> bounds)
    => new([.. bounds.Where(bound => bound.Type is not null).Select(bound => bound.Type!)], bounds.FirstOrDefault(bound => bound.Refusal is not null)?.Refusal);

}

/// <summary>A predicate of a where clause: the bounds of a type parameter, or a predicate the subset refuses, where it starts.</summary>
internal sealed record WherePart(Token? Name, BoundsParts? Bounds, Token? Refused);

/// <summary>A where clause.</summary>
internal sealed record WhereParts(List<WherePart> Parts) {

  public static WhereParts None { get; } = new([]);

  /// <summary>The refusal of the first predicate outside the subset, a bound's included.</summary>
  public Refusal? Refusal {
    get {
      foreach (var part in this.Parts) {
        if (part.Refused is { } at)
          return new Refusal(RustFrontend.UnsupportedGeneric, "where clause on a type that is no type parameter", at.At);

        if (part.Bounds!.Refusal is { } bound)
          return bound;
      }

      return null;
    }
  }

  /// <summary>The generic parameters with the bounds of the clause joined to theirs.</summary>
  public List<GenericParameter> Join(List<GenericParameter> generics) {
    var joined = generics.ToList();
    foreach (var part in this.Parts) {
      if (part.Name is not { } name)
        continue;

      var index = joined.FindIndex(parameter => parameter.Name == name.Text);
      joined[index] = joined[index] with { Bounds = [.. joined[index].Bounds, .. part.Bounds!.Bounds] };
    }

    return joined;
  }

}

/// <summary>The receiver of a method: its kind, whether a receiver by value is <c>mut</c>, the refusal of a lifetime and its type, where given.</summary>
internal sealed record Receiver(ReceiverKind Kind, bool Mutable, Refusal? Lifetime, TypeRef? Type) {

  public static Receiver Borrowed(Token? lifetime, Token? mutable, TypeRef? type)
    => new(mutable is null ? ReceiverKind.Shared : ReceiverKind.Exclusive, false, lifetime is null ? null : new Refusal(RustFrontend.UnsupportedLifetime, "lifetime of self", lifetime.At), type);

}

/// <summary>A parameter, or where a variadic one starts.</summary>
internal sealed record ParamPart(Parameter? Parameter, Span? Variadic) {

  public static ParamPart Of(Token start, Pattern pattern, object type)
    => type is TypeRef kept ? new(new Parameter(pattern, kept, start.At), null) : new(null, start.At);

}

/// <summary>The parameters of a function: where they start, the receiver and the others.</summary>
internal sealed record FnParams(Span ReceiverAt, Receiver? Receiver, List<ParamPart> Parameters);

/// <summary>The body of a function, or none.</summary>
internal sealed record FnBody(Block? Body) {

  public static FnBody None { get; } = new((Block?)null);

}

/// <summary>A function after its qualifiers.</summary>
internal sealed record FunctionParts(Token Name, GenericsParts Generics, FnParams Parameters, TypeRef? Returns, WhereParts Where, Block? Body);

/// <summary>An associated type after its name: skipped, or its type where it has one.</summary>
internal sealed record AssocParts(Token? Name, bool IsSkipped, TypeRef? Type) {

  public static AssocParts Skipped { get; } = new(null, true, null);

}

/// <summary>The head of a trait: its generic parameters, supertraits and where clause.</summary>
internal sealed record TraitHead(GenericsParts Generics, BoundsParts? Supertraits, Token? Where);

/// <summary>The head of an impl: its generic parameters, <c>!</c>, the type, the type after <c>for</c> and the where clause.</summary>
internal sealed record ImplHead(GenericsParts Generics, Token? Negative, TypeRef Type, TypeRef? Target, WhereParts Where) {

  /// <summary>Whether the impl implements <c>Drop</c>.</summary>
  public bool IsDrop => this.Target is not null && this.Type.Name.Split("::")[^1] == "Drop";

}

/// <summary>The body of a struct: its form, its fields and, of a tuple struct, the where clause after it.</summary>
internal sealed record StructBody(StructForm Form, List<FieldPart> Fields, WhereParts? Where) {

  public static StructBody Unit { get; } = new(StructForm.Unit, [], null);

}

/// <summary>A field of a struct: where it starts, its name where it has one, its visibility and its type.</summary>
internal sealed record FieldPart(Token Start, Token? Name, Visibility? Visibility, TypeRef Type);

/// <summary>A variant of an enum: where it starts, its attributes, its name, the start of its data and its discriminant.</summary>
internal sealed record VariantPart(Token Start, List<Attribute> Attributes, Token Name, Token? Data, Expr? Discriminant);

/// <summary>The items of a module, or none for a module in a file of its own.</summary>
internal sealed record ModuleBody(List<Item>? Items) {

  public static ModuleBody File { get; } = new((List<Item>?)null);

}

/// <summary>A use tree: a glob, a group of trees, or a path that ends in a tree or an alias.</summary>
internal sealed record UseNode(Token Start, List<UseNode>? Group, List<Token>? Segments, UseEnd? End);

/// <summary>What ends the path of a use tree: a tree after <c>::</c>, or an alias.</summary>
internal sealed record UseEnd(UseNode? Nested, Token? Alias);

/// <summary>A segment of a path type after <c>::</c>.</summary>
internal sealed record TypeSegment(Token Name, List<TypeRef>? Arguments);

/// <summary>The statements of a block and the expression it ends with.</summary>
internal sealed record BlockParts(List<Statement> Statements, Expr? Tail) {

  public static BlockParts Of(List<Element> elements) {
    var statements = new List<Statement>();
    Expr? tail = null;
    foreach (var element in elements) {
      if (element.Statement is { } statement)
        statements.Add(statement);
      else
        tail = element.Tail;
    }

    return new(statements, tail);
  }

}

/// <summary>An element of a block: a statement, the expression that ends the block, or nothing (<c>;</c>, an accepted attribute).</summary>
internal sealed record Element(Statement? Statement, Expr? Tail) {

  public static Element Empty { get; } = new(null, null);

  public static Element Of(Token start, Expr expression, Ending ending) {
    expression = RustParser.Postfix(expression, ending.Operations);
    return ending.Kind == EndingKind.Tail ? new(null, expression) : new(new ExpressionStatement(start.At, expression), null);
  }

}

/// <summary>How an expression statement ends.</summary>
internal enum EndingKind {

  /// <summary>With <c>;</c>, or as a block-like expression without it.</summary>
  Statement,

  /// <summary>At the <c>}</c> of the block, whose value it is.</summary>
  Tail

}

/// <summary>How an expression statement ends, and the postfix operators a block-like one goes on with.</summary>
internal sealed record Ending(List<PostfixOp>? Operations, EndingKind Kind) {

  public static Ending Tail { get; } = new(null, EndingKind.Tail);

  public static Ending Statement { get; } = new(null, EndingKind.Statement);

  public static Ending BlockLike { get; } = Statement;

}

/// <summary>A binary operator and its right operand.</summary>
internal sealed record Operation(Token Op, Expr Right);

/// <summary>The <c>..</c> or <c>..=</c> after the start of a range, and its end.</summary>
internal sealed record RangeEnd(Token Op, Expr? End);

/// <summary>An <c>as</c> and its type.</summary>
internal sealed record CastPart(Token Keyword, TypeRef Type);

/// <summary>What a postfix operator is.</summary>
internal enum PostfixKind { Field, Await, Method, Call, Index, Try }

/// <summary>A postfix operator: its kind, the token it is placed at, and the generic arguments, the arguments or the index it has.</summary>
internal sealed record PostfixOp(PostfixKind Kind, Token? Token) {

  public List<TypeRef>? Generics { get; init; }

  public List<Expr>? Arguments { get; init; }

  public Expr? Index { get; init; }

}

/// <summary>The arguments of a call and its <c>(</c>.</summary>
internal sealed record ArgumentList(Token Open, List<Expr> Items);

/// <summary>A segment of a path expression after <c>::</c>: a name, or a turbofish.</summary>
internal sealed record PathSegment(Token? Name, List<TypeRef>? Generics);

/// <summary>Nothing after a path, a binding or the path of a pattern.</summary>
internal static class PathTail {

  public static object None { get; } = new();

}

/// <summary>The arguments of an imported macro, whether <c>vec![x; n]</c> repeats, or a macro call refused.</summary>
internal sealed record MacroArguments(List<Expr> Items, bool Repeat) {

  public static MacroArguments None { get; } = new([], false);

  public static MacroArguments Refused { get; } = new([], false) { IsRefused = true };

  public bool IsRefused { get; private init; }

  public MacroArguments After(Expr first) => this with { Items = [first, .. this.Items] };

}

/// <summary>The fields of a struct expression and its base.</summary>
internal sealed record StructLiteral(List<FieldInit> Fields, Expr? Base) {

  public static StructLiteral Empty { get; } = new([], null);

}

/// <summary>A field of a struct expression.</summary>
internal sealed record FieldInit(string Name, Expr Value, Span At);

/// <summary>What is inside parentheses: nothing, one expression, or the elements of a tuple.</summary>
internal sealed record ParenParts(Expr? First, List<Expr>? More) {

  public static ParenParts Unit { get; } = new(null, null);

  public static ParenParts Single { get; } = Unit;

  public Expr Of(Token open) => this.First is not { } first ? new TupleExpr(open.At, []) : this.More is { } more ? new TupleExpr(open.At, [first, .. more]) : first;

}

/// <summary>What is inside an array expression: nothing, the elements, or a value and its count.</summary>
internal sealed record ArrayParts(Expr? First, List<Expr>? More, Expr? Count) {

  public static ArrayParts Empty { get; } = new(null, null, null);

  public Expr Of(Token open) => this.First is not { } first ? new ArrayExpr(open.At, [])
    : this.Count is { } count ? new ArrayRepeatExpr(open.At, first, count)
    : new ArrayExpr(open.At, [first, .. this.More!]);

}

/// <summary>The return type of a closure and its body.</summary>
internal sealed record ClosureBody(TypeRef? Returns, Expr Body);

/// <summary>A <c>loop</c> and its body.</summary>
internal sealed record LoopParts(Token Keyword, Block Body);

/// <summary>A <c>while</c>, its condition and its body.</summary>
internal sealed record WhileParts(Token Keyword, Condition Condition, Block Body) {

  public Expr Of(string? label, Span at) => this.Condition.Refused is { } refused ? new RefusedExpr(refused)
    : new WhileExpr(at, label, this.Condition.Expression, this.Body) { Pattern = this.Condition.Pattern };

}

/// <summary>A <c>for</c>, its pattern, what it iterates and its body.</summary>
internal sealed record ForParts(Token Keyword, Pattern Pattern, Expr Iterable, Block Body);

/// <summary>The condition of an <c>if</c> or a <c>while</c>: the pattern of a <c>let</c>, the expression, and the refusal of a let chain.</summary>
internal sealed record Condition(Pattern? Pattern, Expr Expression, Refusal? Refused);

/// <summary>The upper bound of a range pattern, where it has one, and whether it is inclusive.</summary>
internal sealed record RangeBounds(Expr? High, bool Inclusive);

/// <summary>The fields of a struct pattern and whether it ends with <c>..</c>.</summary>
internal sealed record StructPatternParts(List<FieldPattern> Fields, bool Rest) {

  public static StructPatternParts Empty { get; } = new([], false);

  public static StructPatternParts RestOnly { get; } = new([], true);

}

/// <summary>A field of a struct pattern.</summary>
internal sealed record FieldPattern(string Name, Pattern Pattern) {

  public static FieldPattern Binding(Token start, bool isRef, bool mutable, Token name)
    => new(name.Text, isRef ? new RefusedPattern(new Refusal(RustFrontend.UnsupportedPattern, "ref binding", start.At)) : new IdentifierPattern(start.At, name.Text, mutable));

}
