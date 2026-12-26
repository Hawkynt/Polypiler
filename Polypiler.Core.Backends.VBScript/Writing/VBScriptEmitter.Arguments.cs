using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The arguments of a call. VBScript passes a variable <c>ByRef</c> and the property of an object as a
  /// temporary, so an array whose variable has a buffer or a cell (<c>a.Data</c>, <c>a.Val</c>) goes to a
  /// parameter the callee changes through a variable that is written back after the call (#3468).
  /// </summary>
  private sealed partial class Writer {

    private static IReadOnlyList<IrFunction> Callees(IrFunction? callee) => callee is null ? [] : [callee];

    /// <summary>The arguments of a call, a shared array as its holder where the parameter shares it.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="callees">The functions the call may run, the one named first; none where it is not of the module.</param>
    /// <param name="offset">The position of the first argument among the parameters.</param>
    /// <param name="back">Receives the statements that write the changed arrays back after the call.</param>
    /// <param name="pre">The prelude.</param>
    /// <param name="indent">The indentation.</param>
    private List<string> EmitCallArguments(IReadOnlyList<IrExpr> arguments, IReadOnlyList<IrFunction> callees, int offset, List<string> back, StringBuilder pre, int indent) {
      object? Slot(int index) => callees.Count > 0 && index + offset < callees[0].Parameters.Count ? callees[0].Parameters[index + offset] : null;
      var texts = arguments.Select((argument, index) => this.IsShared(Slot(index))
        ? this.EmitHolder(argument, pre, indent)
        : this.CopyIfStruct(argument.Type, this.EmitExpr(argument, pre, indent), pre, indent)).ToList();
      // Taken after every argument has been evaluated; one variable for an array passed twice, which is one array to the callee.
      foreach (var local in this.ChangedByCall(arguments, callees, offset)) {
        var copy = this.EmitCopyToWriteBack(local, back, pre, indent);
        for (var index = 0; index < texts.Count; ++index)
          if (ReferenceEquals(this.HeldInProperty(arguments[index]), local))
            texts[index] = copy;
      }

      return texts;
    }

    /// <summary>Whether a body gives its array parameter another array, which is not the caller's: a <c>ByRef</c> parameter would replace the caller's (#3469).</summary>
    private static bool IsReplaced(IrBlock body, IrLocal parameter)
      => parameter.Type.IsArray && Blocks(body).SelectMany(block => block.Statements).SelectMany(Assigned).Contains(parameter);

    /// <summary>
    /// How a parameter that holds a VBScript array is passed: <c>ByRef</c>, so that a change reaches the caller, or
    /// <c>ByVal</c> where the body only gives it another array. One it changes as well is shared.
    /// </summary>
    private static string ArrayPassing(IrBlock body, IrLocal parameter) => IsReplaced(body, parameter) ? "ByVal" : "ByRef";

    /// <summary>The parameter of an array a closure captures, whose cell gives the caller what the body changed when it ends.</summary>
    private string CellParameter(IrBlock body, IrLocal parameter, string rawName, string name) {
      if (!parameter.Type.IsArray || this.IsShared(parameter))
        return "ByVal " + rawName;
      var passing = ArrayPassing(body, parameter);
      if (passing == "ByRef" && this.IsChanged(parameter))
        this._arrayParamSyncs.Add($"{rawName} = {name}.Val\n");
      return $"{passing} {rawName}";
    }

    /// <summary>The variable of an array VBScript reads from the property of its buffer or its cell, or <see langword="null"/>.</summary>
    private IrLocal? HeldInProperty(IrExpr argument)
      => argument is IrLocalRef { Local: var local } && local.Type.IsArray && !this.IsShared(local) && (this._arrayBoxedLocals.Contains(local) || this._boxedLocals.Contains(local)) ? local : null;

    /// <summary>A variable that holds the array of a local during a call and is written back after it.</summary>
    private string EmitCopyToWriteBack(IrLocal local, List<string> back, StringBuilder pre, int indent) {
      var (place, copy, pad) = (this.EmitLocalRead(local), this.NewTemp("ply_a"), Indent(indent));
      pre.Append(pad).Append(copy).Append(" = ").Append(place).Append('\n');
      back.Add($"{pad}{place} = {copy}\n");
      return copy;
    }

    /// <summary>The arrays held in a property that a function a call may run changes through its parameter.</summary>
    private HashSet<IrLocal> ChangedByCall(IReadOnlyList<IrExpr> arguments, IReadOnlyList<IrFunction> callees, int offset)
      => new(arguments.Where((argument, index) => this.HeldInProperty(argument) is not null && callees.Any(callee => !OnlyRead(callee, callee.Parameters[index + offset])))
        .Select(argument => ((IrLocalRef)argument).Local), ReferenceEqualityComparer.Instance);

    /// <summary>Whether a call runs in the prelude, as arrays are written back after it.</summary>
    private bool WritesBack(IrExpr call) => call switch {
      IrCall direct => this.ChangedByCall(direct.Arguments, Callees(this._functionMap.GetValueOrDefault(direct.Function)), 0).Count > 0,
      IrNew created => this.ChangedByCall(created.Arguments, Callees(this._functionMap.GetValueOrDefault(created.Constructor.Function)), 1).Count > 0,
      _ => false
    };

    /// <summary>The text of a call; one whose arrays are written back has run in the prelude, and its text is the variable that holds the result, or nothing for none.</summary>
    private string WrittenBack(IrExpr node, string call, List<string> back, StringBuilder pre, int indent) {
      if (back.Count == 0)
        return call;

      var pad = Indent(indent);
      var result = "";
      if (node.Type.Representation == IrType.Void)
        this.EmitCallStatement(call, pre, pad);
      else
        pre.Append(this.IsSharedArray(node) ? SetHolder(result = this.NewTemp("ply_r"), call, pad) : this.Store(node.Type, result = this.NewTemp("ply_r"), call, pad));
      // Written back also where the call raised: the caller sees what it changed before.
      pre.AppendJoin("", back);
      this.LeaveOnRaise(pre, pad);
      return result;
    }

    /// <summary>A call as a statement; nothing for one that has run already.</summary>
    private void EmitCallStatement(string call, StringBuilder text, string pad) {
      if (call.Length > 0 && !IsTemporary(call))
        text.Append(pad).Append("Call ").Append(call).Append('\n');
    }

  }

}
