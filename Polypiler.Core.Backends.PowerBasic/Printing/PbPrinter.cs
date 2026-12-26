using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Backends.PowerBasic.Syntax;

namespace Polypiler.Core.Backends.PowerBasic.Printing;

/// <summary>
/// Turns a PowerBASIC syntax tree into text: two spaces per level of indentation, LF line ends,
/// keywords in upper case, one <c>DECLARE</c> line per procedure ahead of every procedure, and
/// parentheses exactly where PowerBASIC's operator precedence needs them. The only place that writes
/// PowerBASIC.
/// </summary>
public static class PbPrinter {

  private const string Indent = "  ";

  /// <summary>The binding strength of each binary operator, higher binds tighter: PowerBASIC's order, as in QuickBASIC.</summary>
  private static readonly Dictionary<string, int> _binary = new(StringComparer.Ordinal) {
    ["^"] = 14,
    ["*"] = 12, ["/"] = 12,
    ["\\"] = 11,
    ["MOD"] = 10,
    ["+"] = 9, ["-"] = 9,
    ["="] = Comparison, ["<>"] = Comparison, ["<"] = Comparison, ["<="] = Comparison, [">"] = Comparison, [">="] = Comparison,
    ["AND"] = 5,
    ["OR"] = 4,
    ["XOR"] = 3
  };

  /// <summary>The binding strength of the comparisons.</summary>
  private const int Comparison = 7;

  /// <summary>The binding strength of unary minus: below <c>^</c>, above <c>*</c>.</summary>
  private const int Negation = 13;

  /// <summary>The binding strength of <c>NOT</c>: below the comparisons, above <c>AND</c>.</summary>
  private const int Not = 6;

  /// <summary>The binding strength of an operand that is no operator: a name, a literal, a call.</summary>
  private const int Primary = 15;

  /// <summary>Whether a text is a binary operator of the language.</summary>
  /// <param name="text">The text.</param>
  /// <returns>Whether it is one.</returns>
  public static bool IsBinaryOperator(string text) => _binary.ContainsKey(text);

  /// <summary>The binding strength of a binary operator.</summary>
  /// <param name="text">The operator.</param>
  /// <returns>Its strength, higher binds tighter.</returns>
  /// <exception cref="ArgumentException">The text is no binary operator.</exception>
  public static int Precedence(string text) => _binary.TryGetValue(text, out var value) ? value : throw new ArgumentException($"'{text}' is no binary operator.", nameof(text));

  /// <summary>Prints a module: its header comment, its metastatements, its types, the <c>DECLARE</c> line of every procedure, then every other declaration.</summary>
  /// <param name="module">The module.</param>
  /// <returns>Its text, ending with a line break.</returns>
  public static string Print(PbModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var text = new StringBuilder();
    foreach (var line in module.Header)
      text.Append('\'').Append(line.Length == 0 ? "" : " " + line).Append('\n');

    foreach (var meta in module.Declarations.OfType<PbMeta>())
      Declaration(text, meta);

    // A type comes before the DECLARE lines, which may name it.
    foreach (var record in module.Declarations.OfType<PbRecord>())
      Declaration(text, record);

    var procedures = module.Declarations.OfType<PbProcedure>().ToList();
    if (procedures.Count > 0)
      text.Append('\n');
    foreach (var procedure in procedures)
      text.Append(Declare(procedure)).Append('\n');

    foreach (var declaration in module.Declarations.Where(declaration => declaration is not (PbMeta or PbRecord)))
      Declaration(text, declaration);

    return text.ToString();
  }

  /// <summary>The canonical <c>DECLARE</c> line of a procedure, without a line break.</summary>
  /// <param name="procedure">The procedure.</param>
  /// <returns>The line.</returns>
  public static string Declare(PbProcedure procedure) {
    ArgumentNullException.ThrowIfNull(procedure);
    return "DECLARE " + Header(procedure);
  }

  /// <summary>Prints one declaration, with what stands in front of it.</summary>
  /// <param name="declaration">The declaration.</param>
  /// <returns>Its text, ending with a line break.</returns>
  public static string Print(PbDeclaration declaration) {
    ArgumentNullException.ThrowIfNull(declaration);
    var text = new StringBuilder();
    Declaration(text, declaration);
    return text.ToString();
  }

  /// <summary>Prints statements at the outermost level of indentation.</summary>
  /// <param name="statements">The statements.</param>
  /// <returns>Their text, each line ending with a line break.</returns>
  public static string Print(IReadOnlyList<PbStatement> statements) {
    ArgumentNullException.ThrowIfNull(statements);
    var text = new StringBuilder();
    Statements(text, statements, 0);
    return text.ToString();
  }

  /// <summary>Prints an expression.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>Its text.</returns>
  public static string Print(PbExpression expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return Expression(expression);
  }

  private static void Trivia(StringBuilder text, PbTrivia trivia, int depth) {
    for (var line = 0; line < trivia.BlankLines; ++line)
      text.Append('\n');
    foreach (var comment in trivia.Comments)
      text.Append(Pad(depth)).Append('\'').Append(comment.Length == 0 ? "" : " " + comment).Append('\n');
  }

  /// <summary>The text of a <see cref="PbSegment"/>.</summary>
  public const string SegmentText = "$SEGMENT";

  private static string Pad(int depth) => string.Concat(Enumerable.Repeat(Indent, depth));

  private static string Kind(PbProcedure procedure) => procedure.IsFunction ? "FUNCTION" : "SUB";

  private static string Header(PbProcedure procedure) => Kind(procedure) + " " + procedure.Name + "(" + string.Join(", ", procedure.Parameters.Select(Parameter)) + ")"
    + (procedure.Returns is { Name: "QWORD" } ? " AS QWORD" : "");

  private static void Declaration(StringBuilder text, PbDeclaration declaration) {
    Trivia(text, declaration.Leading, 0);
    switch (declaration) {
      case PbMeta meta:
        text.Append(meta.Text).Append('\n');
        break;
      case PbSegment:
        text.Append(SegmentText).Append('\n');
        break;
      case PbData data:
        text.Append("DATA ").Append(string.Join(", ", data.Items)).Append('\n');
        break;
      case PbShared shared:
        text.Append("DIM ").Append(shared.Variable.Name).Append(Dimensions(shared.Variable)).Append(" AS SHARED ").Append(shared.Variable.Type.Name).Append('\n');
        break;
      case PbRecord record:
        var kind = record.IsUnion ? "UNION" : "TYPE";
        text.Append(kind).Append(' ').Append(record.Name).Append('\n');
        foreach (var field in record.Fields)
          Line(text, 1, Variable(field));
        text.Append("END ").Append(kind).Append('\n');
        break;
      case PbProcedure procedure:
        text.Append(Header(procedure)).Append('\n');
        Statements(text, procedure.Body, 1);
        text.Append("END ").Append(Kind(procedure)).Append('\n');
        break;
      case PbMain main:
        Statements(text, main.Body, 0);
        break;
      default:
        throw new ArgumentException($"The declaration '{declaration.GetType().Name}' cannot be printed.", nameof(declaration));
    }
  }

  private static string Parameter(PbParameter parameter)
    => (parameter.ByVal ? "BYVAL " : "") + parameter.Name + (parameter.IsArray ? "()" : "") + " AS " + parameter.Type.Name;

  private static string Dimensions(PbVariable variable)
    => variable.Bounds.Count > 0 ? "(" + string.Join(", ", variable.Bounds.Select(Bounds)) + ")" : variable.IsArray ? "()" : "";

  private static string Variable(PbVariable variable) => variable.Name + Dimensions(variable) + " AS " + variable.Type.Name;

  private static string Bounds(PbBounds bounds) => Expression(bounds.Lower) + " TO " + Expression(bounds.Upper);

  private static void Statements(StringBuilder text, IReadOnlyList<PbStatement> statements, int depth) {
    foreach (var statement in statements)
      Statement(text, statement, depth);
  }

  private static void Line(StringBuilder text, int depth, string line) => text.Append(Pad(depth)).Append(line).Append('\n');

  private static void Statement(StringBuilder text, PbStatement statement, int depth) {
    Trivia(text, statement.Leading, depth);
    switch (statement) {
      case PbLocal local:
        Line(text, depth, "LOCAL " + string.Join(", ", local.Variables.Select(Variable)));
        break;
      case PbAssign assign:
        Line(text, depth, Expression(assign.Target) + " = " + Expression(assign.Value));
        break;
      case PbCallStatement call:
        Line(text, depth, "CALL " + call.Name + (call.Arguments.Count == 0 ? "" : "(" + string.Join(", ", call.Arguments.Select(Expression)) + ")"));
        break;
      case PbIf conditional:
        for (var index = 0; index < conditional.Branches.Count; ++index) {
          var branch = conditional.Branches[index];
          Line(text, depth, (index == 0 ? "IF " : "ELSEIF ") + Expression(branch.Condition) + " THEN");
          Statements(text, branch.Body, depth + 1);
        }

        if (conditional.Else is { } otherwise) {
          Line(text, depth, "ELSE");
          Statements(text, otherwise, depth + 1);
        }

        Line(text, depth, "END IF");
        break;
      case PbSelect select:
        Line(text, depth, "SELECT CASE " + Expression(select.Value));
        foreach (var section in select.Cases) {
          Line(text, depth + 1, "CASE " + string.Join(", ", section.Clauses.Select(clause => Expression(clause.Value))));
          Statements(text, section.Body, depth + 2);
        }

        if (select.Else is { } fallback) {
          Line(text, depth + 1, "CASE ELSE");
          Statements(text, fallback, depth + 2);
        }

        Line(text, depth, "END SELECT");
        break;
      case PbDoLoop loop:
        Line(text, depth, "DO" + Test(loop.Pre));
        Statements(text, loop.Body, depth + 1);
        Line(text, depth, "LOOP" + Test(loop.Post));
        break;
      case PbExit exit:
        Line(text, depth, "EXIT " + exit.Kind);
        break;
      case PbIterate:
        Line(text, depth, "ITERATE");
        break;
      case PbGoTo jump:
        Line(text, depth, "GOTO " + jump.Label);
        break;
      case PbLabel label:
        text.Append(label.Name).Append(":\n");
        break;
      case PbReDim redim:
        Line(text, depth, (redim.Preserve ? "REDIM PRESERVE " : "REDIM ") + Expression(redim.Target) + "(" + Bounds(redim.Bounds) + ")");
        break;
      case PbShift shift:
        Line(text, depth, "SHIFT " + (shift.Left ? "LEFT " : "RIGHT ") + Expression(shift.Target) + ", " + Expression(shift.Count));
        break;
      case PbError error:
        Line(text, depth, "ERROR " + Expression(error.Number));
        break;
      case PbGoSub call:
        Line(text, depth, "GOSUB " + call.Label);
        break;
      case PbReturn:
        Line(text, depth, "RETURN");
        break;
      case PbOnError armed:
        Line(text, depth, "ON ERROR GOTO " + armed.Label);
        break;
      case PbResume resume:
        Line(text, depth, "RESUME " + resume.Label);
        break;
      case PbRestore:
        Line(text, depth, "RESTORE");
        break;
      case PbRead read:
        Line(text, depth, "READ " + Expression(read.Target));
        break;
      case PbPrint print:
        Line(text, depth, "PRINT " + Expression(print.Value) + (print.Continues ? ";" : ""));
        break;
      default:
        throw new ArgumentException($"The statement '{statement.GetType().Name}' cannot be printed.", nameof(statement));
    }
  }

  private static string Test(PbLoopTest? test) => test is null ? "" : (test.Until ? " UNTIL " : " WHILE ") + Expression(test.Condition);

  /// <summary>How tightly an expression binds as an operand.</summary>
  private static int Strength(PbExpression expression) => expression switch {
    PbBinary binary => _binary[binary.Operator],
    PbUnary { Operator: "NOT" } => Not,
    PbUnary => Negation,
    PbInteger { Value: < 0, Hex: false, Unsigned: false } => Negation,
    PbFloat { Value: < 0 } => Negation,
    PbFloat { Value: 0 } zero when double.IsNegative(zero.Value) => Negation,
    _ => Primary
  };

  private static bool IsLogical(string text) => text is "AND" or "OR" or "XOR";

  private static string Operand(PbExpression operand, int needed) {
    var text = Expression(operand);
    return Strength(operand) < needed ? "(" + text + ")" : text;
  }

  private static string Expression(PbExpression expression) {
    switch (expression) {
      case PbInteger integer:
        return Integer(integer);
      case PbFloat number:
        return Float(number);
      case PbString text:
        if (text.Value.Contains('"', StringComparison.Ordinal))
          throw new ArgumentException("A PowerBASIC string literal cannot hold a quotation mark; write CHR$(34).", nameof(expression));
        return "\"" + text.Value + "\"";
      case PbName name:
        return name.Name;
      case PbArrayArgument array:
        return array.Name + "()";
      case PbMember member:
        return Operand(member.Target, Primary) + "." + member.Name;
      case PbCall call:
        return Operand(call.Target, Primary) + "(" + string.Join(", ", call.Arguments.Select(Expression)) + ")";
      case PbUnary { Operator: "NOT" } not:
        return "NOT " + Operand(not.Operand, Not);
      case PbUnary negation:
        // A negation of a negation, or of a negative literal, is parenthesized: "--x" is no PowerBASIC.
        var inner = Operand(negation.Operand, Negation);
        return negation.Operator + (inner.StartsWith('-') ? "(" + inner + ")" : inner);
      case PbBinary binary:
        var strength = _binary[binary.Operator];
        // Two different logical operators are parenthesized whatever their order: the reader need not know it.
        // A comparison of a comparison is too: PB-Compiler's pb36 reads "a < b <> c" as the chain "a < b AND b <> c".
        string Side(PbExpression side, int needed) => side is PbBinary { Operator: var inside }
          && ((IsLogical(inside) && IsLogical(binary.Operator) && inside != binary.Operator) || (strength == Comparison && _binary[inside] == Comparison))
          ? "(" + Expression(side) + ")" : Operand(side, needed);
        // A right operand that starts with a minus sign is parenthesized: "a - -b" is not read alike everywhere.
        var right = Strength(binary.Right) == Negation ? "(" + Expression(binary.Right) + ")" : Side(binary.Right, strength + 1);
        return Side(binary.Left, strength) + " " + binary.Operator + " " + right;
      default:
        throw new ArgumentException($"The expression '{expression.GetType().Name}' cannot be printed.", nameof(expression));
    }
  }

  private static string Integer(PbInteger integer) {
    if (integer.Unsigned)
      return ((ulong)integer.Value).ToString(CultureInfo.InvariantCulture) + integer.Suffix;
    if (!integer.Hex)
      return integer.Value.ToString(CultureInfo.InvariantCulture) + integer.Suffix;

    // The digits of the bits at the width of the suffix; without one, at the width of the value.
    var digits = integer.Suffix switch {
      "&&" => integer.Value.ToString("X", CultureInfo.InvariantCulture),
      "&" or "???" => ((uint)integer.Value).ToString("X", CultureInfo.InvariantCulture),
      "%" or "??" => ((ushort)integer.Value).ToString("X", CultureInfo.InvariantCulture),
      "?" => ((byte)integer.Value).ToString("X", CultureInfo.InvariantCulture),
      _ => integer.Value.ToString("X", CultureInfo.InvariantCulture)
    };
    return "&H" + digits + integer.Suffix;
  }

  /// <summary>
  /// A finite number as the shortest digits that read back as the same value, an exponent as
  /// <c>E+n</c>/<c>E-n</c>, always with its type suffix: PowerBASIC reads a literal without one as a
  /// <c>SINGLE</c>.
  /// </summary>
  private static string Float(PbFloat number) {
    if (!double.IsFinite(number.Value))
      throw new ArgumentException("PowerBASIC has no literal for an infinity or a NaN.", nameof(number));

    var digits = number.IsSingle ? ((float)number.Value).ToString("R", CultureInfo.InvariantCulture) : number.Value.ToString("R", CultureInfo.InvariantCulture);
    return digits + (number.IsSingle ? "!" : "#");
  }

}
