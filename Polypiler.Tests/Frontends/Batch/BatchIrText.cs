using System.Linq;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Batch;

/// <summary>
/// The IR as text, one statement per line, extended over <see cref="IrText"/> with the statements of the
/// structured form: loops, blocks (<c>do</c> … <c>while false</c>), <c>break</c> and <c>continue</c>, and a
/// switch as <c>switch value</c> followed by its sections as <c>case 1, 2</c> / <c>default</c> with the body
/// indented below. The Batch frontend structures its label graph (<c>Polypiler.Core.Frontends.Batch.Flow</c>),
/// so its goldens must pin that structure, and an irreducible graph's dispatch loop case by case; the
/// renderer is kept here so the sealed goldens never drift with the shared one.
/// </summary>
internal static class BatchIrText {

  /// <summary>Every function of a module.</summary>
  public static string Of(IrModule module) {
    var text = new StringBuilder();
    foreach (var function in module.Functions) {
      text.Append($"fn {function.Name}({string.Join(", ", function.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"))}) : {function.ReturnType}\n");
      Block(text, function.Body, 1);
    }

    return text.ToString();
  }

  private static void Block(StringBuilder text, IrBlock block, int depth) {
    foreach (var statement in block.Statements)
      Statement(text, statement, depth);
  }

  private static void Statement(StringBuilder text, IrStmt statement, int depth) {
    var indent = new string(' ', 2 * depth);
    switch (statement) {
      case IrBlock block:
        text.Append(indent).Append("{\n");
        Block(text, block, depth + 1);
        text.Append(indent).Append("}\n");
        break;
      case IrIf conditional:
        text.Append(indent).Append($"if {IrText.Of(conditional.Condition)}\n");
        Block(text, conditional.Then, depth + 1);
        if (conditional.Else is not null) {
          text.Append(indent).Append("else\n");
          Block(text, conditional.Else, depth + 1);
        }

        break;
      case IrWhile loop:
        text.Append(indent).Append($"while {IrText.Of(loop.Condition)}\n");
        Block(text, loop.Body, depth + 1);
        break;
      case IrDoWhile loop:
        text.Append(indent).Append("do\n");
        Block(text, loop.Body, depth + 1);
        text.Append(indent).Append($"while {IrText.Of(loop.Condition)}\n");
        break;
      case IrSwitch choice:
        text.Append(indent).Append($"switch {IrText.Of(choice.Value)}\n");
        foreach (var section in choice.Sections) {
          text.Append(indent).Append(section.IsDefault ? "default\n" : $"case {string.Join(", ", section.Labels)}\n");
          Block(text, section.Body, depth + 1);
        }

        break;
      default:
        text.Append(indent).Append(statement switch {
          IrDeclare declare => $"var {declare.Local.Type} {declare.Local.Name}" + (declare.Initializer is null ? "" : " = " + IrText.Of(declare.Initializer)),
          IrAssign assign => $"{assign.Local.Name} = {IrText.Of(assign.Value)}",
          IrStore store => $"{IrText.Of(store.Array)}[{IrText.Of(store.Index)}] = {IrText.Of(store.Value)}",
          IrExprStmt expression => IrText.Of(expression.Expression),
          IrBreak => "break",
          IrContinue => "continue",
          IrReturn returned => "return" + (returned.Value is null ? "" : " " + IrText.Of(returned.Value)),
          _ => statement.GetType().Name
        }).Append('\n');
        break;
    }
  }

}
