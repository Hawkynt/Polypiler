using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Syntax;

/// <summary>
/// The parser of the Kotlin the frontend imports, generated from <c>kotlin.pgram</c> - the grammar of
/// the Kotlin language specification - into <c>KotlinParser.g.cs</c>. This is the hand-written
/// half: the lexer as the token source, the state a line break decides on (precomputed per token
/// position, the same counting of parentheses, brackets and braces the parser used to keep on a
/// stack), the frontend's messages for a missing item, the predicates of the decisions the grammar
/// makes on the first token or two, and the helpers the actions build the nodes of <c>KotlinAst.cs</c>
/// with - including the split of a string literal into its parts and the parse of its templates.
/// </summary>
public sealed partial class KotlinParser {

  /// <summary>The rules a parse may nest: deeper than any source, so that one nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 200_000;

  private readonly IReadOnlyList<KToken> _tokens;

  /// <summary>Per token position, whether a line break stands before it and matters there; precomputed, as the counting is a prefix scan.</summary>
  private readonly bool[] _onNewLine;

  /// <summary>The receiver the postfix chain is being built into; the chain of an inner expression sits above the outer one's.</summary>
  private readonly Stack<KExpression> _fold = new();

  /// <summary>The subjects of the <c>when</c> being read: the conditions of the innermost one decide on it.</summary>
  private readonly Stack<KExpression> _whenSubjects = new();

  /// <summary>The type aliases the file sees, by name, each to the type it stands for (#3830).</summary>
  private IReadOnlyDictionary<string, KTypeRef> _aliases = new Dictionary<string, KTypeRef>();

  /// <summary>The modifiers of the declaration being read, which name an unsupported one.</summary>
  private List<string> _declModifiers = [];

  private static readonly HashSet<string> _modifiers = new(StringComparer.Ordinal) {
    "private", "public", "internal", "protected", "const", "inline", "tailrec", "operator", "infix", "external", "suspend", "data", "open",
    "abstract", "sealed", "final", "override", "lateinit", "annotation", "inner", "value", "enum", "expect", "actual", "noinline", "crossinline",
    "companion"
  };

  /// <summary>The hard keywords of Kotlin and the soft ones that end an expression, none of which names an infix function.</summary>
  private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal) {
    "as", "break", "class", "continue", "do", "else", "false", "for", "fun", "if", "in", "interface", "is", "null", "object", "package",
    "return", "super", "this", "throw", "true", "try", "typealias", "typeof", "val", "var", "when", "while", "catch", "finally"
  };

  /// <summary>The words a line break before which the skipped part of an unsupported declaration ends.</summary>
  private static readonly HashSet<string> _declarationStarts = new(StringComparer.Ordinal) {
    "fun", "val", "var", "class", "object", "interface", "typealias", "init", "constructor"
  };

  static KotlinParser() => _declarationStarts.UnionWith(_modifiers);

  private KotlinParser(IReadOnlyList<KToken> tokens)
    : base(new ListSource(tokens)) {
    this._tokens = tokens;
    base.MaxNesting = MaxNesting;
    this._onNewLine = OnNewLineFlags(tokens);
  }

  /// <summary>Parses a file.</summary>
  /// <param name="text">The source.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="KotlinSyntaxException">The source is not Kotlin the parser reads.</exception>
  public static KFile Parse(string text) => Parse(text, 0);

  /// <summary>Parses a file that is one of several imported together.</summary>
  /// <param name="text">The source.</param>
  /// <param name="source">Which of the sources it is, which every position of the tree carries.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="KotlinSyntaxException">The source is not Kotlin the parser reads.</exception>
  public static KFile Parse(string text, int source) => Parse(text, source, new Dictionary<string, KTypeRef>());

  /// <summary>Parses a file that sees type aliases: each type of one of their names is the type it stands for (#3830).</summary>
  /// <param name="text">The source.</param>
  /// <param name="source">Which of the sources it is, which every position of the tree carries.</param>
  /// <param name="aliases">The aliases, by name, each to the type it stands for.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="KotlinSyntaxException">The source is not Kotlin the parser reads.</exception>
  public static KFile Parse(string text, int source, IReadOnlyDictionary<string, KTypeRef> aliases) {
    ArgumentNullException.ThrowIfNull(aliases);
    IReadOnlyList<KToken> tokens;
    try {
      tokens = KotlinLexer.Tokens(text);
    } catch (KotlinSyntaxException exception) {
      throw new KotlinSyntaxException(exception.Reason, exception.At with { Source = source });
    }

    // The text of a string holds its templates, which name one too.
    return new KotlinParser(InSource(tokens, source)) { _aliases = aliases }.ParseFile() with {
      NamesLinkedHashSet = tokens.Any(token => token.Text.Contains("LinkedHashSet", StringComparison.Ordinal) || token.Text.Contains("linkedSetOf", StringComparison.Ordinal)),
      NamesUShort = tokens.Any(token => token.Text.Contains("UShort", StringComparison.Ordinal))
    };
  }

  /// <summary>
  /// A type as written, or the type its name is an alias of (#3830): nullable where either is, at the
  /// place it is written. An alias with type arguments written stays as it is, and is refused where it is lowered.
  /// </summary>
  private KTypeRef Aliased(KTypeRef type)
    => type is { Arguments.Count: 0, IsFunction: false } && this._aliases.TryGetValue(type.Name, out var target)
      ? target with { Nullable = target.Nullable || type.Nullable, At = type.At }
      : type;

  /// <summary>
  /// A name as an expression, or the class an alias stands for where the name is called as its constructor (#3830).
  /// </summary>
  private KName NameOf(KToken token)
    => this.Is("(") && this._aliases.TryGetValue(token.Text, out var target) && target is { Arguments.Count: 0, Nullable: false, IsFunction: false }
      ? new KName(target.Name) { At = token.At, NamedIn = target.NamedIn }
      : new KName(token.Text) { At = token.At };

  /// <summary>The tokens with the source in their positions.</summary>
  private static IReadOnlyList<KToken> InSource(IReadOnlyList<KToken> tokens, int source)
    => source == 0 ? tokens : [.. tokens.Select(token => token with { At = token.At with { Source = source } })];

  /// <summary>
  /// Parses one expression, as the inside of <c>${…}</c> of a string template is: read as code is
  /// anywhere else, so that a line break ends a statement of a lambda in it, and one where the
  /// expression cannot go on ends the expression, as Kotlin's grammar reads a template
  /// (<c>lineStringExpression</c>: <c>${</c>, the expression and <c>}</c>, line breaks allowed only
  /// next to the braces).
  /// </summary>
  /// <param name="text">The expression.</param>
  /// <param name="at">Where its first character stands in the file, which every position in the tree and in an error is counted from.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="KotlinSyntaxException">The text is not one expression.</exception>
  public static KExpression ParseExpression(string text, KPosition at) {
    IReadOnlyList<KToken> tokens;
    try {
      tokens = KotlinLexer.Tokens(text);
    } catch (KotlinSyntaxException exception) {
      throw new KotlinSyntaxException(exception.Reason, From(at, exception.At));
    }

    var parser = new KotlinParser([.. tokens.Select(token => token with { At = From(at, token.At) })]);
    var expression = parser.ParseExpression();
    if (parser.Peek().Kind != KTokenKind.End)
      throw new KotlinSyntaxException("a template holds one expression", parser.Peek().At);

    return expression;
  }

  /// <summary>A position in a text that starts at <paramref name="start"/>, as a position in the file.</summary>
  private static KPosition From(KPosition start, KPosition inside)
    => new(start.Line + inside.Line - 1, inside.Line == 1 ? start.Column + inside.Column - 1 : inside.Column) { Source = start.Source };

  /// <summary>Where the character at <paramref name="index"/> of a literal's text stands: the text starts after the quotes at <paramref name="at"/>.</summary>
  private static KPosition Within(string text, int index, KPosition at, bool raw) {
    var (line, column) = (at.Line, at.Column + (raw ? 3 : 1));
    for (var step = 0; step < index; ++step) {
      if (text[step] == '\n') {
        ++line;
        column = 1;
      } else {
        ++column;
      }
    }

    return new(line, column) { Source = at.Source };
  }

  /// <summary>The type arguments of a call and the parenthesis after them, where the arguments start.</summary>
  private sealed record TypeCall(KToken Paren, List<KTypeRef> Types);

  /// <summary>The tokens of the lexer, the last one, the end, again after it.</summary>
  private sealed class ListSource(IReadOnlyList<KToken> tokens) : ITokenSource<KToken> {

    private int _next;

    public KToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  /// <summary>
  /// Per position, whether a line break stands before the token there and ends the statement before
  /// it: the counting of parentheses and brackets, which ignores line breaks inside, and of braces,
  /// which start counting again - the very tracking of the hand-written parser, as a scan over the
  /// token list rather than a stack carried along the parse.
  /// </summary>
  private static bool[] OnNewLineFlags(IReadOnlyList<KToken> tokens) {
    var flags = new bool[tokens.Count];
    var frames = new Stack<int>();
    frames.Push(0);
    var depth = 0;
    for (var index = 0; index < tokens.Count; ++index) {
      flags[index] = depth == 0 && tokens[index].NewlineBefore;
      if (tokens[index].Kind != KTokenKind.Symbol)
        continue;

      switch (tokens[index].Text) {
        case "(" or "[":
          ++depth;
          break;
        case ")" or "]":
          depth = Math.Max(0, depth - 1);
          break;
        case "{":
          frames.Push(depth);
          depth = 0;
          break;
        case "}" when frames.Count > 1:
          depth = frames.Pop();
          break;
      }
    }

    return flags;
  }

  // ---------------------------------------------------------------------------------------------
  // The tokens the grammar reads by method

  private KToken? NameToken() => this.Take(this.Peek().Kind == KTokenKind.Name);

  private KToken? NotEnd() => this.Take(this.Peek().Kind != KTokenKind.End);

  private KToken Here() => this.Peek();

  private KToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    var token = this.Peek();
    this.Mark++;
    return token;
  }

  /// <summary>A keyword: a name of that text, as the old parser's <c>Is</c> read it - no literal of another kind matches.</summary>
  protected override KToken? ExpectKeyword(string text) {
    if (this.Peek().Kind != KTokenKind.Name) {
      this.Fail();
      return null;
    }

    return this.ExpectText(text);
  }

  /// <summary>An operator or delimiter: a symbol of that text, as the old parser's <c>Is</c> read it.</summary>
  protected override KToken? ExpectOperator(string text) {
    if (this.Peek().Kind != KTokenKind.Symbol) {
      this.Fail();
      return null;
    }

    return this.ExpectText(text);
  }

  // ---------------------------------------------------------------------------------------------
  // The predicates of the grammar

  private bool Is(string text) => this.Peek() is { Kind: KTokenKind.Symbol or KTokenKind.Name } token && token.Text == text;

  private bool OnNewLine(int index) => index < this._onNewLine.Length && this._onNewLine[index];

  private bool same_line() => !this.OnNewLine(this.Mark);

  private bool no_newline_before() => !this.Peek().NewlineBefore;

  private bool statement_ends() => this.Is("}") || this.Peek().NewlineBefore || this.Is(";");

  private bool fold_is_name_or_member() => this.Top() is KName or KMember;

  private bool when_has_subject() => this._whenSubjects.Count > 0;

  /// <summary>Where a modifier of a declaration stands: the words an unsupported class is named by, recorded here as the old parser recorded them.</summary>
  private bool decl_modifier() {
    var token = this.Peek();
    if (!(token.Kind == KTokenKind.Name && _modifiers.Contains(token.Text) && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name))
      return false;

    this._declModifiers.Add(token.Text);
    return true;
  }

  private bool not_paren_close() => !this.Is(")");

  private bool not_brace_close() => !this.Is("}");

  private bool dot_name_ahead() => this.Is(".") && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name;

  private bool at_angle() => this.Is("<");

  /// <summary>
  /// A parenthesis that encloses one type and is not a function type's parameter list: <c>(() -&gt; Unit)?</c>.
  /// The parameter list of a function type is followed by <c>-&gt;</c> after its closing parenthesis.
  /// </summary>
  private bool parenthesized_type() {
    if (!this.Is("("))
      return false;

    var depth = 0;
    for (var at = this.Mark; ; ++at) {
      var token = this.TokenAt(at);
      if (token.Kind == KTokenKind.End)
        return false;

      if (token.Text is "(" or "<")
        ++depth;
      else if (token.Text is ")" or ">" && --depth == 0)
        return token.Text == ")" && this.TokenAt(at + 1).Text != "->";
    }
  }

  /// <summary>
  /// Where a function type with a receiver starts: a dotted name, its type arguments and its <c>?</c>,
  /// then the dot and the parenthesis of the parameters, <c>Outer.Inner.(Int) -&gt; Unit</c>.
  /// </summary>
  private bool receiver_type_ahead() {
    if (this.Peek().Kind != KTokenKind.Name)
      return false;

    var index = this.Mark + 1;
    while (this.TokenAt(index).Text == "." && this.TokenAt(index + 1).Kind == KTokenKind.Name)
      index += 2;

    if (this.TokenAt(index).Text == "<")
      for (var depth = 0; this.TokenAt(index).Kind != KTokenKind.End;) {
        var text = this.TokenAt(index++).Text;
        depth += text == "<" ? 1 : text == ">" ? -1 : 0;
        if (depth == 0)
          break;
      }

    if (this.TokenAt(index).Text == "?")
      ++index;

    return this.TokenAt(index).Text is "." or "?." && this.TokenAt(index + 1).Text == "(";
  }

  /// <summary>Where the type an extension extends goes on past a dot: the name after it is followed by another dot, type arguments or a <c>?.</c>.</summary>
  private bool receiver_dot_ahead()
    => this.Is(".") && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name && this.TokenAt(this.Mark + 2).Text is "." or "<" or "?." or "?";

  /// <summary>A parameter of a function type that carries a name, <c>index: Int</c>.</summary>
  private bool named_type_parameter() => this.Peek().Kind == KTokenKind.Name && this.TokenAt(this.Mark + 1).Text == ":";


  private bool at_vararg() => this.Is("vararg");

  /// <summary>An annotation of the file, <c>@file:…</c>; any other annotation before the first declaration belongs to that declaration.</summary>
  private bool file_annotation() => this.Is("@") && this.TokenAt(this.Mark + 1).Text == "file" && this.TokenAt(this.Mark + 2).Text == ":";

  private bool bang_in_pair()
    => !this.OnNewLine(this.Mark) && this.Is("!") && this.TokenAt(this.Mark + 1) is { Text: "in" } next && !next.NewlineBefore;

  private bool bang_is_pair()
    => !this.OnNewLine(this.Mark) && this.Is("!") && this.TokenAt(this.Mark + 1) is { Text: "is" } next && !next.NewlineBefore;

  /// <summary>Where the conditions of a <c>when</c> read it: the line state decides at the entry, not at the bang.</summary>
  private bool bang_in_next() => this.Is("!") && this.TokenAt(this.Mark + 1).Text == "in";

  private bool bang_is_next() => this.Is("!") && this.TokenAt(this.Mark + 1).Text == "is";

  /// <summary>
  /// Where <c>typealias</c> starts an alias the frontend imports (#3830): a name without type parameters, and
  /// a type that is no suspending function type.
  /// </summary>
  private bool alias_ahead()
    => this.Is("typealias") && this.TokenAt(this.Mark + 2).Text == "=" && this.TokenAt(this.Mark + 3).Text != "suspend";

  /// <summary>Where <c>fun interface</c> starts a functional interface rather than a function.</summary>
  private bool fun_interface_ahead() => this.Is("fun") && this.TokenAt(this.Mark + 1).Text == "interface";

  /// <summary>Where a function ends without a body: an abstract function or one of an interface.</summary>
  private bool bodiless_end() => !this.Is("=") && !this.Is("{");


  private bool infix_name_ahead()
    => this.Peek().Kind == KTokenKind.Name && !this.OnNewLine(this.Mark) && !_keywords.Contains(this.Peek().Text)
      && this.TokenAt(this.Mark + 1) is not (KToken { Kind: KTokenKind.End } or { Kind: KTokenKind.Symbol, Text: ")" or "]" or "}" or "," or "=" or ";" or "->" });

  private bool named_arg_ahead()
    => this.Peek().Kind == KTokenKind.Name && this.TokenAt(this.Mark + 1).Text == "=" && this.Peek().Text != "this";

  private bool lambda_label_ahead()
    => this.Peek().Kind == KTokenKind.Name && this.TokenAt(this.Mark + 1).Text == "@" && this.TokenAt(this.Mark + 2).Text == "{";

  /// <summary>A qualified <c>this</c>, <c>this@Outer</c>: the label right after the keyword, without a space.</summary>
  private bool this_label_ahead()
    => this.Peek() is { Kind: KTokenKind.Name, Text: "this" } self && this.TokenAt(this.Mark + 1) is { Text: "@" } at
      && at.At == new KPosition(self.At.Line, self.At.Column + 4) && this.TokenAt(this.Mark + 2).Kind == KTokenKind.Name;

  private bool loop_label_ahead()
    => this.Peek().Kind == KTokenKind.Name && this.TokenAt(this.Mark + 1) is { Text: "@" } at && !at.NewlineBefore
      && this.TokenAt(this.Mark + 2).Text is "while" or "do" or "for";

  /// <summary>
  /// Where a <c>return</c> has a value: anything on its line but what ends the operand it may be -
  /// <c>f(a ?: return, b)</c>, <c>if (c) return else d</c> - or the block or statement around it.
  /// </summary>
  private bool return_has_value()
    => !this.OnNewLine(this.Mark) && !this.Is("}") && !this.Is(";") && !this.Is(")") && !this.Is(",") && !this.Is("]") && !this.Is("else") && this.Peek().Kind != KTokenKind.End;

  /// <summary>Where a statement declares a class or an interface: <c>class</c>, <c>interface</c> or <c>fun interface</c> after the modifiers of one.</summary>
  private bool local_class_ahead() {
    var index = this.Mark;
    while (this.TokenAt(index) is { Kind: KTokenKind.Name } modifier && _modifiers.Contains(modifier.Text) && this.TokenAt(index + 1).Kind == KTokenKind.Name)
      ++index;

    return this.TokenAt(index).Text is "class" or "interface" || this.TokenAt(index).Text == "fun" && this.TokenAt(index + 1).Text == "interface";
  }

  /// <summary>Where a <c>where</c> clause starts: the word before a constrained name and its colon, on any line.</summary>
  private bool where_ahead() => this.Is("where") && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name && this.TokenAt(this.Mark + 2).Text == ":";

  /// <summary>Where a getter or setter of a property starts: <c>get</c> or <c>set</c>, after modifiers, before a parenthesis, an <c>=</c> or the end of the line.</summary>
  /// <summary>The index after the annotations that start at an index: <c>@</c>, a dotted name and its arguments on the same line.</summary>
  private int SkipAnnotations(int index) {
    while (this.TokenAt(index).Text == "@" && this.TokenAt(index + 1).Kind == KTokenKind.Name) {
      index += 2;
      while (this.TokenAt(index).Text == "." && this.TokenAt(index + 1).Kind == KTokenKind.Name)
        index += 2;

      if (this.TokenAt(index) is { Text: "(", NewlineBefore: false })
        for (var depth = 0; this.TokenAt(index).Kind != KTokenKind.End;) {
          var text = this.TokenAt(index++).Text;
          depth += text == "(" ? 1 : text == ")" ? -1 : 0;
          if (depth == 0)
            break;
        }
    }

    return index;
  }

  private bool accessor_ahead() {
    var index = this.SkipAnnotations(this.Mark);
    while (this.TokenAt(index) is { Kind: KTokenKind.Name } modifier && _modifiers.Contains(modifier.Text) && this.TokenAt(index + 1).Text is "get" or "set")
      ++index;

    if (this.TokenAt(index) is not { Kind: KTokenKind.Name, Text: "get" or "set" })
      return false;

    var next = this.TokenAt(index + 1);
    return next.Text is "(" or "=" or "}" or ";" || next.NewlineBefore || next.Kind == KTokenKind.End;
  }

  private bool accessor_modifier() => this.Peek() is { Kind: KTokenKind.Name } token && _modifiers.Contains(token.Text) && this.TokenAt(this.Mark + 1).Text is "get" or "set";

  private bool variance_ahead() => this.Peek().Text is "in" or "out" or "reified" && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name;

  /// <summary>Where a primary constructor with the keyword starts: <c>constructor</c>, after modifiers and annotations.</summary>
  private bool constructor_ahead() {
    var index = this.SkipAnnotations(this.Mark);
    while (this.TokenAt(index) is { Kind: KTokenKind.Name } modifier && _modifiers.Contains(modifier.Text))
      ++index;

    return this.TokenAt(index).Text == "constructor" && this.TokenAt(index + 1).Text == "(";
  }

  private bool constructor_modifier() => this.Peek() is { Kind: KTokenKind.Name } token && _modifiers.Contains(token.Text);

  private bool secondary_constructor_ahead() {
    var index = this.SkipAnnotations(this.Mark);
    return this.TokenAt(index).Text == "constructor" || _modifiers.Contains(this.TokenAt(index).Text) && this.TokenAt(index + 1).Text == "constructor";
  }

  /// <summary>Where a modifier of a constructor parameter stands: a modifier before <c>val</c>, <c>var</c> or the name.</summary>
  private bool parameter_modifier() => this.Peek() is { Kind: KTokenKind.Name } token && _modifiers.Contains(token.Text) && this.TokenAt(this.Mark + 1).Kind == KTokenKind.Name;

  private bool is_enum() => this._declModifiers.Contains("enum");

  private bool init_ahead() => this.Is("init") && this.TokenAt(this.Mark + 1).Text == "{";

  private bool not_decl_boundary()
    => !(this.Peek().NewlineBefore && this.Peek().Kind == KTokenKind.Name && _declarationStarts.Contains(this.Peek().Text));

  // ---------------------------------------------------------------------------------------------
  // The state of the chain and the subjects

  private object BeginFold(KExpression expression) {
    this._fold.Push(expression);
    return Dummy;
  }

  private KExpression Top() => this._fold.Peek();

  private object Replace(KExpression expression) {
    this._fold.Pop();
    this._fold.Push(expression);
    return Dummy;
  }

  private KExpression EndFold() => this._fold.Pop();

  private KExpression EnterWhenSubject(KExpression subject) {
    this._whenSubjects.Push(subject);
    return subject;
  }

  /// <summary>The <c>when</c> read: the subject it had pushed leaves the stack, the <c>when</c> without one leaves it untouched.</summary>
  private KWhen ExitWhen(KExpression? subject, KWhen when) {
    if (subject is not null)
      this._whenSubjects.Pop();

    return when;
  }

  private object BeginModifiers() {
    this._declModifiers = [];
    return Dummy;
  }

  /// <summary>The labeled statement: the loop the label was standing before takes it.</summary>
  private KStatement TakeStatement(KStatement statement, string? label) => label is null ? statement : statement switch {
    KWhile loop => loop with { Label = label },
    KDoWhile loop => loop with { Label = label },
    KFor loop => loop with { Label = label },
    _ => statement
  };

  // ---------------------------------------------------------------------------------------------
  // The helpers the actions build with

  /// <summary>A modifier of a declaration and the annotations after it.</summary>
  private sealed record Modifier(KToken Token, List<string> Annotations);

  /// <summary>The body of a class or object: the entries of an enum class, then the members.</summary>
  /// <summary>The primary constructor of a class: its parameters and the annotations before its keyword.</summary>
  private sealed record PrimaryConstructorParts(List<KClassParameter> Parameters, List<string> Annotations);

  private sealed record ClassBodyParts(List<KEnumEntry> Entries, List<KDeclaration> Members);

  private KDeclaration WithModifiers(KDeclaration declaration, IReadOnlyList<Modifier> modifiers, List<string> annotations, KPosition at) {
    var texts = new List<string>(modifiers.Count);
    var names = new List<string>(annotations);
    foreach (var modifier in modifiers) {
      texts.Add(modifier.Token.Text);
      names.AddRange(modifier.Annotations);
    }

    if (declaration is KObject named && texts.Contains("companion"))
      declaration = named with { Companion = true };

    return declaration with { Modifiers = texts, Annotations = names, At = at };
  }

  private KProperty WithAccessors(KProperty property, List<KAccessor> accessors) {
    KAccessor? getter = null;
    KAccessor? setter = null;
    foreach (var accessor in accessors) {
      if (accessor.Kind == "get" ? getter is not null : setter is not null)
        throw new KotlinSyntaxException($"the property '{property.Name}' has a second {accessor.Kind}ter", accessor.At);

      if (accessor.Kind == "get")
        getter = accessor;
      else
        setter = accessor;
    }

    return property with { Getter = getter, Setter = setter };
  }

  private static List<string> Texts(List<KToken> tokens) => tokens.ConvertAll(token => token.Text);

  /// <summary>The names of type parameters, an empty list for none.</summary>
  private static List<string> Names(List<KTypeParameter>? typeParameters) => typeParameters?.ConvertAll(parameter => parameter.Name) ?? [];

  /// <summary>
  /// The type parameters of a class with the bounds its <c>where</c> clause writes, as if written in the
  /// parameters themselves: the first bound of each, so that a class refuses them as it refuses a bound.
  /// </summary>
  private static List<KTypeParameter>? Constrained(List<KTypeParameter>? parameters, List<KTypeParameter>? constraints)
    => parameters is null || constraints is null ? parameters
      : [.. parameters.Select(parameter => parameter.Bound is null && constraints.FirstOrDefault(constraint => constraint.Name == parameter.Name) is { } constraint
        ? parameter with { Bound = constraint.Bound } : parameter)];

  private KDeclaration Class(string name, List<KTypeParameter>? typeParameters, PrimaryConstructorParts? constructor, List<KSupertype>? supertypes, ClassBodyParts? body, KPosition at)
    => new KClass(name, Names(typeParameters), constructor?.Parameters, supertypes ?? [], body?.Members ?? [], body?.Entries ?? []) {
      At = at, ConstructorAnnotations = constructor?.Annotations ?? [], TypeParameterDeclarations = typeParameters ?? []
    };

  /// <summary>A try, which Kotlin requires to have a catch clause or a finally block.</summary>
  private static KTry Try(KBlock body, List<KCatch> catches, KBlock? @finally, KPosition at)
    => catches.Count > 0 || @finally is not null
      ? new KTry(body, catches, @finally) { At = at }
      : throw new KotlinSyntaxException("a try needs a catch clause or a finally block", at);

  private string Dotted(KToken head, List<KToken> tail) {
    var name = new StringBuilder(head.Text);
    foreach (var token in tail)
      name.Append('.').Append(token.Text);

    return name.ToString();
  }

  private KStatement StatementOf(KExpression expression)
    => expression is KJumpExpression jump ? jump.Jump : new KExpressionStatement(expression) { At = expression.At };

  private string UnsupportedKind(string kind)
    => this._declModifiers.Contains("enum") ? "enum class" : this._declModifiers.Contains("data") ? "data class" : kind;

  private KExpression Integer(KToken token) {
    var value = KotlinLexer.Integer(token.Text) ?? throw new KotlinSyntaxException($"the literal {token.Text} does not fit 64 bits", token.At);
    return new KInteger(value.Value, value.Unsigned, value.Long) { At = token.At };
  }

  private KExpression Float(KToken token) {
    var (value, single) = KotlinLexer.Floating(token.Text);
    return new KFloat(value, single) { At = token.At };
  }

  private KExpression Left(KExpression head, IReadOnlyList<Tail> tails) {
    var left = head;
    foreach (var tail in tails)
      left = tail.Apply(left);

    return left;
  }

  /// <summary>
  /// A lambda with destructured parameters, <c>{ (a, b), c -> … }</c>: each such parameter gets a
  /// hidden name, <c>#</c> and its position, which no Kotlin name reaches, and the body starts with
  /// <c>val (a, b) = #0</c>, so the names are the lambda's own <c>val</c>s.
  /// </summary>
  private static KLambda Unpacked(KLambda lambda) {
    if (lambda.Parameters.All(parameter => parameter.Destructured.Count == 0))
      return lambda;

    var parameters = lambda.Parameters.Select((parameter, index) => parameter.Destructured.Count == 0 ? parameter : parameter with { Name = $"#{index}" }).ToList();
    var unpacked = parameters.Where(parameter => parameter.Destructured.Count > 0)
      .Select(parameter => (KStatement)new KDestructuring(false, parameter.Destructured, new KName(parameter.Name) { At = parameter.At }) { At = parameter.At });
    return lambda with { Parameters = parameters, Body = [.. unpacked, .. lambda.Body] };
  }

  /// <summary>The array a <c>vararg</c> parameter of an element type is: <c>IntArray</c> of <c>Int</c> and the other primitives, <c>Array&lt;T&gt;</c> of any other.</summary>
  private static KTypeRef VarargType(KTypeRef element)
    => element is { Nullable: false, Arguments.Count: 0, Name: "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" or "Boolean" or "Char" or "UByte" or "UShort" or "UInt" or "ULong" }
      ? element with { Name = element.Name + "Array" }
      : new KTypeRef("Array", [element], false) { At = element.At };

  /// <summary>The parameters of a function, of which at most one is <c>vararg</c>, as kotlinc requires.</summary>
  private static List<KParameter> OneVararg(List<KParameter> parameters)
    => parameters.Where(parameter => parameter.Vararg).Skip(1).FirstOrDefault() is { } second
      ? throw new KotlinSyntaxException("a function with more than one vararg parameter", second.At)
      : parameters;

  /// <summary>The value of a declaration of a type: a lambda where the type is a function type with a receiver, marked as one that sees it as <c>this</c>.</summary>
  private static KExpression? Received(KTypeRef? type, KExpression? value)
    => type is { IsFunction: true, Receiver: not null } && value is KLambda lambda ? lambda with { WithReceiver = true } : value;

  private static List<T> Sequence<T>(T? first, List<T> rest) => first is null ? rest : Gathered(first, rest);

  /// <summary>A tail of a binary level: what it does to the expression on its left.</summary>
  private abstract record Tail {

    public abstract KExpression Apply(KExpression left);

  }

  private sealed record OpVal(string Operator, KExpression Right, KPosition At) : Tail {

    public override KExpression Apply(KExpression left) => new KBinary(left, this.Operator, this.Right) { At = this.At };

  }

  private sealed record IsVal(KTypeRef Type, bool Negated, KPosition At) : Tail {

    public override KExpression Apply(KExpression left) => new KIs(left, this.Type, this.Negated) { At = this.At };

  }

  private sealed record AsVal(KTypeRef Type, bool Safe, KPosition At) : Tail {

    public override KExpression Apply(KExpression left) => new KAs(left, this.Type, this.Safe) { At = this.At };

  }

  private sealed record AssignTail(string Operator, KExpression Value);

  // ---------------------------------------------------------------------------------------------
  // The string template: the literal split into parts, and its expressions parsed

  /// <summary>
  /// A string literal: its literal parts with their escapes read, and its templates - <c>$name</c>,
  /// <c>${expression}</c> - parsed; a raw string has no escapes.
  /// </summary>
  private KExpression Template(string text, KPosition at, bool raw) {
    var parts = new List<KExpression>();
    var literal = new StringBuilder();
    for (var index = 0; index < text.Length; ++index) {
      var character = text[index];
      if (!raw && character == '\\') {
        var (unit, length) = KotlinLexer.Escape(text, index, at);
        literal.Append(unit);
        index += length - 1;
      } else if (character == '$' && index + 1 < text.Length && (text[index + 1] == '{' || char.IsLetter(text[index + 1]) || text[index + 1] == '_')) {
        if (literal.Length > 0)
          parts.Add(new KString(literal.ToString()) { At = at });

        literal.Clear();
        if (text[index + 1] == '{') {
          // The lexer ended the literal after every template it opens, so the brace closes.
          var end = KotlinLexer.TemplateEnd(text, index + 1);
          parts.Add(ParseExpression(text[(index + 2)..end], Within(text, index + 2, at, raw)));
          index = end;
        } else {
          var end = index + 1;
          while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            ++end;

          parts.Add(new KName(text[(index + 1)..end]) { At = at });
          index = end - 1;
        }
      } else {
        literal.Append(character);
      }
    }

    if (parts.Count == 0)
      return new KString(literal.ToString()) { At = at };

    if (literal.Length > 0)
      parts.Add(new KString(literal.ToString()) { At = at });

    return new KTemplate(parts) { At = at };
  }

  // ---------------------------------------------------------------------------------------------
  // Errors: the frontend's messages

  private KotlinSyntaxException Error(string message) => new(message, this.Peek().At);

  private string Found() => this.Peek().Kind == KTokenKind.End ? "the end" : $"'{this.Peek().Text}'";

  /// <summary>A token that must follow, in the words the parser has always used.</summary>
  protected override Exception ForcedTokenMissing(string expected)
    => this.Error($"'{expected}' expected, found {this.Found()}");

  /// <summary>A construct that must follow, in the words the parser has always used, by the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "NAME" or "QualifiedDotName" or "Param" => this.Error($"a name expected, found {this.Found()}"),
    "Block" or "Lambda" => this.Error($"'{{' expected, found {this.Found()}"),
    "StatementEnd" => this.Error("the end of the statement expected, found " + this.Found()),
    // Every other forced construct reads an expression or fails inside one that refuses.
    _ => this.Error($"an expression expected, found {this.Found()}")
  };

  /// <summary>A source nested past <see cref="MaxNesting"/> rules.</summary>
  protected override Exception NestingExceeded()
    => new KotlinSyntaxException($"nesting deeper than {MaxNesting}", this.Peek().At);

}
