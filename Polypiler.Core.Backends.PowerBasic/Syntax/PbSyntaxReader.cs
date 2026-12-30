using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Printing;

namespace Polypiler.Core.Backends.PowerBasic.Syntax;

/// <summary>
/// Reads the PowerBASIC that <see cref="PbPrinter"/> writes back into the syntax tree: procedures and
/// the statements and expressions of their bodies, one statement per line. It is the parser of the
/// backend's own helpers and the check that a printed tree reads back as itself; it is no PowerBASIC
/// frontend and reads nothing the printer does not write.
/// </summary>
public static class PbSyntaxReader {

  /// <summary>Reads the procedures of a text.</summary>
  /// <param name="text">The text: procedures separated by blank lines.</param>
  /// <returns>The procedures, in order.</returns>
  /// <exception cref="FormatException">The text is not what the printer writes; the message names the line.</exception>
  public static IReadOnlyList<PbProcedure> Procedures(string text) => [.. Declarations(text).Select(declaration => declaration as PbProcedure ?? throw new FormatException($"expected FUNCTION or SUB, found the type '{((PbRecord)declaration).Name}'"))];

  /// <summary>Reads the types and procedures of a text.</summary>
  /// <param name="text">The text: <c>TYPE</c>, <c>UNION</c>, <c>FUNCTION</c> and <c>SUB</c> blocks separated by blank lines.</param>
  /// <returns>The declarations, in order.</returns>
  /// <exception cref="FormatException">The text is not what the printer writes; the message names the line.</exception>
  public static IReadOnlyList<PbDeclaration> Declarations(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = Lines(text);
    var position = 0;
    var declarations = new List<PbDeclaration>();
    while (position < lines.Count) {
      if (lines[position].Length == 0) {
        ++position;
        continue;
      }

      declarations.Add(OpensRecord(lines[position]) ? Record(lines, ref position) : Procedure(lines, ref position));
    }

    return declarations;
  }

  /// <summary>Reads a module as <see cref="PbPrinter.Print(PbModule)"/> writes it: the header comment, the metastatements, the <c>DECLARE</c> lines, which the procedures imply, and the declarations.</summary>
  /// <param name="name">The module's name, which the text does not hold.</param>
  /// <param name="text">The text.</param>
  /// <returns>The module.</returns>
  /// <exception cref="FormatException">The text is not what the printer writes; the message names the line.</exception>
  public static PbModule Module(string name, string text) {
    ArgumentNullException.ThrowIfNull(name);
    ArgumentNullException.ThrowIfNull(text);
    var lines = Lines(text);
    var position = 0;
    var header = new List<string>();
    while (position < lines.Count && lines[position].StartsWith('\''))
      header.Add(lines[position++][1..].TrimStart());

    var declarations = new List<PbDeclaration>();
    var blanks = 0;
    while (position < lines.Count) {
      var line = lines[position];
      if (line.Length == 0) {
        ++blanks;
        ++position;
        continue;
      }

      var leading = blanks == 0 ? PbTrivia.None : new PbTrivia(blanks, []);
      blanks = 0;
      if (line.StartsWith('$')) {
        declarations.Add(new PbMeta(line) { Leading = leading });
        ++position;
      } else if (Starts(line, "DECLARE")) {
        ++position;
      } else if (Starts(line, "DATA")) {
        declarations.Add(new PbData([.. line["DATA ".Length..].Split(',').Select(item => item.Trim())]) { Leading = leading });
        ++position;
      } else if (Starts(line, "DIM")) {
        declarations.Add(new PbShared(Shared(lines, position)) { Leading = leading });
        ++position;
      } else if (OpensRecord(line)) {
        declarations.Add(Record(lines, ref position) with { Leading = leading });
      } else {
        declarations.Add(Procedure(lines, ref position) with { Leading = leading });
      }
    }

    return new PbModule(name, header, declarations);
  }

  /// <summary>The variable of <c>DIM name AS SHARED type</c> or <c>DIM name() AS SHARED type</c>.</summary>
  private static PbVariable Shared(List<string> lines, int position) {
    var tokens = new Tokens(lines[position]["DIM ".Length..]);
    var name = tokens.Name();
    var isArray = tokens.Accept("(");
    if (isArray)
      tokens.Expect(")");
    tokens.Expect("AS");
    tokens.Expect("SHARED");
    var type = tokens.Name();
    tokens.End();
    return new PbVariable(name, new(type)) { IsArray = isArray };
  }

  /// <summary>Reads statements, one per line.</summary>
  /// <param name="text">The text.</param>
  /// <returns>The statements.</returns>
  /// <exception cref="FormatException">The text is not what the printer writes.</exception>
  public static IReadOnlyList<PbStatement> Statements(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = Lines(text).Where(line => line.Length > 0).ToList();
    var position = 0;
    return Block(lines, ref position, _ => false);
  }

  /// <summary>Reads an expression.</summary>
  /// <param name="text">The text.</param>
  /// <returns>The expression.</returns>
  /// <exception cref="FormatException">The text is not what the printer writes.</exception>
  public static PbExpression Expression(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var tokens = new Tokens(text);
    var expression = tokens.Expression(0);
    tokens.End();
    return expression;
  }

  private static List<string> Lines(string text) => [.. text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())];

  private static FormatException Error(IReadOnlyList<string> lines, int position, string expected)
    => new($"line {position + 1}: expected {expected}, found '{(position < lines.Count ? lines[position] : "the end")}'");

  /// <summary>Whether a line opens a <c>TYPE</c> or a <c>UNION</c>.</summary>
  private static bool OpensRecord(string line) => Starts(line, "TYPE") || Starts(line, "UNION");

  /// <summary><c>TYPE name</c> or <c>UNION name</c>, a field <c>name AS type</c> per line, then <c>END TYPE</c> or <c>END UNION</c>.</summary>
  private static PbRecord Record(List<string> lines, ref int position) {
    var isUnion = Starts(lines[position], "UNION");
    var kind = isUnion ? "UNION" : "TYPE";
    var tokens = new Tokens(After(lines[position], kind));
    var name = tokens.Name();
    tokens.End();
    ++position;
    var fields = new List<PbVariable>();
    while (position < lines.Count && lines[position] != "END " + kind && !string.IsNullOrWhiteSpace(lines[position])) {
      var field = new Tokens(lines[position]);
      var fieldName = field.Name();
      field.Expect("AS");
      fields.Add(new PbVariable(fieldName, new(field.Name())));
      field.End();
      ++position;
    }

    if (position >= lines.Count || lines[position] != "END " + kind)
      throw Error(lines, position, "END " + kind);

    ++position;
    return new PbRecord(name, isUnion, fields);
  }

  private static PbProcedure Procedure(List<string> lines, ref int position) {
    var header = lines[position];
    var kind = header.StartsWith("FUNCTION ", StringComparison.Ordinal) ? "FUNCTION" : header.StartsWith("SUB ", StringComparison.Ordinal) ? "SUB" : throw Error(lines, position, "FUNCTION or SUB");
    var tokens = new Tokens(header[(kind.Length + 1)..]);
    var name = tokens.Name();
    tokens.Expect("(");
    var parameters = new List<PbParameter>();
    while (!tokens.Accept(")")) {
      if (parameters.Count > 0)
        tokens.Expect(",");
      var byVal = tokens.Accept("BYVAL");
      var parameterName = tokens.Name();
      var isArray = tokens.Accept("(");
      if (isArray)
        tokens.Expect(")");
      tokens.Expect("AS");
      parameters.Add(new(byVal, parameterName, new(tokens.Name())) { IsArray = isArray });
    }

    // a type with no suffix (a QWORD) is named after the parameters
    var returns = kind == "FUNCTION" && tokens.Accept("AS") ? tokens.Name() : null;
    tokens.End();
    ++position;
    var body = Block(lines, ref position, line => line == "END " + kind);
    if (position >= lines.Count || lines[position] != "END " + kind)
      throw Error(lines, position, "END " + kind);

    ++position;
    return new PbProcedure(name, parameters, kind == "FUNCTION" ? new PbTypeName(returns ?? TypeOfSuffix(name)) : null, body);
  }

  /// <summary>The type a function's name says by its suffix.</summary>
  private static string TypeOfSuffix(string name) {
    foreach (var (suffix, type) in new[] { ("???", "DWORD"), ("??", "WORD"), ("?", "BYTE"), ("&&", "QUAD"), ("&", "LONG"), ("%", "INTEGER"), ("##", "EXT"), ("#", "DOUBLE"), ("!", "SINGLE"), ("$", "STRING") })
      if (name.EndsWith(suffix, StringComparison.Ordinal))
        return type;

    throw new FormatException($"the FUNCTION '{name}' has no type suffix");
  }

  private static List<PbStatement> Block(List<string> lines, ref int position, Func<string, bool> end) {
    var statements = new List<PbStatement>();
    while (position < lines.Count && !end(lines[position]))
      statements.Add(Statement(lines, ref position));
    return statements;
  }

  /// <summary>What follows a statement's keyword and the space after it.</summary>
  private static string After(string line, string word)
    => line.Length > word.Length + 1 ? line[(word.Length + 1)..] : throw new FormatException($"expected an operand after {word}");

  private static bool Starts(string line, string word) => line == word || line.StartsWith(word + " ", StringComparison.Ordinal);

  private static PbStatement Statement(List<string> lines, ref int position) {
    var line = lines[position];
    if (line.EndsWith(':') && line.IndexOf(' ', StringComparison.Ordinal) < 0) {
      ++position;
      return new PbLabel(line[..^1]);
    }

    if (Starts(line, "IF"))
      return If(lines, ref position);
    if (Starts(line, "DO"))
      return Loop(lines, ref position);
    if (Starts(line, "SELECT"))
      return Select(lines, ref position);

    ++position;
    if (Starts(line, "LOCAL") || Starts(line, "STATIC")) {
      var isStatic = Starts(line, "STATIC");
      var tokens = new Tokens(line[(isStatic ? "STATIC" : "LOCAL").Length..]);
      var variables = new List<PbVariable>();
      do {
        var name = tokens.Name();
        var bounds = new List<PbBounds>();
        var isArray = false;
        if (tokens.Accept("(")) {
          isArray = true;
          if (!tokens.Accept(")")) {
            bounds.Add(tokens.Bounds());
            tokens.Expect(")");
          }
        }

        tokens.Expect("AS");
        variables.Add(new(name, new(tokens.Name())) { IsArray = isArray, Bounds = bounds });
      } while (tokens.Accept(","));

      tokens.End();
      return new PbLocal(variables) { IsStatic = isStatic };
    }

    if (Starts(line, "EXIT"))
      return new PbExit(After(line, "EXIT"));
    if (line == "ITERATE")
      return new PbIterate();
    if (Starts(line, "GOTO"))
      return new PbGoTo(After(line, "GOTO"));
    if (Starts(line, "ERROR"))
      return new PbError(Expression(After(line, "ERROR")));
    if (Starts(line, "GOSUB"))
      return new PbGoSub(After(line, "GOSUB"));
    if (line == "RETURN")
      return new PbReturn();
    if (Starts(line, "ON ERROR GOTO"))
      return new PbOnError(After(line, "ON ERROR GOTO"));
    if (Starts(line, "RESUME"))
      return new PbResume(After(line, "RESUME"));
    if (line == "RESTORE")
      return new PbRestore();
    if (Starts(line, "READ"))
      return new PbRead(Expression(After(line, "READ")));
    if (Starts(line, "RANDOMIZE"))
      return new PbRandomize(Expression(After(line, "RANDOMIZE")));
    if (Starts(line, "PRINT")) {
      var printed = After(line, "PRINT");
      return printed.EndsWith(';') ? new PbPrint(Expression(printed[..^1])) { Continues = true } : new PbPrint(Expression(printed));
    }
    if (Starts(line, "CALL")) {
      var tokens = new Tokens(After(line, "CALL"));
      var name = tokens.Name();
      var arguments = tokens.Accept("(") ? tokens.Arguments() : [];
      tokens.End();
      return new PbCallStatement(name, arguments);
    }

    if (Starts(line, "SHIFT")) {
      var tokens = new Tokens(After(line, "SHIFT"));
      var left = tokens.Accept("LEFT");
      if (!left)
        tokens.Expect("RIGHT");
      var target = tokens.Expression(0);
      tokens.Expect(",");
      var count = tokens.Expression(0);
      tokens.End();
      return new PbShift(left, target, count);
    }

    if (Starts(line, "REDIM")) {
      var rest = After(line, "REDIM");
      var preserve = Starts(rest, "PRESERVE");
      var tokens = new Tokens(preserve ? After(rest, "PRESERVE") : rest);
      var target = new PbName(tokens.Name());
      tokens.Expect("(");
      var bounds = tokens.Bounds();
      tokens.Expect(")");
      tokens.End();
      return new PbReDim(target, bounds) { Preserve = preserve };
    }

    var assignment = new Tokens(line);
    var place = assignment.Expression(PbPrinter.Precedence("=") + 1);
    assignment.Expect("=");
    var value = assignment.Expression(0);
    assignment.End();
    return new PbAssign(place, value);
  }

  private static PbIf If(List<string> lines, ref int position) {
    var branches = new List<PbIfBranch>();
    List<PbStatement>? otherwise = null;
    var line = lines[position];
    while (true) {
      var keyword = line.StartsWith("IF ", StringComparison.Ordinal) ? "IF " : "ELSEIF ";
      if (!line.EndsWith(" THEN", StringComparison.Ordinal))
        throw Error(lines, position, "THEN at the end of the line");

      var condition = Expression(line[keyword.Length..^" THEN".Length]);
      ++position;
      var body = Block(lines, ref position, text => Starts(text, "ELSEIF") || text == "ELSE" || text == "END IF");
      branches.Add(new(condition, body));
      if (position >= lines.Count)
        throw Error(lines, position, "END IF");

      line = lines[position];
      if (Starts(line, "ELSEIF"))
        continue;

      if (line == "ELSE") {
        ++position;
        otherwise = Block(lines, ref position, text => text == "END IF");
        if (position >= lines.Count)
          throw Error(lines, position, "END IF");
      }

      ++position;
      return new PbIf(branches, otherwise);
    }
  }

  private static PbLoopTest? Test(string text) {
    if (text.Length == 0)
      return null;

    var until = text.StartsWith(" UNTIL ", StringComparison.Ordinal);
    if (!until && !text.StartsWith(" WHILE ", StringComparison.Ordinal))
      throw new FormatException($"expected WHILE or UNTIL, found '{text.Trim()}'");
    return new(until, Expression(text[" WHILE ".Length..]));
  }

  private static PbDoLoop Loop(List<string> lines, ref int position) {
    var pre = Test(lines[position]["DO".Length..]);
    ++position;
    var body = Block(lines, ref position, text => Starts(text, "LOOP"));
    if (position >= lines.Count)
      throw Error(lines, position, "LOOP");

    var post = Test(lines[position]["LOOP".Length..]);
    ++position;
    return new PbDoLoop(pre, post, body);
  }

  private static PbSelect Select(List<string> lines, ref int position) {
    var value = Expression(lines[position]["SELECT CASE ".Length..]);
    ++position;
    var cases = new List<PbCase>();
    List<PbStatement>? otherwise = null;
    while (position < lines.Count && lines[position] != "END SELECT") {
      var line = lines[position];
      ++position;
      var body = Block(lines, ref position, text => Starts(text, "CASE") || text == "END SELECT");
      if (line == "CASE ELSE") {
        otherwise = body;
        continue;
      }

      var tokens = new Tokens(line["CASE ".Length..]);
      var clauses = tokens.List();
      tokens.End();
      cases.Add(new([.. clauses.Select(clause => new PbCaseClause(clause))], body));
    }

    if (position >= lines.Count)
      throw Error(lines, position, "END SELECT");
    ++position;
    return new PbSelect(value, cases, otherwise);
  }

  /// <summary>The tokens of one line and the expressions they make.</summary>
  private sealed class Tokens {

    private readonly List<string> _tokens = [];
    private int _position;

    public Tokens(string text) {
      var index = 0;
      while (index < text.Length) {
        var c = text[index];
        if (c == ' ') {
          ++index;
          continue;
        }

        var start = index;
        if (c == '"') {
          var close = text.IndexOf('"', index + 1);
          if (close < 0)
            throw new FormatException($"the string at column {index + 1} has no end");
          index = close + 1;
        } else if (char.IsAsciiLetter(c)) {
          while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] == '_'))
            ++index;
          while (index < text.Length && text[index] is '?' or '%' or '&' or '!' or '#' or '$')
            ++index;
        } else if (char.IsAsciiDigit(c) || c == '.' && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]) || c == '&' && index + 1 < text.Length && text[index + 1] == 'H') {
          index += c == '&' ? 2 : 0;
          while (index < text.Length && (char.IsAsciiHexDigit(text[index]) || text[index] == '.' || (text[index] is '+' or '-') && text[index - 1] == 'E' && c != '&'))
            ++index;
          while (index < text.Length && text[index] is '?' or '%' or '&' or '!' or '#')
            ++index;
        } else if (index + 1 < text.Length && (text.Substring(index, 2) is "<>" or "<=" or ">=")) {
          index += 2;
        } else {
          ++index;
        }

        this._tokens.Add(text[start..index]);
      }
    }

    private string? Peek => this._position < this._tokens.Count ? this._tokens[this._position] : null;

    public bool Accept(string token) {
      if (this.Peek != token)
        return false;

      ++this._position;
      return true;
    }

    public void Expect(string token) {
      if (!this.Accept(token))
        throw new FormatException($"expected '{token}', found '{this.Peek ?? "the end"}'");
    }

    public void End() {
      if (this.Peek is { } extra)
        throw new FormatException($"expected the end of the line, found '{extra}'");
    }

    public string Name() {
      var token = this.Peek;
      if (token is null || !char.IsAsciiLetter(token[0]))
        throw new FormatException($"expected a name, found '{token ?? "the end"}'");

      ++this._position;
      return token;
    }

    public PbBounds Bounds() {
      var lower = this.Expression(0);
      this.Expect("TO");
      return new(lower, this.Expression(0));
    }

    /// <summary>Expressions separated by commas.</summary>
    public List<PbExpression> List() {
      var items = new List<PbExpression>();
      do {
        items.Add(this.Expression(0));
      } while (this.Accept(","));
      return items;
    }

    /// <summary>The arguments of a call after its opening parenthesis, and the closing one.</summary>
    public List<PbExpression> Arguments() {
      if (this.Accept(")"))
        return [];

      var arguments = this.List();
      this.Expect(")");
      return arguments;
    }

    public PbExpression Expression(int minimum) {
      var left = this.Prefix();
      while (this.Peek is { } token && PbPrinter.IsBinaryOperator(token) && PbPrinter.Precedence(token) >= minimum) {
        ++this._position;
        var right = this.Expression(PbPrinter.Precedence(token) + 1);
        left = new PbBinary(left, token, right);
      }

      return left;
    }

    private PbExpression Prefix() {
      if (this.Accept("-")) {
        var operand = this.Expression(13);
        return operand switch {
          PbInteger { Hex: false } integer => integer with { Value = -integer.Value },
          PbFloat number => number with { Value = -number.Value },
          _ => new PbUnary("-", operand)
        };
      }

      if (this.Accept("NOT"))
        return new PbUnary("NOT", this.Expression(6));

      PbExpression primary;
      if (this.Accept("(")) {
        primary = this.Expression(0);
        this.Expect(")");
      } else {
        var token = this.Peek ?? throw new FormatException("expected an operand, found the end");
        ++this._position;
        primary = token[0] switch {
          '"' => new PbString(token[1..^1]),
          '&' or '.' or (>= '0' and <= '9') => Number(token),
          _ when char.IsAsciiLetter(token[0]) => new PbName(token),
          _ => throw new FormatException($"expected an operand, found '{token}'")
        };
      }

      while (true) {
        if (this.Accept(".")) {
          primary = new PbMember(primary, this.Name());
        } else if (primary is PbName array && this.Peek == "(" && this._position + 1 < this._tokens.Count && this._tokens[this._position + 1] == ")") {
          this._position += 2;
          primary = new PbArrayArgument(array.Name);
        } else if (this.Accept("(")) {
          primary = new PbCall(primary, this.Arguments());
        } else {
          return primary;
        }
      }
    }

    private static PbExpression Number(string token) {
      var digits = token.TrimEnd('?', '%', '&', '!', '#');
      var suffix = token[digits.Length..];
      if (token.StartsWith("&H", StringComparison.Ordinal)) {
        var hex = token[2..].TrimEnd('?', '%', '&', '!', '#');
        var suffixText = token[(2 + hex.Length)..];
        var bits = ulong.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        long value = suffixText switch {
          "&" => (int)(uint)bits,
          "%" => (short)(ushort)bits,
          _ => (long)bits
        };
        return new PbInteger(value) { Hex = true, Suffix = suffixText };
      }

      if (suffix is "#" or "!" || digits.Contains('.', StringComparison.Ordinal) || digits.Contains('E', StringComparison.Ordinal))
        return new PbFloat(double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture), suffix == "!");
      return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var signed) ? new PbInteger(signed) { Suffix = suffix }
        : new PbInteger(unchecked((long)ulong.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture))) { Suffix = suffix, Unsigned = true };
    }

  }

}
