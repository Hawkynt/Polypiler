using System.Linq;
using System.Text;

namespace DirSpike;

/// <summary>A canonical text of a form, to show that both options built and rewrote the same function.</summary>
public static class Printer {

  public static string Print(IDirForm form) {
    var text = new StringBuilder();
    for (var b = 0; b < form.BlockCount; ++b) {
      text.Append('b').Append(b).Append('(').AppendJoin(", ", form.Params(b).Select(p => $"v{p}: {form.TypeOf(p)}")).AppendLine("):");
      for (var i = 0; i < form.InstructionCount(b); ++i) {
        var inst = form.Instruction(b, i);
        text.Append("  v").Append(inst.Value).Append(" = ").Append(inst.Op).Append(' ').Append(inst.Payload)
          .Append(' ').AppendJoin(", ", inst.Args.Select(a => "v" + a)).Append(" : ").Append(inst.Type).AppendLine();
      }
      var term = form.Terminator(b);
      text.Append("  ").Append(term.Kind).Append(term.Value >= 0 ? " v" + term.Value : "")
        .Append(' ').AppendJoin(", ", term.Edges.Select(e => $"b{e.Target}({string.Join(", ", e.Args.Select(a => "v" + a))})"))
        .Append(term.Labels.Length > 0 ? " [" + string.Join(", ", term.Labels) + "]" : "").AppendLine();
    }
    return text.ToString();
  }

}
