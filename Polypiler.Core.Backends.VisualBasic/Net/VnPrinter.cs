using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// Turns a Visual Basic .NET syntax tree into text: four spaces per level, LF line ends, every option
/// stated at the top, and parentheses exactly where the operator precedence of the language reference
/// needs them, from <c>^</c> down to <c>Xor</c>. A table of more than <see cref="ElementsPerLine"/>
/// elements is written over several lines, each ending with <c> _</c> where the profile has no
/// implicit line continuation.
/// </summary>
public static class VnPrinter {

  /// <summary>How many elements of an array literal stand on one line.</summary>
  public const int ElementsPerLine = 16;

  private const string Indent = "    ";

  /// <summary>The place of an expression that stands alone, which no operator binds less tightly than.</summary>
  private const int Top = -10;

  /// <summary>Prints a source file.</summary>
  /// <param name="module">The tree.</param>
  /// <param name="implicitContinuation">Whether a statement may go on to the next line without <c> _</c>.</param>
  /// <returns>The text.</returns>
  public static string Print(VnModule module, bool implicitContinuation) {
    ArgumentNullException.ThrowIfNull(module);
    var printer = new Printer(implicitContinuation);
    foreach (var line in module.Header)
      printer.Line(0, line.Length == 0 ? "'" : "' " + line);
    printer.Blank();
    foreach (var option in new[] { "Explicit On", "Strict On", "Infer On", "Compare Binary" })
      printer.Line(0, "Option " + option);
    foreach (var imported in module.Imports)
      printer.Line(0, "Imports " + imported);
    printer.Blank();
    printer.Line(0, "Public Module " + module.Name);
    foreach (var member in module.Members) {
      printer.Blank();
      printer.Declaration(1, member);
    }

    printer.Blank();
    printer.Line(0, "End Module");
    return printer.Text;
  }

  /// <summary>Prints one declaration, as a module holds it: one level deep.</summary>
  /// <param name="declaration">The declaration.</param>
  /// <param name="implicitContinuation">Whether a statement may go on to the next line without <c> _</c>.</param>
  /// <returns>The text.</returns>
  public static string Print(VnDeclaration declaration, bool implicitContinuation = true) {
    ArgumentNullException.ThrowIfNull(declaration);
    var printer = new Printer(implicitContinuation);
    printer.Declaration(1, declaration);
    return printer.Text;
  }

  /// <summary>Prints one expression.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The text.</returns>
  public static string Print(VnExpression expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return new Printer(true).Expression(expression, Top);
  }

  /// <summary>How tightly an operator binds; an atom binds tightest.</summary>
  internal static int Precedence(VnExpression expression) => expression switch {
    VnBinary binary => Binding(binary.Operator),
    VnUnary { Operator: "-" } => 10,
    VnUnary => 2,
    VnTypeOf => 3,
    VnLambda or VnAddressOf => Top,
    VnLiteral literal when literal.Text.StartsWith('-') => 10,
    _ => 12
  };

  /// <summary>Whether a statement may begin with an expression: with a name, but not with <c>New</c>, <c>If(…)</c> or a parenthesis.</summary>
  internal static bool CanBegin(VnExpression expression) => expression switch {
    VnMember member => CanBegin(member.Target),
    VnInvoke invoke => CanBegin(invoke.Target),
    VnName name => name.Name != "If",
    _ => false
  };

  private static int Binding(string op) => op switch {
    "^" => 11,
    "*" or "/" => 9,
    "\\" => 8,
    "Mod" => 7,
    "+" or "-" => 6,
    "&" => 5,
    "<<" or ">>" => 4,
    "=" or "<>" or "<" or "<=" or ">" or ">=" or "Is" or "IsNot" => 3,
    "And" or "AndAlso" => 1,
    "Or" or "OrElse" => 0,
    "Xor" => -1,
    _ => throw new ArgumentException($"'{op}' is no binary operator of Visual Basic.", nameof(op))
  };

  private sealed class Printer(bool implicitContinuation) {

    private readonly StringBuilder _text = new();

    /// <summary>The level of the statement or declaration being printed, which the lines of a lambda in it are indented from.</summary>
    private int _depth;

    public string Text => this._text.ToString();

    public void Line(int depth, string text) {
      for (var level = 0; level < depth; ++level)
        this._text.Append(Indent);
      this._text.Append(text).Append('\n');
    }

    public void Blank() => this._text.Append('\n');

    public void Declaration(int depth, VnDeclaration declaration) {
      this._depth = depth;
      switch (declaration) {
        case VnField field:
          this.Line(depth, $"{field.Modifiers} {field.Name} As {field.Type}" + (field.Value is null ? "" : " = " + this.Expression(field.Value, Top)));
          break;
        case VnStructure structure:
          this.Line(depth, (structure.IsClass ? "Public NotInheritable Class " : "Public Structure ") + structure.Name);
          this.Members(depth + 1, structure.Members, true);

          this.Line(depth, structure.IsClass ? "End Class" : "End Structure");
          break;
        case VnClass type:
          this.Line(depth, $"{type.Modifiers} Class {type.Name}");
          if (type.Base is not null)
            this.Line(depth + 1, "Inherits " + type.Base);
          if (type.Interfaces.Count > 0)
            this.Line(depth + 1, "Implements " + string.Join(", ", type.Interfaces));
          if (type.Members.Count > 0 && (type.Base is not null || type.Interfaces.Count > 0))
            this.Blank();
          this.Members(depth + 1, type.Members, true);
          this.Line(depth, "End Class");
          break;
        case VnInterface type:
          this.Line(depth, $"{type.Modifiers} Interface {type.Name}");
          if (type.Bases.Count > 0)
            this.Line(depth + 1, "Inherits " + string.Join(", ", type.Bases));
          this.Members(depth + 1, type.Members, false);
          this.Line(depth, "End Interface");
          break;
        case VnProperty property:
          var access = property.IsReadOnly ? "ReadOnly " : property.IsWriteOnly ? "WriteOnly " : "";
          this.Line(depth, $"{Prefix(property.Modifiers)}{access}Property {property.Name} As {property.Type}{Implementing(property.Implements)}");
          if (property.Getter is null && property.Setter is null)
            break;

          if (property.Getter is not null) {
            this.Line(depth + 1, "Get");
            this.Statements(depth + 2, property.Getter);
            this.Line(depth + 1, "End Get");
          }

          if (property.Setter is { } setter) {
            this.Line(depth + 1, $"Set(ByVal {setter.Value.Name} As {setter.Value.Type})");
            this.Statements(depth + 2, setter.Body);
            this.Line(depth + 1, "End Set");
          }

          this.Line(depth, "End Property");
          break;
        case VnMethod method:
          var kind = method.Returns is null ? "Sub" : "Function";
          var generic = method.TypeParameter is null ? "" : $"(Of {method.TypeParameter})";
          var parameters = string.Join(", ", method.Parameters.Select(parameter => $"{(parameter.ByRef ? "ByRef" : "ByVal")} {parameter.Name} As {parameter.Type}"));
          this.Line(depth, $"{Prefix(method.Modifiers)}{kind} {method.Name}{generic}({parameters})" + (method.Returns is null ? "" : " As " + method.Returns) + Implementing(method.Implements));
          if (method.IsDeclaration)
            break;

          this.Statements(depth + 1, method.Body);
          this.Line(depth, "End " + kind);
          break;
        default:
          throw new ArgumentException($"The declaration {declaration.GetType().Name} cannot be printed.", nameof(declaration));
      }
    }

    private static string Prefix(string modifiers) => modifiers.Length == 0 ? "" : modifiers + " ";

    private static string Implementing(IReadOnlyList<string> members) => members.Count == 0 ? "" : " Implements " + string.Join(", ", members);

    /// <summary>The members of a type, a blank line before each that has a body where they are set apart.</summary>
    private void Members(int depth, IReadOnlyList<VnDeclaration> members, bool apart) {
      for (var index = 0; index < members.Count; ++index) {
        if (apart && index > 0 && members[index] is not VnField)
          this.Blank();
        this.Declaration(depth, members[index]);
      }
    }

    private void Statements(int depth, IReadOnlyList<VnStatement> statements) {
      foreach (var statement in statements)
        this.Statement(depth, statement);
    }

    private void Statement(int depth, VnStatement statement) {
      this._depth = depth;
      switch (statement) {
        case VnDim dim:
          this.Line(depth, $"Dim {dim.Name} As {dim.Type} = {this.Expression(dim.Value, Top)}");
          break;
        case VnAssign assign:
          this.Line(depth, $"{this.Expression(assign.Target, 12)} {assign.Operator} {this.Expression(assign.Value, Top)}");
          break;
        case VnCallStatement call:
          this.Line(depth, (CanBegin(call.Call) ? "" : "Call ") + this.Expression(call.Call, 12));
          break;
        case VnIf branch:
          this.If(depth, branch, "If");
          this.Line(depth, "End If");
          break;
        case VnSelect select:
          this.Line(depth, "Select Case " + this.Expression(select.Value, Top));
          foreach (var @case in select.Cases) {
            this.Line(depth + 1, "Case " + string.Join(", ", @case.Labels.Select(label => this.Expression(label, Top))));
            this.Statements(depth + 2, @case.Body);
          }

          if (select.Else is not null) {
            this.Line(depth + 1, "Case Else");
            this.Statements(depth + 2, select.Else);
          }

          this.Line(depth, "End Select");
          break;
        case VnDo loop:
          var test = loop.Condition is null ? "" : " While " + this.Expression(loop.Condition, Top);
          this.Line(depth, "Do" + (loop.Post ? "" : test));
          this.Statements(depth + 1, loop.Body);
          this.Line(depth, "Loop" + (loop.Post ? test : ""));
          break;
        case VnExit exit:
          this.Line(depth, "Exit " + exit.Kind);
          break;
        case VnFor loop:
          this.Line(depth, $"For {loop.Name} As {loop.Type} = {this.Expression(loop.First, Top)} To {this.Expression(loop.Last, Top)}" + (loop.Step is null ? "" : " Step " + this.Expression(loop.Step, Top)));
          this.Statements(depth + 1, loop.Body);
          this.Line(depth, "Next");
          break;
        case VnForEach loop:
          this.Line(depth, $"For Each {loop.Name} As {loop.Type} In {this.Expression(loop.Collection, Top)}");
          this.Statements(depth + 1, loop.Body);
          this.Line(depth, "Next");
          break;
        case VnContinue next:
          this.Line(depth, "Continue " + next.Kind);
          break;
        case VnReturn returned:
          this.Line(depth, returned.Value is null ? "Return" : "Return " + this.Expression(returned.Value, Top));
          break;
        case VnThrow thrown:
          this.Line(depth, thrown.Value is null ? "Throw" : "Throw " + this.Expression(thrown.Value, Top));
          break;
        case VnTry attempt:
          this.Line(depth, "Try");
          this.Statements(depth + 1, attempt.Body);
          foreach (var clause in attempt.Catches) {
            this._depth = depth;
            this.Line(depth, $"Catch {clause.Name} As {clause.Type}" + (clause.When is null ? "" : " When " + this.Expression(clause.When, Top)));
            this.Statements(depth + 1, clause.Body);
          }

          if (attempt.Finally is not null) {
            this.Line(depth, "Finally");
            this.Statements(depth + 1, attempt.Finally);
          }

          this.Line(depth, "End Try");
          break;
        case VnLabel label:
          this.Line(0, label.Name + ":");
          break;
        case VnGoTo jump:
          this.Line(depth, "GoTo " + jump.Label);
          break;
        default:
          throw new ArgumentException($"The statement {statement.GetType().Name} cannot be printed.", nameof(statement));
      }
    }

    /// <summary>An <c>If</c> or <c>ElseIf</c> with what follows it; an <c>Else</c> of one <c>If</c> alone goes on as <c>ElseIf</c>.</summary>
    private void If(int depth, VnIf branch, string keyword) {
      this._depth = depth;
      this.Line(depth, $"{keyword} {this.Expression(branch.Condition, Top)} Then");
      this.Statements(depth + 1, branch.Then);
      if (branch.Else is [VnIf nested])
        this.If(depth, nested, "ElseIf");
      else if (branch.Else is { Count: > 0 } statements) {
        this.Line(depth, "Else");
        this.Statements(depth + 1, statements);
      }
    }

    /// <summary>An expression, in parentheses where it binds less tightly than its place needs.</summary>
    public string Expression(VnExpression expression, int needed) {
      var text = this.Bare(expression);
      return Precedence(expression) < needed ? "(" + text + ")" : text;
    }

    private string Bare(VnExpression expression) {
      switch (expression) {
        case VnLiteral literal:
          return literal.Text;
        case VnString text:
          return "\"" + text.Value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        case VnName name:
          return name.Name;
        case VnMember member:
          return this.Expression(member.Target, 12) + "." + member.Name;
        case VnInvoke invoke:
          return this.Expression(invoke.Target, 12) + "(" + string.Join(", ", invoke.Arguments.Select(argument => this.Expression(argument, Top))) + ")";
        case VnUnary { Operator: "-" } negation:
          return "-" + this.Expression(negation.Operand, 10);
        case VnUnary unary:
          return unary.Operator + " " + (unary.Operand is VnBinary ? "(" + this.Bare(unary.Operand) + ")" : this.Expression(unary.Operand, 2));
        case VnBinary binary:
          var binding = Binding(binary.Operator);
          return this.Expression(binary.Left, binding) + " " + binary.Operator + " " + this.Expression(binary.Right, binding + 1);
        case VnTypeOf test:
          return $"TypeOf {this.Expression(test.Operand, 12)} Is {test.Type}";
        case VnTernary choice:
          return $"If({this.Expression(choice.Condition, Top)}, {this.Expression(choice.WhenTrue, Top)}, {this.Expression(choice.WhenFalse, Top)})";
        case VnLambda lambda:
          return this.Lambda(lambda);
        case VnAddressOf procedure:
          return "AddressOf " + this.Expression(procedure.Procedure, 12);
        case VnNew created:
          return $"New {created.Type}(" + string.Join(", ", created.Arguments.Select(argument => this.Expression(argument, Top))) + ")";
        case VnNewArray array:
          // The bound of a new array of arrays stands before the parentheses of its element type: New Integer(n)() {};
          // those of a type argument, as in List(Of Integer()), are part of the type.
          var cut = array.Element.Length;
          while (array.Element.AsSpan(0, cut).EndsWith("()", StringComparison.Ordinal))
            cut -= 2;
          var (head, tail) = (array.Element[..cut], array.Element[cut..]);
          return array.Upper is { } upper ? $"New {head}({this.Expression(upper, Top)}){tail} {{}}" : $"New {head}(){tail} {{" + this.Elements(array.Elements) + "}";
        default:
          throw new ArgumentException($"The expression {expression.GetType().Name} cannot be printed.", nameof(expression));
      }
    }

    /// <summary>A lambda; one of statements goes on over lines of its own, a level deeper than the statement it stands in.</summary>
    private string Lambda(VnLambda lambda) {
      var kind = lambda.Returns is null ? "Sub" : "Function";
      var head = $"{kind}({string.Join(", ", lambda.Parameters.Select(parameter => $"{parameter.Name} As {parameter.Type}"))})";
      if (lambda.Value is { } value)
        return head + " " + this.Expression(value, Top);

      var inside = new Printer(implicitContinuation);
      inside.Line(0, head + (lambda.Returns is null ? "" : " As " + lambda.Returns));
      inside.Statements(this._depth + 1, lambda.Body);
      for (var level = 0; level < this._depth; ++level)
        inside._text.Append(Indent);
      return inside.Text + "End " + kind;
    }

    /// <summary>The elements of an array literal, over several lines when there are many of them.</summary>
    private string Elements(IReadOnlyList<VnExpression> elements) {
      var texts = elements.Select(element => this.Expression(element, Top)).ToList();
      if (texts.Count <= ElementsPerLine)
        return string.Join(", ", texts);

      var separator = implicitContinuation ? ",\n" : ", _\n";
      var lines = texts.Chunk(ElementsPerLine).Select(chunk => Indent + Indent + Indent + string.Join(", ", chunk));
      return (implicitContinuation ? "\n" : " _\n") + string.Join(separator, lines) + (implicitContinuation ? "\n" + Indent + Indent : " _\n" + Indent + Indent);
    }

  }

}
