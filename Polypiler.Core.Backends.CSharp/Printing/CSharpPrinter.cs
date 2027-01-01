using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Polypiler.Core.Backends.CSharp.Syntax;

namespace Polypiler.Core.Backends.CSharp.Printing;

/// <summary>
/// Turns a C# syntax tree into text, the only place where generated C# becomes text. The house style:
/// two spaces per level, the opening brace at the end of the line that opens the block, one statement
/// or member per line, LF line endings. Parentheses stand where the tree has them; where a rewritten
/// tree lacks parentheses that the precedence of C# needs (ECMA-334 §12.4.2), the printer adds
/// exactly those. A literal is spelled by its value - the shortest digits that read back as the same
/// number - unless it carries the spelling of a helper's source that still denotes it and the
/// profile's language version has every feature that spelling uses (a digit separator, a binary
/// literal).
/// </summary>
public static class CSharpPrinter {

  private const string Indent = "  ";

  /// <summary>How many elements of a tabulated initializer stand on one line.</summary>
  private const int RowLength = 8;

  /// <summary>Prints a file.</summary>
  /// <param name="unit">The tree.</param>
  /// <param name="profile">The profile, which decides what spellings of a literal the language version reads.</param>
  /// <param name="capabilities">The capability table, or <see langword="null"/> for <see cref="CSharpCapabilities.Default"/>.</param>
  /// <returns>The text.</returns>
  public static string Print(CsCompilationUnit unit, CSharpProfile profile, CSharpCapabilities? capabilities = null) {
    ArgumentNullException.ThrowIfNull(unit);
    var printer = new Writer(profile, capabilities ?? CSharpCapabilities.Default);
    printer.Unit(unit);
    return printer.Text;
  }

  /// <summary>Prints a declaration at the outermost level, as a test or a diagnostic shows it.</summary>
  /// <param name="member">The declaration.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>The text, ending with a line break.</returns>
  public static string Print(CsMember member, CSharpProfile profile) {
    var printer = new Writer(profile, CSharpCapabilities.Default);
    printer.Member(member, 0);
    return printer.Text;
  }

  /// <summary>Prints a statement at the outermost level.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>The text, ending with a line break.</returns>
  public static string Print(CsStatement statement, CSharpProfile profile) {
    var printer = new Writer(profile, CSharpCapabilities.Default);
    printer.Statement(statement, 0);
    return printer.Text;
  }

  /// <summary>Prints an expression on its own.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>The text.</returns>
  public static string Print(CsExpression expression, CSharpProfile profile) {
    var printer = new Writer(profile, CSharpCapabilities.Default);
    printer.Expression(expression, 0);
    return printer.Text;
  }

  /// <summary>
  /// Whether an expression is a null-conditional access, which a member access, an element access or
  /// a call behind it would join: <c>a?.Length.Value</c> reads <c>Value</c> of <c>Length</c>, not of the result.
  /// </summary>
  private static bool IsConditional(CsExpression expression) => expression is CsMemberAccess { Conditional: true } or CsElementAccess { Conditional: true };

  /// <summary>How tightly an expression binds, by the precedence of its operator; higher binds tighter.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The precedence: 15 for a primary expression down to 1 for an assignment.</returns>
  public static int Precedence(CsExpression expression) => expression switch {
    CsIntegerLiteral { Value.Sign: < 0 } or CsRealLiteral { Value: < 0 } => Unary,
    CsRealLiteral real when !double.IsNaN(real.Value) && double.IsNegative(real.Value) => Unary,
    CsPrefixUnary or CsCast or CsAwait => Unary,
    CsBinary binary => Of(binary.Operator),
    CsIsType => Relational,
    CsConditional => Conditional,
    CsAssignment or CsLambda => Assignment,
    _ => Primary
  };

  private const int Primary = 15, Unary = 14, Relational = 10, Conditional = 2, Assignment = 1;

  /// <summary>The precedence of a binary operator.</summary>
  private static int Of(string op) => op switch {
    "*" or "/" or "%" => 13,
    "+" or "-" => 12,
    "<<" or ">>" or ">>>" => 11,
    "<" or ">" or "<=" or ">=" or "as" => Relational,
    "==" or "!=" => 9,
    "&" => 8,
    "^" => 7,
    "|" => 6,
    "&&" => 5,
    "||" => 4,
    "??" => 3,
    _ => throw new ArgumentException($"'{op}' is no binary operator of C#.", nameof(op))
  };

  /// <summary>Whether an operand needs no parentheses where only a primary expression or a cast may stand: the operand of a cast or a prefix operator.</summary>
  private static bool IsTight(CsExpression operand, string? prefix) => operand switch {
    CsCast => true,
    CsPrefixUnary inner => prefix is not ("-" or "+") || inner.Operator is "!" or "~",
    _ => Precedence(operand) == Primary
  };

  private sealed class Writer(CSharpProfile profile, CSharpCapabilities capabilities) {

    private readonly StringBuilder _text = new();

    public string Text => this._text.ToString();

    private StringBuilder Line(int depth) {
      for (var level = 0; level < depth; ++level)
        this._text.Append(Indent);

      return this._text;
    }

    private void Leading(CsTrivia trivia, int depth) {
      if (trivia.BlankLine)
        this._text.Append('\n');

      foreach (var comment in trivia.Comments)
        this.Line(depth).Append(comment.Length == 0 ? "//" : "// " + comment).Append('\n');
    }

    public void Unit(CsCompilationUnit unit) {
      foreach (var line in unit.Header)
        this._text.Append(line.Length == 0 ? "//" : "// " + line).Append('\n');

      if (unit.Header.Count > 0)
        this._text.Append('\n');

      this.Separated(unit.Members, 0);
    }

    /// <summary>Declarations one blank line apart.</summary>
    private void Separated(IReadOnlyList<CsMember> members, int depth) {
      for (var index = 0; index < members.Count; ++index) {
        if (index > 0)
          this._text.Append('\n');

        this.Member(members[index] with { Leading = members[index].Leading with { BlankLine = false } }, depth);
      }
    }

    public void Member(CsMember member, int depth) {
      this.Leading(member.Leading, depth);
      switch (member) {
        case CsNamespace { FileScoped: true } scope:
          this._text.Append("namespace ").Append(scope.Name).Append(";\n\n");
          this.Separated(scope.Members, depth);
          break;
        case CsNamespace scope:
          this.Line(depth).Append("namespace ").Append(scope.Name).Append(" {\n\n");
          this.Separated(scope.Members, depth + 1);
          this._text.Append('\n');
          this.Line(depth).Append("}\n");
          break;
        case CsTypeDeclaration type:
          this.Type(type, depth);
          break;
        case CsEnumDeclaration declared:
          this.Enum(declared, depth);
          break;
        case CsField field:
          this.Attributes(field.Attributes, depth);
          this.Modifiers(field.Modifiers, depth).Append(field.FieldType.Name).Append(' ').Append(field.Name);
          if (field.Initializer is not null) {
            this._text.Append(" = ");
            this.Expression(field.Initializer, depth);
          }

          this._text.Append(";\n");
          break;
        case CsMethod method:
          this.Attributes(method.Attributes, depth);
          this.Modifiers(method.Modifiers, depth).Append(method.ReturnType.Name).Append(' ').Append(method.Name);
          if (method.TypeParameters.Count > 0)
            this._text.Append('<').AppendJoin(", ", method.TypeParameters).Append('>');

          this.Parameters(method.Parameters);
          foreach (var constraint in method.Constraints)
            this._text.Append(" where ").Append(constraint);

          this.Body(method.Body, method.ExpressionBody, depth);
          break;
        case CsProperty property:
          this.Property(property, depth);
          break;
        case CsDelegateDeclaration type:
          this.Modifiers(type.Modifiers, depth).Append("delegate ").Append(type.ReturnType.Name).Append(' ').Append(type.Name);
          this.Parameters(type.Parameters);
          this._text.Append(";\n");
          break;
        default:
          var constructor = (CsConstructor)member;
          this.Modifiers(constructor.Modifiers, depth).Append(constructor.Name);
          this.Parameters(constructor.Parameters);
          if (constructor.Chained is { } chained) {
            this._text.Append(constructor.ChainsToBase ? " : base(" : " : this(");
            for (var index = 0; index < chained.Count; ++index) {
              if (index > 0)
                this._text.Append(", ");

              this.Expression(chained[index], depth);
            }

            this._text.Append(')');
          }

          this.Body(constructor.Body, null, depth);
          break;
      }
    }

    /// <summary>A property: automatic accessors on its line, written ones each on a line of their own, or an expression body.</summary>
    private void Property(CsProperty property, int depth) {
      this.Modifiers(property.Modifiers, depth).Append(property.PropertyType.Name).Append(' ').Append(property.Name);
      if (property.Accessors is not { } accessors) {
        this.Body(null, property.ExpressionBody, depth);
        return;
      }

      if (accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null)) {
        this._text.Append(" { ").AppendJoin(" ", accessors.Select(accessor => accessor.Keyword + ";")).Append(" }");
        if (property.Initializer is { } initializer) {
          this._text.Append(" = ");
          this.Expression(initializer, depth);
          this._text.Append(';');
        }

        this._text.Append('\n');
        return;
      }

      this._text.Append(" {\n");
      foreach (var accessor in accessors) {
        this.Line(depth + 1).Append(accessor.Keyword);
        if (accessor.Body is null && accessor.ExpressionBody is null)
          this._text.Append(";\n");
        else
          this.Body(accessor.Body, accessor.ExpressionBody, depth + 1);
      }

      this.Line(depth).Append("}\n");
    }

    private StringBuilder Modifiers(IReadOnlyList<string> modifiers, int depth) {
      this.Line(depth);
      foreach (var modifier in modifiers)
        this._text.Append(modifier).Append(' ');

      return this._text;
    }

    private void Parameters(IReadOnlyList<CsParameter> parameters) {
      this._text.Append('(');
      for (var index = 0; index < parameters.Count; ++index) {
        if (index > 0)
          this._text.Append(", ");

        var parameter = parameters[index];
        foreach (var attribute in parameter.Attributes)
          this._text.Append('[').Append(attribute).Append("] ");

        if (parameter.Modifier is not null)
          this._text.Append(parameter.Modifier).Append(' ');

        if (parameter.ParameterType.Name.Length > 0)
          this._text.Append(parameter.ParameterType.Name).Append(' ');

        this._text.Append(parameter.Name);
        if (parameter.Default is { } value) {
          this._text.Append(" = ");
          this.Expression(value, 0);
        }
      }

      this._text.Append(')');
    }

    private void Body(CsBlock? body, CsExpression? expression, int depth) {
      if (body is null && expression is null) {
        this._text.Append(";\n");
        return;
      }

      if (body is null) {
        this._text.Append(" => ");
        this.Expression(expression!, depth);
        this._text.Append(";\n");
        return;
      }

      this._text.Append(' ');
      this.Braces(body, depth);
      this._text.Append('\n');
    }

    private void Enum(CsEnumDeclaration declared, int depth) {
      foreach (var attribute in declared.Attributes)
        this.Line(depth).Append('[').Append(attribute).Append("]\n");

      this.Modifiers(declared.Modifiers, depth).Append("enum ").Append(declared.Name).Append(" : ").Append(declared.Underlying.Name);
      if (declared.Members.Count == 0) {
        this._text.Append(" { }\n");
        return;
      }

      this._text.Append(" {\n");
      for (var index = 0; index < declared.Members.Count; ++index) {
        var member = declared.Members[index];
        this.Line(depth + 1).Append(member.Name).Append(" = ");
        this.Expression(member.Value, depth + 1);
        this._text.Append(index + 1 < declared.Members.Count ? ",\n" : "\n");
      }

      this.Line(depth).Append("}\n");
    }

    /// <summary>Attributes, each between its brackets on a line of its own.</summary>
    private void Attributes(IReadOnlyList<string> attributes, int depth) {
      foreach (var attribute in attributes)
        this.Line(depth).Append('[').Append(attribute).Append("]\n");
    }

    private void Type(CsTypeDeclaration type, int depth) {
      this.Attributes(type.Attributes, depth);
      this.Modifiers(type.Modifiers, depth).Append(type.Keyword).Append(' ').Append(type.Name);
      if (type.TypeParameters.Count > 0)
        this._text.Append('<').AppendJoin(", ", type.TypeParameters).Append('>');

      if (type.Parameters is not null)
        this.Parameters(type.Parameters);

      if (type.BaseTypes.Count > 0)
        this._text.Append(" : ").AppendJoin(", ", type.BaseTypes.Select(baseType => baseType.Name));

      if (type.Members is null) {
        this._text.Append(";\n");
        return;
      }

      this._text.Append(" {\n");
      if (type.OpenBlank)
        this._text.Append('\n');

      foreach (var member in type.Members)
        this.Member(member, depth + 1);

      this._text.Append('\n');
      this.Line(depth).Append("}\n");
    }

    /// <summary>A block whose opening brace stands where the text is, not at the start of a line; the closing brace ends without a line break.</summary>
    private void Braces(CsBlock block, int depth) {
      if (block.Inline) {
        this._text.Append('{');
        foreach (var statement in block.Statements) {
          this._text.Append(' ');
          this.Embedded(statement, depth);
        }

        this._text.Append(" }");
        return;
      }

      this._text.Append("{\n");
      foreach (var statement in block.Statements)
        this.Statement(statement, depth + 1);

      this.Line(depth).Append('}');
    }

    /// <summary>A try with its catch clauses and its finally block, each block after a space as K&amp;R has it: <c>} catch (T e) when (c) {</c>.</summary>
    private void Try(CsTry attempt, int depth) {
      this._text.Append("try ");
      this.Braces(attempt.Body, depth);
      foreach (var clause in attempt.Catches) {
        this._text.Append(" catch ");
        if (clause.Type is { } type)
          this._text.Append('(').Append(type.Name).Append(clause.Name is null ? "" : " " + clause.Name).Append(") ");

        if (clause.Filter is { } filter) {
          this._text.Append("when (");
          this.Expression(filter, depth);
          this._text.Append(") ");
        }

        this.Braces(clause.Body, depth);
      }

      if (attempt.Finally is { } final) {
        this._text.Append(" finally ");
        this.Braces(final, depth);
      }
    }

    /// <summary>A statement where another one stands - the body of a loop, a branch of an if - after a space, without a line break at its end.</summary>
    private void Embedded(CsStatement statement, int depth) {
      if (statement is CsBlock block)
        this.Braces(block, depth);
      else
        this.Bare(statement, depth);
    }

    /// <summary>A statement on its own line: what stands in front of it, its indentation, the statement and the line break.</summary>
    public void Statement(CsStatement statement, int depth) {
      this.Leading(statement.Leading, depth);
      this.Line(depth);
      this.Bare(statement, depth);
      this._text.Append('\n');
    }

    /// <summary>A statement from where the text is, without a line break at its end; lines inside it are indented for <paramref name="depth"/>.</summary>
    private void Bare(CsStatement statement, int depth) {
      switch (statement) {
        case CsBlock block:
          this.Braces(block, depth);
          break;
        case CsLocalDeclaration declaration:
          this.Declaration(declaration, depth);
          this._text.Append(';');
          break;
        case CsExpressionStatement expression:
          this.Expression(expression.Expression, depth);
          this._text.Append(';');
          break;
        case CsIf conditional:
          this.If(conditional, depth);
          break;
        case CsForEach loop:
          this._text.Append("foreach (").Append(loop.LocalType.Name).Append(' ').Append(loop.Name).Append(" in ");
          this.Expression(loop.Collection, depth);
          this._text.Append(") ");
          this.Embedded(loop.Body, depth);
          break;
        case CsLock locked:
          this._text.Append("lock (");
          this.Expression(locked.Target, depth);
          this._text.Append(") ");
          this.Embedded(locked.Body, depth);
          break;
        case CsWhile loop:
          this._text.Append("while (");
          this.Expression(loop.Condition, depth);
          this._text.Append(") ");
          this.Embedded(loop.Body, depth);
          break;
        case CsDo loop:
          this._text.Append("do ");
          this.Embedded(loop.Body, depth);
          if (loop.Body is CsBlock)
            this._text.Append(' ');
          else
            this.NewLine(depth);

          this._text.Append("while (");
          this.Expression(loop.Condition, depth);
          this._text.Append(");");
          break;
        case CsFor loop:
          this._text.Append("for (");
          if (loop.Declaration is not null)
            this.Declaration(loop.Declaration, depth);

          this._text.Append(';');
          if (loop.Condition is not null) {
            this._text.Append(' ');
            this.Expression(loop.Condition, depth);
          }

          this._text.Append(';');
          for (var index = 0; index < loop.Incrementors.Count; ++index) {
            this._text.Append(index == 0 ? " " : ", ");
            this.Expression(loop.Incrementors[index], depth);
          }

          this._text.Append(") ");
          this.Embedded(loop.Body, depth);
          break;
        case CsSwitch choice:
          this.Switch(choice, depth);
          break;
        case CsBreak:
          this._text.Append("break;");
          break;
        case CsContinue:
          this._text.Append("continue;");
          break;
        case CsReturn result:
          this._text.Append("return");
          if (result.Value is not null) {
            this._text.Append(' ');
            this.Expression(result.Value, depth);
          }

          this._text.Append(';');
          break;
        case CsThrow { Value: null }:
          this._text.Append("throw;");
          break;
        case CsYield { Value: null }:
          this._text.Append("yield break;");
          break;
        case CsYield produced:
          this._text.Append("yield return ");
          this.Expression(produced.Value!, depth);
          this._text.Append(';');
          break;
        case CsThrow exception:
          this._text.Append("throw ");
          this.Expression(exception.Value!, depth);
          this._text.Append(';');
          break;
        case CsTry attempt:
          this.Try(attempt, depth);
          break;
        case CsFixed pinned:
          this._text.Append("fixed (");
          this.Declaration(pinned.Pointer, depth);
          this._text.Append(") ");
          this.Embedded(pinned.Body, depth);
          break;
        case CsUsing scope:
          this._text.Append("using (");
          this.Declaration(scope.Resource, depth);
          this._text.Append(") ");
          if (scope.Body is CsUsing stacked) {
            this._text.Length -= 1;
            this.NewLine(depth);
            this.Bare(stacked, depth);
          } else {
            this.Embedded(scope.Body, depth);
          }
          break;
        case CsLocalFunction function:
          foreach (var modifier in function.Modifiers)
            this._text.Append(modifier).Append(' ');

          this._text.Append(function.ReturnType.Name).Append(' ').Append(function.Name);
          this.Parameters(function.Parameters);
          this.Inner(function.Body, function.ExpressionBody, depth, " =>");
          if (function.Body is null)
            this._text.Append(';');

          break;
        default:
          var context = (CsCheckedStatement)statement;
          this._text.Append(context.Checked ? "checked " : "unchecked ");
          this.Braces(context.Block, depth);
          break;
      }
    }

    /// <summary>A line break and the indentation of <paramref name="depth"/>.</summary>
    private void NewLine(int depth) {
      this._text.Append('\n');
      this.Line(depth);
    }

    private void Declaration(CsLocalDeclaration declaration, int depth) {
      if (declaration.IsUsing)
        this._text.Append("using ");

      this._text.Append(declaration.LocalType.Name).Append(' ').Append(declaration.Name);
      if (declaration.Initializer is null)
        return;

      this._text.Append(" = ");
      this.Expression(declaration.Initializer, depth);
    }

    /// <summary>An if, its else on the line of the closing brace before it, an else-if chained on that line too.</summary>
    private void If(CsIf conditional, int depth) {
      this._text.Append("if (");
      this.Expression(conditional.Condition, depth);
      this._text.Append(") ");
      this.Embedded(conditional.Then, depth);
      if (conditional.Else is null)
        return;

      if (conditional.Then is CsBlock)
        this._text.Append(' ');
      else
        this.NewLine(depth);

      this._text.Append("else ");
      this.Embedded(conditional.Else, depth);
    }

    private void Switch(CsSwitch choice, int depth) {
      this._text.Append("switch (");
      this.Expression(choice.Value, depth);
      this._text.Append(") {\n");
      foreach (var section in choice.Sections) {
        for (var index = 0; index < section.Labels.Count; ++index) {
          this.Line(depth + 1);
          if (section.Labels[index] is { } label) {
            this._text.Append("case ");
            this.Expression(label, depth + 1);
            this._text.Append(':');
          } else {
            this._text.Append("default:");
          }

          if (index + 1 < section.Labels.Count)
            this._text.Append('\n');
        }

        if (section.Statements is [CsBlock block]) {
          this._text.Append(' ');
          this.Braces(block, depth + 1);
          this._text.Append('\n');
          continue;
        }

        this._text.Append('\n');
        foreach (var statement in section.Statements)
          this.Statement(statement, depth + 2);
      }

      this.Line(depth).Append('}');
    }

    /// <summary>An operand, in parentheses when <paramref name="tight"/> says it binds too loosely to stand there.</summary>
    private void Operand(CsExpression operand, bool tight, int depth) {
      if (tight) {
        this.Expression(operand, depth);
        return;
      }

      this._text.Append('(');
      this.Expression(operand, depth);
      this._text.Append(')');
    }

    /// <summary>A line break inside an expression: the continuation is indented one step beyond the statement.</summary>
    private void Break(int depth) => this._text.Append('\n').Append(string.Concat(Enumerable.Repeat(Indent, depth + 1)));

    public void Expression(CsExpression expression, int depth) {
      switch (expression) {
        case CsIntegerLiteral integer:
          this._text.Append(this.Spelled(integer));
          break;
        case CsRealLiteral real:
          this._text.Append(Spelled(real));
          break;
        case CsBooleanLiteral truth:
          this._text.Append(truth.Value ? "true" : "false");
          break;
        case CsStringLiteral text:
          this._text.Append('"').Append(CSharpLiterals.Escape(text.Value)).Append('"');
          break;
        case CsCharLiteral unit:
          this._text.Append('\'').Append(unit.Value == '\'' ? "\\'" : CSharpLiterals.Escape(unit.Value.ToString())).Append('\'');
          break;
        case CsDefaultLiteral:
          this._text.Append("default");
          break;
        case CsNullLiteral:
          this._text.Append("null");
          break;
        case CsName name:
          this._text.Append(name.Identifier);
          break;
        case CsMemberAccess access:
          this.Operand(access.Target, Precedence(access.Target) == Primary && !IsConditional(access.Target), depth);
          this._text.Append(access.Conditional ? "?." : ".").Append(access.Member);
          break;
        case CsInvocation call:
          this.Operand(call.Target, Precedence(call.Target) == Primary && !IsConditional(call.Target), depth);
          this.Arguments(call.Arguments, depth);
          break;
        case CsOutArgument argument:
          this._text.Append(argument.Keyword).Append(' ');
          this.Expression(argument.Value, depth);
          break;
        case CsElementAccess element:
          this.Operand(element.Target, Precedence(element.Target) == Primary && !IsConditional(element.Target), depth);
          this._text.Append(element.Conditional ? "?[" : "[");
          this.Expression(element.Index, depth);
          this._text.Append(']');
          break;
        case CsCast cast:
          this._text.Append('(').Append(cast.TargetType.Name).Append(')');
          this.Operand(cast.Operand, IsTight(cast.Operand, null), depth);
          break;
        case CsAwait awaited:
          this._text.Append("await ");
          this.Operand(awaited.Operand, IsTight(awaited.Operand, null), depth);
          break;
        case CsPrefixUnary unary:
          this._text.Append(unary.Operator);
          this.Operand(unary.Operand, IsTight(unary.Operand, unary.Operator) && !(unary.Operator is "-" or "+" && Precedence(unary.Operand) == Unary && unary.Operand is not CsCast), depth);
          break;
        case CsPostfixUnary unary:
          this.Operand(unary.Operand, Precedence(unary.Operand) == Primary, depth);
          this._text.Append(unary.Operator);
          break;
        case CsBinary binary:
          var precedence = Of(binary.Operator);
          // ?? groups to the right, every other binary operator to the left.
          var right = binary.Operator == "??";
          this.Operand(binary.Left, right ? Precedence(binary.Left) > precedence : Precedence(binary.Left) >= precedence, depth);
          if (binary.BreakBefore)
            this.Break(depth);
          else
            this._text.Append(' ');

          this._text.Append(binary.Operator).Append(' ');
          this.Operand(binary.Right, right ? Precedence(binary.Right) >= precedence : Precedence(binary.Right) > precedence, depth);
          break;
        case CsIsType test:
          this.Operand(test.Operand, Precedence(test.Operand) >= Relational, depth);
          this._text.Append(" is ").Append(test.TestedType.Name);
          if (test.Designation is { } designation)
            this._text.Append(' ').Append(designation);
          break;
        case CsAssignment assignment:
          this.Operand(assignment.Left, Precedence(assignment.Left) > Assignment, depth);
          this._text.Append(' ').Append(assignment.Operator).Append(' ');
          this.Operand(assignment.Right, true, depth);
          break;
        case CsThrowExpression thrown:
          this._text.Append("throw ");
          this.Expression(thrown.Value, depth);
          break;
        case CsConditional choice:
          this.Operand(choice.Condition, Precedence(choice.Condition) > Conditional, depth);
          if (choice.BreakBeforeQuestion)
            this.Break(depth);
          else
            this._text.Append(' ');

          this._text.Append("? ");
          this.Operand(choice.WhenTrue, Precedence(choice.WhenTrue) >= Conditional, depth);
          if (choice.BreakBeforeColon)
            this.Break(depth);
          else
            this._text.Append(' ');

          this._text.Append(": ");
          this.Operand(choice.WhenFalse, Precedence(choice.WhenFalse) >= Conditional, depth);
          break;
        case CsParenthesized parenthesized:
          this._text.Append('(');
          this.Expression(parenthesized.Inner, depth);
          this._text.Append(')');
          break;
        case CsCheckedExpression context:
          this._text.Append(context.Checked ? "checked(" : "unchecked(");
          this.Expression(context.Inner, depth);
          this._text.Append(')');
          break;
        case CsObjectCreation creation:
          this._text.Append("new ").Append(creation.CreatedType.Name);
          this.Arguments(creation.Arguments, depth);
          break;
        case CsArrayCreation creation:
          // An array of arrays is sized in its first rank: new int[n][], not new int[][n].
          var created = creation.ElementType.Name;
          var ranks = creation.Size is null ? -1 : created.IndexOf('[');
          this._text.Append(creation.OnStack ? "stackalloc " : "new ").Append(ranks < 0 ? created : created[..ranks]).Append('[');
          if (creation.Size is not null)
            this.Expression(creation.Size, depth);

          this._text.Append(']');
          if (ranks >= 0)
            this._text.Append(created[ranks..]);
          if (creation.Initializer is not null) {
            this._text.Append(' ');
            this.Expression(creation.Initializer, depth);
          }

          break;
        case CsArrayInitializer initializer:
          this.Initializer(initializer, depth);
          break;
        case CsLambda lambda:
          this.Lambda(lambda, depth);
          break;
        case CsTypeOf typeOf:
          this._text.Append("typeof(").Append(typeOf.Operand.Name).Append(')');
          break;
        default:
          this._text.Append("default(").Append(((CsDefaultExpression)expression).DefaultType.Name).Append(')');
          break;
      }
    }

    /// <summary>
    /// A lambda - one parameter without a type bare, any other list in parentheses - or an anonymous
    /// method, whose parameters always have their types; its block is indented like a statement's.
    /// </summary>
    private void Lambda(CsLambda lambda, int depth) {
      if (lambda.IsStatic)
        this._text.Append("static ");

      if (lambda.IsAnonymousMethod) {
        this._text.Append("delegate ");
        this.Parameters(lambda.Parameters);
      } else if (lambda.Parameters is [{ ParameterType.Name: "", Modifier: null } single]) {
        this._text.Append(single.Name);
      } else {
        this.Parameters(lambda.Parameters);
      }

      if (!lambda.IsAnonymousMethod)
        this._text.Append(" =>");

      this.Inner(lambda.Body, lambda.ExpressionBody, depth, "");
    }

    /// <summary>The body of a function inside a statement: a block after a space, or the arrow and the expression; nothing follows it.</summary>
    private void Inner(CsBlock? body, CsExpression? expression, int depth, string arrow) {
      if (body is null) {
        this._text.Append(arrow).Append(' ');
        this.Expression(expression!, depth);
        return;
      }

      this._text.Append(' ');
      this.Braces(body, depth);
    }

    private void Arguments(IReadOnlyList<CsExpression> arguments, int depth) {
      this._text.Append('(');
      for (var index = 0; index < arguments.Count; ++index) {
        if (index > 0)
          this._text.Append(", ");

        this.Expression(arguments[index], depth);
      }

      this._text.Append(')');
    }

    private void Initializer(CsArrayInitializer initializer, int depth) {
      var elements = initializer.Elements;
      if (elements.Count == 0) {
        this._text.Append("{ }");
        return;
      }

      if (!initializer.Tabulated || elements.Count <= RowLength) {
        this._text.Append("{ ");
        for (var index = 0; index < elements.Count; ++index) {
          if (index > 0)
            this._text.Append(", ");

          this.Expression(elements[index], depth);
        }

        this._text.Append(" }");
        return;
      }

      this._text.Append("{\n");
      for (var index = 0; index < elements.Count; ++index) {
        if (index % RowLength == 0)
          this.Line(depth + 1);

        this.Expression(elements[index], depth + 1);
        if (index + 1 < elements.Count)
          this._text.Append(index % RowLength == RowLength - 1 ? ",\n" : ", ");
      }

      this._text.Append('\n');
      this.Line(depth).Append('}');
    }

    /// <summary>An integer literal: its source spelling while that still denotes it and the language version reads it, else its digits and suffix.</summary>
    private string Spelled(CsIntegerLiteral literal) {
      if (literal.Raw is { } raw && this.Reads(raw) && CSharpLiterals.ParseInteger(raw) is { } parsed && parsed.Value == literal.Value && parsed.Suffix == literal.Suffix)
        return raw;

      var digits = literal.Value.ToString(CultureInfo.InvariantCulture);
      return literal.Suffix switch {
        CsIntegerSuffix.U => digits + "u",
        CsIntegerSuffix.L => digits + "L",
        CsIntegerSuffix.UL => digits + "UL",
        _ => digits
      };
    }

    /// <summary>Whether the language version of the profile reads a spelling: one with digit separators or binary digits only from C# 7 on.</summary>
    private bool Reads(string raw)
      => (!raw.Contains('_') || capabilities.Has(CSharpFeature.DigitSeparator, profile))
        && (!(raw.TrimStart('-').StartsWith("0b", StringComparison.OrdinalIgnoreCase)) || capabilities.Has(CSharpFeature.BinaryLiteral, profile));

    /// <summary>A floating-point literal: its source spelling while that still denotes it, else the shortest digits that read back as the value.</summary>
    private static string Spelled(CsRealLiteral literal) {
      if (literal.Raw is { } raw && CSharpLiterals.ParseReal(raw) is { } parsed && parsed.IsSingle == literal.IsSingle
          && BitConverter.DoubleToInt64Bits(parsed.Value) == BitConverter.DoubleToInt64Bits(literal.Value))
        return raw;

      if (literal.IsSingle)
        return ((float)literal.Value).ToString("R", CultureInfo.InvariantCulture) + "f";

      var digits = literal.Value.ToString("R", CultureInfo.InvariantCulture);
      return digits.Contains('.') || digits.Contains('E') ? digits : digits + ".0";
    }

  }

}

/// <summary>Reads the spelling of a C# numeric literal (ECMA-334, "Literals"), so that a spelling can be checked against a value.</summary>
public static class CSharpLiterals {

  /// <summary>
  /// The text of a regular string literal without its quotes: a backslash and a quote escaped, and
  /// every code unit outside printable ASCII as <c>\uXXXX</c>, so that a file holds every string -
  /// an unpaired surrogate too - in ASCII.
  /// </summary>
  /// <param name="value">The code units.</param>
  /// <returns>The escaped text.</returns>
  public static string Escape(string value) {
    var text = new System.Text.StringBuilder(value.Length);
    foreach (var unit in value)
      if (unit is '\\' or '"')
        text.Append('\\').Append(unit);
      else if (unit is < ' ' or > '~')
        text.Append("\\u").Append(((int)unit).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
      else
        text.Append(unit);

    return text.ToString();
  }

  /// <summary>The value and the suffix of an integer literal, with an optional minus sign in front.</summary>
  /// <param name="text">The spelling.</param>
  /// <returns>The value and the suffix, or <see langword="null"/> when the text is no integer literal.</returns>
  public static (BigInteger Value, CsIntegerSuffix Suffix)? ParseInteger(string text) {
    var negative = text.StartsWith('-');
    var body = (negative ? text[1..] : text).Replace("_", "", StringComparison.Ordinal);
    var suffix = CsIntegerSuffix.None;
    var lower = body.ToLowerInvariant();
    if (lower.EndsWith("ul", StringComparison.Ordinal) || lower.EndsWith("lu", StringComparison.Ordinal)) {
      suffix = CsIntegerSuffix.UL;
      body = body[..^2];
    } else if (lower.EndsWith('u')) {
      suffix = CsIntegerSuffix.U;
      body = body[..^1];
    } else if (lower.EndsWith('l')) {
      suffix = CsIntegerSuffix.L;
      body = body[..^1];
    }

    BigInteger value;
    if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
      if (!BigInteger.TryParse("0" + body[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
        return null;
    } else if (body.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) {
      if (body.Length == 2 || body[2..].Any(digit => digit is not ('0' or '1')))
        return null;

      value = body[2..].Aggregate(BigInteger.Zero, (sum, digit) => sum * 2 + (digit - '0'));
    } else if (body.Length == 0 || !body.All(char.IsAsciiDigit) || !BigInteger.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out value)) {
      return null;
    }

    return (negative ? -value : value, suffix);
  }

  /// <summary>The value of a real literal, with an optional minus sign in front, and whether it is a <c>float</c>.</summary>
  /// <param name="text">The spelling.</param>
  /// <returns>The value, or <see langword="null"/> when the text is no real literal.</returns>
  public static (double Value, bool IsSingle)? ParseReal(string text) {
    var body = text.Replace("_", "", StringComparison.Ordinal);
    var single = body.EndsWith('f') || body.EndsWith('F');
    if (single || body.EndsWith('d') || body.EndsWith('D'))
      body = body[..^1];

    if (!body.Contains('.') && !body.Contains('e') && !body.Contains('E') && !single)
      return null;

    if (!double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
      return null;

    return (single ? (float)value : value, single);
  }

}
