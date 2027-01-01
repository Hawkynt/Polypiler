using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Loops that append a range of an array or a list to a list (#3435).
  private sealed partial class Writer {

    /// <summary>Writes a loop as one append, whose counter is declared in front of it in the same block.</summary>
    /// <param name="statements">The statements of a block.</param>
    /// <param name="index">The position of the loop.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the block.</param>
    /// <returns>Whether the loop is written.</returns>
    private bool TryEmitAppend(IReadOnlyList<IrStmt> statements, int index, StringBuilder text, int indent)
      => CppCounters.CounterOf(statements[index]) is { } counter && statements.Take(index).Any(statement => statement is IrDeclare declare && declare.Local == counter)
        && CppCounters.LoopOf(statements[index], counter) is { } loop && this.TryEmitAppend(statements, index, counter, new IrLocalRef(counter), loop, text, indent);

    /// <summary>
    /// Writes a loop as one append. A list nobody else can hold is given an <c>insert</c> of all elements, and
    /// so is any list of a table or an array of the frame, which are no lists; else the list may be the source itself, and a part may end
    /// outside of it, which <c>ply_append</c> looks after.
    /// What may be <c>null</c> is not touched by a loop without a pass, but for the length it asks for.
    /// </summary>
    private bool TryEmitAppend(IReadOnlyList<IrStmt> statements, int index, IrLocal counter, IrExpr first, IrFor loop, StringBuilder text, int indent) {
      if (this._capturedLocals.Contains(counter) || statements.Skip(index + 1).SelectMany(IrClosures.Named).Contains(counter) || CppAppends.Of(counter, first, loop, this.IsApart) is not { } append)
        return false;

      // Elements that are converted are those of two containers. ply_append takes a part of one type.
      var isConverted = append.List.Type.Element != append.Source.Type.Element;
      if (isConverted ? append.From is not null : this.ElementTypeOf(append.List) != this.ElementTypeOf(append.Source))
        return false;

      var isTable = this._tables.Holds(this.FunctionName, append.Source) || this.FormOf(append.Source) is { Length: not null };
      if (isTable && append.From is not null)
        return false;

      // What a pass shows is not known in front of the first one.
      this._appending = statements[index];
      var (list, source) = (this.EmitHeld(append.List), this.EmitHeld(append.Source));
      this._appending = null;
      var pad = Indent(indent);
      if (append.From is not { } start) {
        if (MayThrow(list))
          text.Append(pad).Append($"if (!{CppText.Member(source, "empty()")})\n").Append(Indent(indent + 1));
        else
          text.Append(pad);
        if (isTable || isConverted || append.Source.Type.IsView || this.IsPrivate(append.List)) {
          text.Append($"{CppText.Member(list, $"insert({CppText.Member(list, "end()")}, {CppText.Member(source, "begin()")}, {CppText.Member(source, "end()")})")};\n");
          return true;
        }

        this.UseHelper(CppHelpers.AppendAll);
        text.Append($"{CppHelpers.AppendAll}({CppText.Alone(list)}, {CppText.Alone(source)});\n");
        return true;
      }

      var (from, end) = (this.EmitExpr(start), this.EmitExpr(append.End));
      if ((MayThrow(list) || MayThrow(source)) && !(start is IrConst { Value: var least } && append.End is IrConst { Value: var most } && least < most))
        text.Append(pad).Append($"if ({from} < {end})\n").Append(Indent(indent + 1));
      else
        text.Append(pad);
      var element = append.Source.Type.IsList ? this.ListElement : CppHelpers.ArrayAt;
      var helper = this.Helper(element, element == CppHelpers.ListItem ? CppHelpers.AppendItems : CppHelpers.Append);
      text.Append($"{helper}({CppText.Alone(list)}, {CppText.Alone(source)}, {CppText.Alone(from)}, {CppText.Alone(end)});\n");
      return true;
    }

    /// <summary>Whether a view is one of a slice: nothing writes what it shows until its last use, so that this is no list a loop appends to.</summary>
    private bool IsApart(IrExpr view) => view is IrLocalRef { Local: var local } && this._slices.Contains((this.FunctionName, local));

    /// <summary>Whether a list is a <c>std::vector</c> in a variable the function declares: no other name is one for it.</summary>
    private bool IsPrivate(IrExpr list) => list is IrLocalRef { Local: var local } && !this._capturedLocals.Contains(local)
      && this._currentFunction is { } function && function.Locals.Contains(local) && this.TypeOf(local).StartsWith("std::vector<", StringComparison.Ordinal);

    /// <summary>Whether what is written for a container tests something for <c>null</c>.</summary>
    private static bool MayThrow(string held)
      => held.Contains(CppHelpers.Deref, StringComparison.Ordinal) || held.Contains(CppHelpers.NonNull, StringComparison.Ordinal);

  }

}
