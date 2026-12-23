using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Java.Syntax;

/// <summary>
/// The parser of Java SE 17 and 21, generated from <c>java.pgram</c> - the productions of the Java
/// Language Specification - into <c>JavaGrammarParser.g.cs</c>. This is the hand-written half: the
/// lexer as the token source, the shift operators joined from the <c>&gt;</c> tokens that touch, the
/// scans ahead that decide where javac reads speculatively, the places and messages of javac's syntax
/// errors, the checks javac's parser makes, and the helpers the actions build the tree with.
/// </summary>
public sealed partial class JavaGrammarParser {

  /// <summary>The rules a parse may nest: deeper than any source, so that one nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 20_000;

  /// <summary>The stack of the thread a parse runs on: several hundred bytes for each of the <see cref="MaxNesting"/> levels.</summary>
  public const int ParseStackSize = 64 * 1024 * 1024;

  /// <summary>The releases the grammar reads: 17 and 21, which tell patterns in switch and record patterns apart.</summary>
  public static IReadOnlyList<int> Releases { get; } = [17, 21];

  private static readonly HashSet<string> _primitives = new(StringComparer.Ordinal) { "byte", "short", "char", "int", "long", "float", "double", "boolean" };

  private static readonly HashSet<string> _modifierKeywords = new(StringComparer.Ordinal) {
    "public", "protected", "private", "static", "abstract", "final", "native", "synchronized", "transient", "volatile", "strictfp", "default"
  };

  private static readonly HashSet<string> _localModifierKeywords = new(StringComparer.Ordinal) { "abstract", "final", "static", "strictfp" };

  /// <summary>The keywords after which a parenthesized type is a cast: the ones that start an operand other than with a sign (§15.16).</summary>
  private static readonly HashSet<string> _operandKeywords = new(StringComparer.Ordinal) {
    "this", "super", "new", "true", "false", "null", "switch", "void", "byte", "short", "char", "int", "long", "float", "double", "boolean"
  };

  private readonly int _release;

  /// <summary>The type declarations the parse is inside, innermost on top: the keyword that declared each and its name, none for an anonymous body.</summary>
  private readonly Stack<(string Keyword, string? Name)> _types = new();

  /// <summary>Whether the modifiers read last - those of the declaration being read - hold <c>sealed</c>.</summary>
  private bool _sealed;

  private JavaGrammarParser(List<JavaToken> tokens, int release) : base(new ListSource(tokens)) {
    this._release = release;
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Parses a compilation unit on a thread of its own with a stack of <see cref="ParseStackSize"/>.</summary>
  /// <param name="text">The source.</param>
  /// <param name="release">The release it is read as, one of <see cref="Releases"/>.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="JavaSyntaxException">javac refuses the source, or the grammar does not read it.</exception>
  public static JavaNode Parse(string text, int release) => OnItsOwnStack(() => new JavaGrammarParser(JavaLexer.Tokens(text), release).ParseCompilationUnit());

  /// <summary>Parses one expression, as the trees of the tests read them.</summary>
  /// <param name="text">The expression.</param>
  /// <param name="release">The release it is read as.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="JavaSyntaxException">The text is not one expression.</exception>
  public static JavaNode ParseOneExpression(string text, int release) => OnItsOwnStack(() => {
    var parser = new JavaGrammarParser(JavaLexer.Tokens(text), release);
    var expression = parser.ParseExpression();
    if (parser.Peek().Kind != JavaTokenKind.End)
      throw parser.Error(parser.Peek().At, "one expression expected");

    return expression;
  });

  private static JavaNode OnItsOwnStack(Func<JavaNode> parse) {
    JavaNode? tree = null;
    ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() => {
      try {
        tree = parse();
      } catch (Exception exception) {
        failure = ExceptionDispatchInfo.Capture(exception);
      }
    }, ParseStackSize);
    thread.Start();
    thread.Join();
    failure?.Throw();
    return tree!;
  }

  /// <summary>The tokens of the lexer, the last one, the end, again after it.</summary>
  private sealed class ListSource(List<JavaToken> tokens) : ITokenSource<JavaToken> {

    private int _next;

    public JavaToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  // ---------------------------------------------------------------------------------------------
  // The tokens the grammar reads by method, and its literals

  private JavaToken? Name() => this.Take(this.Peek().Kind == JavaTokenKind.Identifier);

  private JavaToken Here() => this.Peek();

  /// <summary><c>&gt;&gt;</c> or <c>&gt;&gt;&gt;</c>: two or three <c>&gt;</c> tokens that touch, as one token.</summary>
  private JavaToken? ShiftRight() {
    if (!(this.Is(this.Mark, ">") && this.Is(this.Mark + 1, ">") && this.TokenAt(this.Mark + 1).Glued)) {
      this.Fail();
      return null;
    }

    var first = this.Peek();
    var length = this.Is(this.Mark + 2, ">") && this.TokenAt(this.Mark + 2).Glued ? 3 : 2;
    var last = this.TokenAt(this.Mark + length - 1);
    this.Mark += length;
    return first with { Text = new string('>', length), EndAt = last.EndAt };
  }

  private JavaToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    var token = this.Peek();
    this.Mark++;
    return token;
  }

  /// <inheritdoc/>
  protected override JavaToken? ExpectKeyword(string text) => this.Peek().Kind == JavaTokenKind.Keyword ? this.ExpectText(text) : this.Take(false);

  /// <inheritdoc/>
  protected override JavaToken? ExpectSoftKeyword(string text) => this.Peek().Kind == JavaTokenKind.Identifier ? this.ExpectText(text) : this.Take(false);

  /// <inheritdoc/>
  protected override JavaToken? ExpectOperator(string text) => this.Peek().Kind == JavaTokenKind.Symbol ? this.ExpectText(text) : this.Take(false);

  private bool Is(int index, string text) => this.TokenAt(index) is { Kind: JavaTokenKind.Symbol or JavaTokenKind.Keyword or JavaTokenKind.Identifier } token && token.Text == text;

  private bool IsName(int index) => this.TokenAt(index).Kind == JavaTokenKind.Identifier;

  private bool IsName(int index, string text) => this.IsName(index) && this.TokenAt(index).Text == text;

  // ---------------------------------------------------------------------------------------------
  // The scans ahead: pure reads of the tokens, as leniently as javac's parser reads types

  /// <summary>The index after an annotation at an index, or -1.</summary>
  private int SkipAnnotation(int index) {
    if (!this.Is(index, "@") || this.Is(index + 1, "interface") || !this.IsName(index + 1))
      return -1;

    index += 2;
    while (this.Is(index, ".") && this.IsName(index + 1))
      index += 2;

    return this.Is(index, "(") ? this.SkipBalanced(index) : index;
  }

  /// <summary>The index after the parenthesis that closes the one at an index, or -1 at the end.</summary>
  private int SkipBalanced(int index) {
    for (var depth = 0; ; ++index) {
      var token = this.TokenAt(index);
      if (token.Kind is JavaTokenKind.End or JavaTokenKind.Error)
        return -1;

      if (this.Is(index, "("))
        ++depth;
      else if (this.Is(index, ")") && --depth == 0)
        return index + 1;
    }
  }

  private int SkipAnnotations(int index) {
    for (var next = this.SkipAnnotation(index); next >= 0; next = this.SkipAnnotation(index))
      index = next;

    return index;
  }

  /// <summary>The index after a type at an index - annotations, a primitive type or a dotted name with type arguments, dimensions - or -1.</summary>
  private int ScanType(int index) {
    index = this.SkipAnnotations(index);
    var token = this.TokenAt(index);
    if (token.Kind == JavaTokenKind.Keyword && _primitives.Contains(token.Text))
      ++index;
    else if (token.Kind == JavaTokenKind.Identifier) {
      for (++index; ; index += 2) {
        if (this.Is(index, "<") && (index = this.ScanTypeArguments(index)) < 0)
          return -1;

        if (!(this.Is(index, ".") && this.IsName(this.SkipAnnotations(index + 1))))
          break;

        index = this.SkipAnnotations(index + 1) - 1;
      }
    } else
      return -1;

    return this.ScanDims(index);
  }

  private int ScanDims(int index) {
    for (var at = this.SkipAnnotations(index); this.Is(at, "[") && this.Is(at + 1, "]"); at = this.SkipAnnotations(index))
      index = at + 2;

    return index;
  }

  /// <summary>The index after type arguments at a <c>&lt;</c>, or -1; a primitive type passes as an argument, as javac's parser lets it.</summary>
  private int ScanTypeArguments(int index) {
    for (++index; ; ++index) {
      index = this.SkipAnnotations(index);
      if (this.Is(index, "?")) {
        ++index;
        if (this.Is(index, "extends") || this.Is(index, "super"))
          index = this.ScanType(index + 1);
      } else
        index = this.ScanType(index);

      if (index < 0)
        return -1;

      if (this.Is(index, ">"))
        return index + 1;

      if (!this.Is(index, ","))
        return -1;
    }
  }

  /// <summary>The index after the modifiers at an index: the keywords, annotations, <c>sealed</c> and <c>non-sealed</c>.</summary>
  private int SkipModifiers(int index, IReadOnlySet<string> keywords) {
    while (true) {
      var token = this.TokenAt(index);
      if (token.Kind == JavaTokenKind.Keyword && keywords.Contains(token.Text))
        ++index;
      else if (this.SealedAt(index))
        ++index;
      else if (this.NonSealedAt(index))
        index += 3;
      else if (this.SkipAnnotation(index) is var next and >= 0)
        index = next;
      else
        return index;
    }
  }

  private int SkipVariableModifiers(int index) {
    while (true) {
      if (this.Is(index, "final"))
        ++index;
      else if (this.SkipAnnotation(index) is var next and >= 0)
        index = next;
      else
        return index;
    }
  }

  /// <summary>Where <c>sealed</c> is a modifier: before a class or interface, a modifier, an annotation or <c>non-sealed</c>.</summary>
  private bool SealedAt(int index) {
    if (!this.IsName(index, "sealed"))
      return false;

    var next = this.TokenAt(index + 1);
    return next.Kind == JavaTokenKind.Keyword && (next.Text is "class" or "interface" || _modifierKeywords.Contains(next.Text))
      || this.Is(index + 1, "@") || this.NonSealedAt(index + 1);
  }

  /// <summary><c>non-sealed</c>: three tokens that touch.</summary>
  private bool NonSealedAt(int index)
    => this.IsName(index, "non") && this.Is(index + 1, "-") && this.TokenAt(index + 1).Glued && this.IsName(index + 2, "sealed") && this.TokenAt(index + 2).Glued;

  private bool RecordAt(int index) => this.IsName(index, "record") && this.IsName(index + 1);

  private bool TypeKeywordAt(int index)
    => this.Is(index, "class") || this.Is(index, "interface") || this.Is(index, "enum") || this.Is(index, "@") && this.Is(index + 1, "interface") || this.RecordAt(index);

  private bool module_ahead() {
    var index = this.SkipAnnotations(this.Mark);
    if (this.IsName(index, "open"))
      ++index;

    return this.IsName(index, "module") && this.IsName(index + 1);
  }

  private bool type_declaration_ahead() => this.TypeKeywordAt(this.SkipModifiers(this.Mark, _modifierKeywords));

  private bool type_keyword_ahead() => this.TypeKeywordAt(this.Mark);

  private bool record_ahead() => this.RecordAt(this.Mark);

  private bool sealed_ahead() => this.SealedAt(this.Mark);

  private bool non_sealed_ahead() => this.NonSealedAt(this.Mark);

  private bool static_initializer_ahead() => this.Is(this.Mark, "static") && this.Is(this.Mark + 1, "{");

  private bool constructor_ahead() => this.IsName(this.Mark) && this.Is(this.Mark + 1, "(");

  private bool compact_constructor_ahead() => this.IsName(this.Mark) && this.Is(this.Mark + 1, "{");

  private bool element_pair_ahead() => this.IsName(this.Mark) && this.Is(this.Mark + 1, "=");

  private bool local_class_ahead() {
    var index = this.SkipModifiers(this.Mark, _localModifierKeywords);
    return this.TypeKeywordAt(index);
  }

  /// <summary>A local variable declaration: modifiers, a type and a name; never one of the type <c>yield</c>, which starts a yield statement.</summary>
  private bool local_variable_ahead() {
    var start = this.SkipVariableModifiers(this.Mark);
    var end = this.ScanType(start);
    return end > 0 && this.IsName(end) && !(end == start + 1 && this.IsName(start, "yield"));
  }

  private bool enhanced_for_ahead() {
    var end = this.ScanType(this.SkipVariableModifiers(this.Mark));
    return end > 0 && this.IsName(end) && this.Is(end + 1, ":");
  }

  /// <summary>
  /// <c>yield</c> as a statement: before what starts an expression, never before an assignment, a
  /// selector or the end of the statement; before <c>++</c> or <c>--</c> only where no semicolon follows them.
  /// </summary>
  private bool yield_ahead() {
    if (!this.IsName(this.Mark, "yield"))
      return false;

    var next = this.TokenAt(this.Mark + 1);
    return next.Kind switch {
      JavaTokenKind.Identifier or JavaTokenKind.Integer or JavaTokenKind.Float or JavaTokenKind.Character or JavaTokenKind.String
        or JavaTokenKind.TextBlock or JavaTokenKind.Template => true,
      JavaTokenKind.Keyword => _operandKeywords.Contains(next.Text),
      JavaTokenKind.Symbol => next.Text is "(" or "!" or "~" or "+" or "-" || next.Text is "++" or "--" && !this.Is(this.Mark + 2, ";"),
      _ => false
    };
  }

  private bool label_ahead() => this.IsName(this.Mark) && this.Is(this.Mark + 1, ":");

  /// <summary>The index of the <c>&lt;</c> where a statement starts as a parameterized type that no name follows - javac's reading of <c>f&lt;g&gt;(x)</c> - or -1.</summary>
  private int GenericStatementAngle() {
    var index = this.Mark;
    if (!this.IsName(index))
      return -1;

    for (++index; this.Is(index, ".") && this.IsName(index + 1); index += 2) {
    }

    if (!this.Is(index, "<"))
      return -1;

    var end = this.ScanTypeArguments(index);
    return end > 0 && !this.IsName(end) && !this.Is(end, "::") && !this.Is(end, ".") && !this.Is(end, "[") ? index : -1;
  }

  private bool generic_statement_ahead() => this.GenericStatementAngle() >= 0;

  private bool primitive_statement_ahead() {
    if (!(this.Peek().Kind == JavaTokenKind.Keyword && _primitives.Contains(this.Peek().Text)))
      return false;

    var end = this.ScanType(this.Mark);
    return !this.IsName(end) && !this.Is(end, ".") && !this.Is(end, "::");
  }

  /// <summary>A pattern: modifiers, a type and a name, or a type and the parenthesis of a record pattern.</summary>
  private bool pattern_ahead() {
    var start = this.SkipVariableModifiers(this.Mark);
    var end = this.ScanType(start);
    return end > 0 && (this.IsName(end) || this.Is(end, "(") && this.IsName(this.SkipAnnotations(start)));
  }

  /// <summary>A record pattern: a class type and a parenthesis, which release 17 refuses at the parenthesis, where javac does.</summary>
  private bool record_pattern_ahead() {
    var end = this.ScanType(this.Mark);
    if (!(end > 0 && this.Is(end, "(") && this.IsName(this.SkipAnnotations(this.Mark))))
      return false;

    if (this._release < 21)
      throw this.Error(this.TokenAt(end).At, $"record patterns are not supported in release {this._release}");

    return true;
  }

  private bool unnamed_pattern_ahead() => this.IsName(this.Mark, "_") && (this.Is(this.Mark + 1, ",") || this.Is(this.Mark + 1, ")"));

  /// <summary>
  /// javac's reading of a <c>&lt;</c> after a name at the start of a statement: the type arguments of
  /// a type where the angles close, where a name follows a name, a <c>&gt;</c> or a <c>]</c>, an
  /// expression where any other token comes first or where a run of <c>&gt;</c> closes more angles than are open.
  /// </summary>
  private bool GenericTypeAt(int index) {
    var depth = 0;
    for (var at = index; ; ++at) {
      var token = this.TokenAt(at);
      if (this.Is(at, "<"))
        ++depth;
      else if (this.Is(at, ">")) {
        var run = 1;
        while (this.Is(at + run, ">") && this.TokenAt(at + run).Glued)
          ++run;

        depth -= run;
        at += run - 1;
        if (depth <= 0)
          return depth == 0;
      } else if (token.Kind == JavaTokenKind.Identifier) {
        if (this.IsName(at - 1) || this.Is(at - 1, ">") || this.Is(at - 1, "]"))
          return true;
      } else if (!(token.Text is "." or "," or "?" or "[" or "]" or "@" or "extends" or "super" || _primitives.Contains(token.Text)))
        return false;
    }
  }

  /// <summary>A local variable declaration whose type javac commits to and that does not scan as one: its error is the type's (<c>List&lt;String list;</c>).</summary>
  private bool generic_declaration_ahead() {
    var index = this.Mark;
    if (!this.IsName(index))
      return false;

    for (++index; this.Is(index, ".") && this.IsName(index + 1); index += 2) {
    }

    return this.Is(index, "<") && this.GenericTypeAt(index) && this.ScanType(this.Mark) < 0;
  }

  /// <summary>The body of an anonymous class or enum constant, which enters a type without a name.</summary>
  private bool anonymous_body_ahead() {
    if (!this.Is(this.Mark, "{"))
      return false;

    this._types.Push(("", null));
    return true;
  }

  private bool lambda_ahead()
    => this.IsName(this.Mark) && this.Is(this.Mark + 1, "->")
      || this.Is(this.Mark, "(") && this.SkipBalanced(this.Mark) is var end and > 0 && this.Is(end, "->");

  private bool implicit_parameter_ahead() => this.IsName(this.Mark) && (this.Is(this.Mark + 1, ",") || this.Is(this.Mark + 1, ")"));

  /// <summary>
  /// A cast (§15.16), as javac tells it from a parenthesized expression: a primitive type in
  /// parentheses always; a reference type, or an intersection of them, where what follows the
  /// parenthesis starts an operand other than with a sign - a name, a literal, a parenthesis, <c>!</c>,
  /// <c>~</c> or one of the keywords of an operand.
  /// </summary>
  private bool cast_ahead() {
    if (!this.Is(this.Mark, "("))
      return false;

    var start = this.SkipAnnotations(this.Mark + 1);
    var end = this.ScanType(start);
    if (end < 0)
      return false;

    var primitive = this.TokenAt(start).Kind == JavaTokenKind.Keyword;
    if (primitive && this.Is(end, ")"))
      return true;

    while (end > 0 && this.Is(end, "&"))
      end = this.ScanType(end + 1);

    if (end < 0 || !this.Is(end, ")"))
      return false;

    var next = this.TokenAt(end + 1);
    return next.Kind switch {
      JavaTokenKind.Identifier or JavaTokenKind.Integer or JavaTokenKind.Float or JavaTokenKind.Character or JavaTokenKind.String
        or JavaTokenKind.TextBlock or JavaTokenKind.Template => true,
      JavaTokenKind.Keyword => _operandKeywords.Contains(next.Text),
      _ => next.Text is "(" or "!" or "~"
    };
  }

  /// <summary>A class literal of a type a selector cannot reach: a primitive type or <c>void</c>, or a type with dimensions, then <c>.class</c>.</summary>
  private bool class_literal_ahead() {
    var token = this.Peek();
    int end;
    if (token.Kind == JavaTokenKind.Keyword && (_primitives.Contains(token.Text) || token.Text == "void"))
      end = this.ScanDims(this.Mark + 1);
    else {
      end = this.ScanType(this.Mark);
      if (end < 0 || !this.Is(end - 1, "]"))
        return false;
    }

    return this.Is(end, ".") && this.Is(end + 1, "class");
  }

  /// <summary>A method reference on a type a selector cannot reach: a primitive, parameterized or array type, then <c>::</c>.</summary>
  private bool type_reference_ahead() {
    var end = this.ScanType(this.Mark);
    if (end < 0 || !this.Is(end, "::"))
      return false;

    for (var index = this.Mark; index < end; ++index)
      if (this.Is(index, "<") || this.Is(index, "[") || this.TokenAt(index).Kind == JavaTokenKind.Keyword)
        return true;

    return false;
  }

  // ---------------------------------------------------------------------------------------------
  // The errors, where javac reports them

  /// <summary>A syntax error at a place.</summary>
  private JavaSyntaxException Error(JavaPosition at, string message) => new(message, at);

  /// <summary>A construct of valid Java the grammar does not read.</summary>
  private JavaSyntaxException Outside(JavaToken at, string construct) => new(construct + " is outside the Java the grammar reads", at.At, outsideSubset: true);

  /// <summary>The lexical error of an error token, at the place javac reports it.</summary>
  private static JavaSyntaxException Lexical(JavaToken token) => new(token.Text, token.ErrorAt);

  /// <summary>Where javac reports what is missing after a token: at the end of the token before.</summary>
  /// <remarks>Nothing is missing before the first token: every rule that can miss something reads a token first.</remarks>
  private JavaPosition AfterPrevious => this.TokenAt(Math.Max(this.Mark - 1, 0)).EndAt;

  private JavaSyntaxException ExpectedAfterPrevious(string what) => this.Error(this.AfterPrevious, what + " expected");

  /// <summary>What javac misses after <c>new</c> and its annotations: the arguments or dimensions after a type, else the type's name.</summary>
  private JavaSyntaxException CreatorError() {
    var index = this.SkipAnnotations(this.Mark);
    var token = this.TokenAt(index);
    var what = token.Kind == JavaTokenKind.Identifier || _primitives.Contains(token.Text) ? "'(' or '['" : "<identifier>";
    return this.Error(this.TokenAt(index - 1).EndAt, what + " expected");
  }

  /// <summary>The error a forced item raises when what fails is the end, or an error token: javac's at the end of the file, or the lexer's.</summary>
  private JavaSyntaxException? AtEndOrError() => this.Peek().Kind switch {
    JavaTokenKind.Error => Lexical(this.Peek()),
    JavaTokenKind.End => this.Error(this.AfterPrevious, "reached end of file while parsing"),
    _ => null
  };

  /// <inheritdoc/>
  protected override Exception ForcedTokenMissing(string expected) => this.AtEndOrError() ?? this.ExpectedAfterPrevious($"'{expected}'");

  /// <summary>A construct that must follow, in javac's words for the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => this.AtEndOrError() ?? expected switch {
    "Identifier" or "TypeIdentifier" or "TypeName" or "VariableDeclarator" or "QualifiedName" or "PermittedType" or "ParameterName" or "CatchType" or "PatternName"
      or "ReferenceName" or "CreatedType" => this.ExpectedAfterPrevious("<identifier>"),
    "Type" or "Member" or "GenericMember" or "TypeArgument" or "InstanceofTarget" => this.Error(this.Peek().At, "illegal start of type"),
    "ClassBody" or "Block" or "EnumBody" or "SwitchStatementBlock" or "SwitchExpressionBlock" => this.ExpectedAfterPrevious("'{'"),
    "RecordHeader" or "ParExpression" or "Arguments" => this.ExpectedAfterPrevious("'('"),
    "MethodBody" => this.ExpectedAfterPrevious("';'"),
    "ArrayCreatorRest" => this.ExpectedAfterPrevious("'['"),
    "SuperRest" => this.ExpectedAfterPrevious("'.'"),
    "StatementCaseRest" or "ExpressionCaseRest" => this.ExpectedAfterPrevious("':' or '->'"),
    "Creator" => this.CreatorError(),
    "ArrayInitializerAfterDims" => this.Error(this.Peek().At, "array dimension missing"),
    "EnumConstant" => this.Error(this.Peek().At, "enum constant expected"),
    "SwitchLabel" => this.Error(this.Peek().At, "case, default, or '}' expected"),
    "TypeArgumentsClose" => this.Error(this.Peek().At, "'>' or ',' expected"),
    "UnitEnd" => this.TopLevelError(),
    _ => this.Error(this.Peek().At, "illegal start of expression")
  };

  /// <summary>What javac says of a token that starts no declaration of the file: release 21 reads a method or field there as the start of an unnamed class, a preview feature.</summary>
  private JavaSyntaxException TopLevelError() {
    var start = this.SkipModifiers(this.Mark, _modifierKeywords);
    var type = this.Is(start, "void") ? start + 1 : this.ScanType(start);
    var at = this.TokenAt(start).At;
    return this._release >= 21 && type > 0 && this.IsName(type)
      ? this.Error(at, "unnamed classes are a preview feature and are disabled by default")
      : this.Error(at, "class, interface, enum, or record expected");
  }

  /// <inheritdoc/>
  protected override Exception UnexplainedError(int lastFetched) {
    var token = this.TokenAt(this.FarthestFailure);
    return token.Kind == JavaTokenKind.Error ? Lexical(token) : this.Error(token.At, "illegal start of expression");
  }

  /// <inheritdoc/>
  protected override Exception NestingExceeded() => new JavaSyntaxException($"nesting deeper than {MaxNesting} rules", this.Peek().At, outsideSubset: true);

  private JavaSyntaxException Template(JavaToken token) => this.Error(token.At, "string templates are a preview feature and are disabled by default");

  /// <summary>An unnamed component of a record pattern, <c>_</c>: a preview feature of release 21, which javac refuses at the token after it; release 17 refused the record pattern before.</summary>
  private JavaSyntaxException Unnamed() => this.Error(this.Peek().At, "unnamed variables are a preview feature and are disabled by default");

  private static JavaSyntaxException Underscore(JavaToken token) => new("as of release 9, '_' is a keyword, and may not be used as an identifier", token.At);

  /// <summary>A primitive type as a statement: javac points at the tree of the type, which for an array type is its first bracket.</summary>
  private JavaSyntaxException PrimitiveNotAStatement() => this.Error(this.TokenAt(this.Is(this.Mark + 1, "[") ? this.Mark + 1 : this.Mark).At, "not a statement");

  private JavaSyntaxException NotAStatementAtAngle() => this.Error(this.TokenAt(this.GenericStatementAngle()).At, "not a statement");

  private JavaSyntaxException ClassNotAllowed(JavaToken at) => this.Error(at.At, "class, interface or enum declaration not allowed here");

  private JavaSyntaxException VariableNotAllowed(JavaNode declaration)
    => this.Error(declaration.Children.First(child => child.Kind == JavaKind.Variable).At, "variable declaration not allowed here");

  // ---------------------------------------------------------------------------------------------
  // The checks of javac's parser

  private JavaToken Identifier(JavaToken name) => name.Text == "_" ? throw Underscore(name) : name;

  /// <summary>The name of a type: never one of the restricted identifiers (§3.9).</summary>
  private JavaToken TypeIdentifier(JavaToken name) => name.Text switch {
    "var" or "yield" or "record" or "sealed" or "permits" => throw this.Error(name.At, $"'{name.Text}' not allowed here"),
    _ => this.Identifier(name)
  };

  /// <summary>The name a type pattern binds: javac refuses <c>_</c> there at the name itself, in either release.</summary>
  private JavaToken PatternName(JavaToken name) => name.Text != "_" ? name
    : this._release >= 21 ? throw this.Error(name.At, "unnamed variables are a preview feature and are disabled by default") : throw Underscore(name);

  private JavaNode Modifiers(JavaToken at, List<JavaNode> modifiers) {
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var modifier in modifiers)
      if (modifier.Kind == JavaKind.Modifier && !seen.Add(modifier.Text!))
        throw this.Error(modifier.At, "repeated modifier");

    this._sealed = seen.Contains("sealed");
    return this.Make(JavaKind.Modifiers, at, null, modifiers);
  }

  /// <summary>Enters the type declaration whose name was just read, after its keyword.</summary>
  private JavaToken Enter(JavaToken name) {
    this._types.Push((this.TokenAt(this.Mark - 2).Text, name.Text));
    return name;
  }

  /// <summary>Leaves the type declaration or anonymous body just read.</summary>
  private JavaNode Leave(JavaNode node) {
    this._types.Pop();
    return node;
  }

  /// <summary>The name of a constructor, which is that of its class (§8.8): a method without a return type is javac's error at its name.</summary>
  private JavaToken ConstructorName(JavaToken name)
    => this._types.Peek().Name == name.Text ? name : throw this.Error(name.At, "invalid method declaration; return type required");

  /// <summary>A <c>permits</c> clause, of a sealed type only (§8.1.6).</summary>
  private JavaNode Permits(JavaToken at, List<JavaNode> types)
    => this._sealed ? this.Make(JavaKind.Permits, at, null, types) : throw this.Error(at.At, "invalid permits clause (the type is not sealed)");

  /// <summary>An instance initializer, which a record may not declare (§8.10.2).</summary>
  private JavaNode Initializer(JavaNode block)
    => this._types.Peek().Keyword == "record" ? throw this.Error(block.At, "instance initializers not allowed in records") : this.Make(JavaKind.Initializer, block.At, null, block);

  /// <summary>A member of a body with its modifiers; a field of a record is static (§8.10.2).</summary>
  private JavaNode BodyMember(JavaNode member, JavaNode modifiers) {
    if (member.Kind == JavaKind.Field && this._types.Peek().Keyword == "record" && !modifiers.Children.Any(modifier => modifier is { Kind: JavaKind.Modifier, Text: "static" }))
      throw this.Error(member.Children[1].At, "record cannot declare instance fields");

    return Declared(member, modifiers);
  }

  /// <summary>Where javac points at a method reference on a type: the type arguments of a parameterized type, else the type.</summary>
  private static JavaPosition ReferenceAt(JavaNode type)
    => type.Children.FirstOrDefault(child => child.Kind == JavaKind.TypeArguments)?.At ?? type.At;

  /// <summary>An expression as a statement: an assignment, an increment or decrement, a method call or a class instance creation (§14.8); anything else is not one, at javac's place.</summary>
  private JavaNode StatementExpression(JavaNode expression, JavaToken? start) => expression switch {
    { Kind: JavaKind.Assignment or JavaKind.Postfix or JavaKind.MethodCall or JavaKind.NewClass } => expression,
    { Kind: JavaKind.Unary, Text: "++" or "--" } => expression,
    _ => throw this.Error(start is null ? expression.At : this.NotAStatementAt(expression, start), "not a statement")
  };

  /// <summary>
  /// Where javac reports an expression that is no statement: at the <c>&lt;</c> where the statement
  /// starts as a name and an angle, unless a bracket follows the angles; at its start for a method
  /// reference; at the expression's own place otherwise.
  /// </summary>
  private JavaPosition NotAStatementAt(JavaNode expression, JavaToken start) {
    var index = this.Mark;
    while (this.TokenAt(index).At != start.At)
      --index;

    var angle = index + 1;
    while (this.Is(angle, ".") && this.IsName(angle + 1))
      angle += 2;

    if (this.IsName(index) && this.Is(angle, "<") && this.ScanTypeArguments(angle) is var end && !(end > 0 && this.Is(end, "[")))
      return this.TokenAt(angle).At;

    return expression.Kind == JavaKind.MethodReference ? start.At : expression.At;
  }

  /// <summary>
  /// A local class with its modifiers, never <c>sealed</c> or <c>non-sealed</c> (§14.3): javac's parser
  /// refuses either modifier where it starts the statement, and leaves one after another modifier to
  /// the compiler's later phases.
  /// </summary>
  private JavaNode LocalClass(JavaNode declaration, JavaNode modifiers)
    => modifiers.Children.FirstOrDefault() is { Kind: JavaKind.Modifier, Text: "sealed" or "non-sealed" } sealedModifier
      ? throw this.Error(sealedModifier.At, "sealed or non-sealed local classes are not allowed")
      : Declared(declaration, modifiers);

  /// <summary>A local variable declaration; <c>var</c> declares one variable of no array type.</summary>
  private JavaNode LocalVariable(JavaNode modifiers, JavaNode type, JavaNode first, List<JavaNode> rest) {
    var element = type.Kind == JavaKind.ArrayType ? Element(type) : type;
    if (element is { Kind: JavaKind.ClassType, Text: "var", Children.Count: 0 }) {
      if (type.Kind == JavaKind.ArrayType || first.Text!.EndsWith(']') || rest.Any(variable => variable.Text!.EndsWith(']')))
        throw this.Error(element.At, "'var' is not allowed as an element type of an array");

      if (rest.Count > 0)
        throw this.Error(element.At, "'var' is not allowed in a compound declaration");
    }

    return this.Make(JavaKind.LocalVariable, modifiers.Children.Count > 0 ? modifiers.At : type.At, null, [modifiers, type, first, .. rest]);
  }

  private static JavaNode Element(JavaNode type) => type.Kind == JavaKind.ArrayType ? Element(type.Children[0]) : type;

  private JavaNode Try(JavaToken at, JavaNode? resources, JavaNode block, List<JavaNode> catches, JavaNode? @finally)
    => resources is null && catches.Count == 0 && @finally is null
      ? throw this.Error(at.At, "'try' without 'catch', 'finally' or resource declarations")
      : this.Make(JavaKind.Try, at, null, [resources, block, .. catches, @finally]);

  /// <summary>A pattern in a switch label, <c>case null</c> or a guard, which release 17 refuses where it stands.</summary>
  private JavaNode PatternFeature(JavaPosition at, JavaNode node)
    => this._release < 21 ? throw this.Error(at, $"patterns in switch statements are not supported in release {this._release}") : node;

  /// <summary>The parameters of a lambda: all of them named alone, all with <c>var</c>, or all with their types (§15.27.1).</summary>
  private JavaNode LambdaParameters(JavaToken at, List<JavaNode> parameters) {
    static int KindOf(JavaNode parameter) => parameter.Children.Count == 0 ? 0 : parameter.Children[1] is { Kind: JavaKind.ClassType, Text: "var" } ? 1 : 2;

    if (parameters.Select(KindOf).Distinct().Count() > 1)
      throw this.Error(at.At, "invalid lambda parameter declaration");

    return this.Make(JavaKind.Parameters, at, null, parameters);
  }

  /// <summary>An integer literal (§3.10.1), negated where a minus stands before it: in range of its type, 2^31 and 2^63 only negated, as javac's parser checks.</summary>
  private JavaNode IntegerLiteral(JavaToken literal, JavaToken? minus) {
    var text = literal.Text.Replace("_", "", StringComparison.Ordinal);
    var isLong = text[^1] is 'l' or 'L';
    if (isLong)
      text = text[..^1];

    var (radix, digits) = text.Length > 1 && text[0] == '0'
      ? char.ToLowerInvariant(text[1]) switch { 'x' => (16, text[2..]), 'b' => (2, text[2..]), _ => (8, text[1..]) }
      : (10, text);
    var value = BigInteger.Zero;
    foreach (var digit in digits)
      value = value * radix + Convert.ToInt32(digit.ToString(), 16);

    var bits = isLong ? 64 : 32;
    var limit = radix == 10 ? (BigInteger.One << (bits - 1)) - (minus is null ? 1 : 0) : (BigInteger.One << bits) - 1;
    if (value > limit)
      throw this.Error(literal.At, "integer number too large");

    return minus is null ? this.Make(JavaKind.Literal, literal, literal.Text) : this.Make(JavaKind.Literal, minus, "-" + literal.Text);
  }

  /// <summary>A floating-point literal (§3.10.2): not rounding to infinity, nor to zero from digits that are not all zero.</summary>
  private JavaNode FloatLiteral(JavaToken literal) {
    var text = literal.Text.Replace("_", "", StringComparison.Ordinal);
    var isFloat = text[^1] is 'f' or 'F';
    if (text[^1] is 'f' or 'F' or 'd' or 'D')
      text = text[..^1];

    var hex = text.Length > 1 && char.ToLowerInvariant(text[1]) == 'x';
    var mantissa = hex ? text[2..text.IndexOfAny(['p', 'P'])] : text.Split('e', 'E')[0];
    var value = hex ? HexValue(text) : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    if (isFloat)
      value = (float)value;

    if (double.IsInfinity(value))
      throw this.Error(literal.At, "floating-point number too large");

    if (value == 0 && mantissa.Any(digit => Uri.IsHexDigit(digit) && digit != '0'))
      throw this.Error(literal.At, "floating-point number too small");

    return this.Make(JavaKind.Literal, literal, literal.Text);
  }

  /// <summary>The value of a hexadecimal floating-point literal without its suffix: the digits before and after the point, scaled by the binary exponent.</summary>
  private static double HexValue(string text) {
    var exponentAt = text.IndexOfAny(['p', 'P']);
    var digits = text[2..exponentAt];
    var point = digits.IndexOf('.', StringComparison.Ordinal);
    var fraction = point < 0 ? 0 : digits.Length - point - 1;
    var value = BigInteger.Zero;
    foreach (var digit in digits.Replace(".", "", StringComparison.Ordinal))
      value = value * 16 + Convert.ToInt32(digit.ToString(), 16);

    var exponent = int.Parse(text[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) - 4 * fraction;
    if (value.IsZero)
      return 0;

    // Keep 64 significant bits of the digits, so that the double holds them and the scale is exact.
    var excess = Math.Max(0, (int)value.GetBitLength() - 64);
    return Math.ScaleB((double)(value >> excess), exponent + excess);
  }

  // ---------------------------------------------------------------------------------------------
  // The helpers of the actions

  /// <summary>The parts of a field after its type and first name: the dimensions and initializer of the first variable, and the others.</summary>
  private sealed record FieldTail(List<JavaToken> Dims, JavaNode? Initializer, List<JavaNode> Rest);

  /// <summary>The parts of a method after its name.</summary>
  private sealed record MethodTail(JavaNode Parameters, List<JavaToken> Dims, JavaNode? Throws, JavaNode? Default, JavaNode Body);

  /// <summary>A segment of a class type after a dot.</summary>
  private sealed record Segment(List<JavaNode> Annotations, JavaToken Name, JavaNode? Arguments);

  /// <summary>An operator and its right operand, folded from the left.</summary>
  private sealed record Tail(JavaToken Operator, JavaNode Operand);

  /// <summary>The parts of a conditional after its condition.</summary>
  private sealed record ConditionalParts(JavaToken Question, JavaNode Then, JavaNode Else);

  /// <summary>A selector after a primary: the node it makes, its receiver the first child.</summary>
  private sealed record Suffix(JavaKind Kind, JavaPosition At, string? Text, List<JavaNode?> Children);

  /// <summary>What follows the labels of a case: the arrow or colon and the body.</summary>
  private sealed record CaseTail(JavaToken Arrow, List<JavaNode> Body);

  private JavaNode Make(JavaKind kind, JavaToken at, string? text, IEnumerable<JavaNode?>? children = null) => this.Make(kind, at.At, text, children);

  private JavaNode Make(JavaKind kind, JavaToken at, string? text, JavaNode? child) => this.Make(kind, at.At, text, [child]);

  private JavaNode Make(JavaKind kind, JavaPosition at, string? text, JavaNode? child) => this.Make(kind, at, text, [child]);

  private JavaNode Make(JavaKind kind, JavaPosition at, string? text, IEnumerable<JavaNode?>? children)
    => new(kind, at, text, children is null ? [] : [.. children.OfType<JavaNode>()]);

  private static string Dotted(JavaToken first, List<JavaToken> rest)
    => rest.Count == 0 ? first.Text : first.Text + "." + string.Join(".", rest.Select(token => token.Text));

  private JavaNode Import(JavaToken at, JavaToken? isStatic, JavaToken first, List<JavaToken> rest, object? onDemand)
    => this.Make(JavaKind.Import, at, (isStatic is null ? "" : "static ") + Dotted(first, rest) + (onDemand is null ? "" : ".*"));

  private static JavaNode Declared(JavaNode declaration, JavaNode modifiers) => declaration with { Children = [modifiers, .. declaration.Children] };

  private static JavaNode WithTypeParameters(JavaNode declaration, JavaNode parameters) => declaration with { Children = [parameters, .. declaration.Children] };

  private static JavaNode Variable(JavaToken name, List<JavaToken> dims, JavaNode? initializer)
    => new(JavaKind.Variable, name.At, name.Text + string.Concat(Enumerable.Repeat("[]", dims.Count)), initializer is null ? [] : [initializer]);

  private JavaNode Method(JavaNode type, JavaToken name, MethodTail tail)
    => this.Make(JavaKind.Method, name, name.Text, [ArrayOf(type, tail.Dims), tail.Parameters, tail.Throws, tail.Default, tail.Body]);

  /// <summary>A field or a method, by what followed its type and name.</summary>
  private JavaNode Member(JavaNode type, JavaToken name, object tail) {
    if (tail is MethodTail method)
      return this.Method(type, name, method);

    var field = (FieldTail)tail;
    return this.Make(JavaKind.Field, type.At, null, [type, Variable(name, field.Dims, field.Initializer), .. field.Rest]);
  }

  private static JavaNode Parameter(JavaNode modifiers, JavaNode type, JavaToken? varargs, JavaToken name, List<JavaToken> dims)
    => new(JavaKind.Parameter, name.At, (varargs is null ? "" : "...") + name.Text + string.Concat(Enumerable.Repeat("[]", dims.Count)), [modifiers, type]);

  private static JavaNode Component(JavaNode modifiers, JavaNode type, JavaToken? varargs, JavaToken name)
    => new(JavaKind.RecordComponent, name.At, (varargs is null ? "" : "...") + name.Text, [modifiers, type]);

  private static JavaNode ArrayOf(JavaNode type, List<JavaToken> dims) {
    foreach (var dim in dims)
      type = new(JavaKind.ArrayType, dim.At, null, [type]);

    return type;
  }

  private static JavaNode ClassTypeOf(List<JavaNode> annotations, JavaToken name, JavaNode? arguments, List<Segment> segments) {
    var text = new StringBuilder(name.Text);
    var children = new List<JavaNode>(annotations);
    if (arguments is not null)
      children.Add(arguments);

    foreach (var segment in segments) {
      text.Append('.').Append(segment.Name.Text);
      children.AddRange(segment.Annotations);
      if (segment.Arguments is not null)
        children.Add(segment.Arguments with { Text = segment.Name.Text });
    }

    return new(JavaKind.ClassType, name.At, text.ToString(), children);
  }

  private JavaNode Wildcard(JavaToken at, List<JavaNode> annotations, JavaNode? bound)
    => bound is null ? this.Make(JavaKind.Wildcard, at, "?", annotations) : bound with { At = at.At, Children = [.. annotations, .. bound.Children] };

  private static JavaNode Intersection(JavaNode type, List<JavaNode> bounds)
    => bounds.Count == 0 ? type : new(JavaKind.IntersectionType, type.At, null, [type, .. bounds]);

  private static JavaNode CaseOf(JavaNode labels, CaseTail tail) => new(JavaKind.Case, labels.At, tail.Arrow.Text, [labels, .. tail.Body]);

  /// <summary>The labels of a case: a guard needs a pattern among them (§14.11.1), javac's error at <c>when</c> in either release, and is a feature of release 21.</summary>
  private JavaNode Labels(JavaToken at, JavaNode first, List<JavaNode> rest, JavaNode? guard) {
    if (guard is not null) {
      if (!new[] { first }.Concat(rest).Any(label => label.Kind is JavaKind.TypePattern or JavaKind.RecordPattern))
        throw this.Error(guard.At, "guards are only allowed for case with a pattern");

      this.PatternFeature(guard.At, guard);
    }

    return this.Make(JavaKind.Labels, at, null, [first, .. rest, guard]);
  }

  private JavaNode RecordPattern(JavaNode type, List<JavaNode> components) => this.Make(JavaKind.RecordPattern, type.At, null, [type, .. components]);

  private JavaNode Left(JavaNode left, List<Tail> tails) {
    foreach (var tail in tails)
      left = this.Make(tail.Operator.Text == "instanceof" ? JavaKind.InstanceOf : JavaKind.Binary, tail.Operator, tail.Operator.Text == "instanceof" ? null : tail.Operator.Text, [left, tail.Operand]);

    return left;
  }

  private JavaNode Postfix(JavaNode primary, List<Suffix> suffixes, List<JavaToken> operators) {
    // javac points at a method reference where its qualifier is.
    foreach (var suffix in suffixes)
      primary = this.Make(suffix.Kind, suffix.Kind == JavaKind.MethodReference ? primary.At : suffix.At, suffix.Text, [primary, .. suffix.Children]);

    foreach (var @operator in operators)
      primary = this.Make(JavaKind.Postfix, @operator, @operator.Text, primary);

    return primary;
  }

  private List<JavaNode> EmptyDimensions(JavaToken first, List<JavaToken> more, JavaNode initializer)
    => [this.Make(JavaKind.Dimension, first, null), .. more.Select(dim => this.Make(JavaKind.Dimension, dim, null)), initializer];

  private List<JavaNode> Dimensions(JavaNode first, List<JavaNode> expressions, List<JavaToken> dims)
    => [first, .. expressions, .. dims.Select(dim => this.Make(JavaKind.Dimension, dim, null))];

}
