using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    private void EmitBlockStatements(IrBlock block, StringBuilder text, int indent, int startIndex = 0) {
      var (outer, before) = (this._depth, this._before);
      this._depth = indent;
      var statements = block.Statements.ToArray();
      for (var i = startIndex; i < statements.Length; ++i) {
        this._before = new ArraySegment<IrStmt>(statements, 0, i);
        if (this.TryEmitCounted(block.Statements, i, text, indent))
          ++i;
        else if (this.EmitSwap(block.Statements, i, text, indent) is > 0 and var length)
          i += length - 1;
        else if (!this.TryEmitAppend(block.Statements, i, text, indent) && !this.TryEmitRemoval(block.Statements, i, text, indent))
          this.EmitStatement(block.Statements[i], text, indent);
      }

      (this._depth, this._before) = (outer, before);
    }

    /// <summary>The type of an array in the frame of its function (<see cref="CppFrameArrays"/>).</summary>
    private string FrameArray(string element, int length) {
      this._sourceIncludes.Add("<array>");
      return string.Create(CultureInfo.InvariantCulture, $"std::array<{element}, {length}>");
    }

    private void EmitStatement(IrStmt statement, StringBuilder text, int indent) {
      var pad = Indent(indent);
      switch (statement) {
        // The clause of the loop is the scope of its counter.
        case IrBlock { Statements.Count: 2 } counted when this.TryEmitCounted(counted.Statements, 0, text, indent):
          break;

        case IrBlock inner:
          text.Append(pad).Append("{\n");
          this.EmitBlockStatements(inner, text, indent + 1);
          text.Append(pad).Append("}\n");
          break;

        case IrDeclare { Initializer: IrRef reference } bound:
          text.Append(pad).Append(this.EmitHeldVariable(bound.Local, reference)).Append(";\n");
          break;

        case IrDeclare declare: {
          var name = this.LocalName(declare.Local);
          var unread = this._unread.Contains(declare.Local) ? "[[maybe_unused]] " : "";
          if (this._tables.Holds(this.FunctionName, declare.Local)) {
            text.Append(pad).Append("static ").Append(this.EmitTable(name, declare.Local.Type, this.TableRows(declare.Initializer!, this._elements.Of(this.FunctionName, declare.Local)), CppTables.ListLengths(declare.Initializer)!, narrow: this._elements.Of(this.FunctionName, declare.Local)));
            break;
          }

          if (declare.Initializer is IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } sa) {
            var elemCpp = this.CppType(sa.Type.Element!, inHeader: false);
            var buf = this.Temp("ply_sa");
            text.Append(pad);
            if (this._frames.LengthOf(declare) is { } known) {
              text.Append(this.FrameArray(elemCpp, known)).Append(' ').Append(buf).Append("{};\n");
            } else {
              var vector = $"std::vector<{elemCpp}>";
              text.Append(vector).Append(' ').Append(buf).Append(Constructed(vector, this.EmitNewArray(elemCpp, sa.Arguments[0]))).Append(";\n");
            }

            if (sa.Type.IsPointer) {
              text.Append(pad).Append(unread).Append(elemCpp).Append("* ").Append(name).Append(" = ")
                .Append(buf).Append(".empty() ? nullptr : ").Append(buf).Append(".data();\n");
            } else {
              var spanType = this.CppType(declare.Local.Type, inHeader: false);
              text.Append(pad).Append(unread).Append(spanType).Append(' ').Append(name).Append('(')
                .Append(buf).Append(".data(), ").Append(buf).Append(".size());\n");
            }
            break;
          }

          if (this._exceptions.IsName(declare)) {
            text.Append(pad).Append(unread).Append("const ").Append(this.ReferredException(declare.Local.Type.ClassType!, inHeader: false)).Append("& ").Append(name).Append(" = ").Append(this.EmitAlone(declare.Initializer!)).Append(";\n");
            break;
          }

          if (this._forms.RowOf(this.FunctionName, declare.Local) is { } row) {
            text.Append(pad).Append(unread).Append(this.RowReference(declare.Local)).Append(' ').Append(name).Append(" = ").Append(this.EmitAlone(row)).Append(";\n");
            break;
          }

          if (this.IsInFrame(new IrLocalRef(declare.Local))) {
            text.Append(pad).Append(unread).Append(this.EmitFrameObject(name, (IrNew)declare.Initializer!)).Append(";\n");
            break;
          }

          var type = this.TypeOf(declare.Local);
          if (declare.Initializer is IrCall filled && this.IsFrameFill(filled) && !this._capturedLocals.Contains(declare.Local)) {
            text.Append(pad).Append(unread).Append(type).Append(' ').Append(name).Append("{};\n")
              .Append(pad).Append(name).Append(".fill(").Append(this.EmitGiven(this.FillOf(filled).Value)).Append(");\n");
            break;
          }

          var init = declare.Initializer is { } expr ? this.HeldValue(declare.Local, expr) : this.DefaultValue(declare.Local.Type, this._forms.Of(this.FunctionName, declare.Local));
          // std::make_shared names the type already.
          if (declare.Initializer is { } made && (IsNew(made) || this.IsJoin(made) || this._forms.IsGiven(this.FunctionName, made)) && this.FormOf(made) is { IsShared: true } && !this._capturedLocals.Contains(declare.Local))
            type = "auto";
          if (this._capturedLocals.Contains(declare.Local)) {
            this._sourceIncludes.Add("<memory>");
            text.Append(pad).Append("auto ").Append(name).Append(" = std::make_shared<").Append(type).Append(">(").Append(CppText.Alone(init)).Append(");\n");
          } else if (declare.Initializer is { } zeros && CppFrameArrays.Zeros(zeros) is not null && this.FormOf(zeros) is { Length: not null }) {
            text.Append(pad).Append(unread).Append(this.FrameTypeOf(zeros)).Append(' ').Append(name).Append("{};\n");
          } else if (declare.Initializer is { } sized && this.IsSized(sized)) {
            text.Append(pad).Append(unread).Append(type).Append(' ').Append(name).Append(Constructed(type, init)).Append(";\n");
          } else {
            text.Append(pad).Append(unread).Append(type).Append(' ').Append(name).Append(" = ").Append(declare.Initializer is IrStrConst or IrConst ? this.EmitGiven(declare.Initializer) : Braced(type, CppText.Alone(init))).Append(";\n");
          }
          break;
        }

        case IrAssign assign:
          text.Append(pad).Append(this.EmitAssignment(this.LocalAccess(assign.Local), new IrLocalRef(assign.Local), assign.Value)).Append(";\n");
          break;

        case IrRefStore store:
          text.Append(pad).Append(this.EmitAssignment(this.LocalName(store.Reference), new IrRefLoad(store.Reference), store.Value)).Append(";\n");
          break;

        case IrGlobalAssign globalAssign:
          text.Append(pad).Append(this.EmitAssignment(this._globalNames[globalAssign.Global], new IrGlobalRef(globalAssign.Global), globalAssign.Value)).Append(";\n");
          break;

        case IrStore store:
          var element = new IrArrayLoad(store.Array, store.Index);
          text.Append(pad).Append(this.EmitAssignment(this.EmitArrayLoad(element), element, store.Value)).Append(";\n");
          break;

        case IrFieldStore fieldStore:
          this.EmitFieldStore(fieldStore, text, indent);
          break;

        // A table given from object to object is a constant (#4581): what is left of it is the test of the object.
        case IrExprStmt { Expression: IrFieldLoad { Field: var field, Target: var holder } } when this._fieldTables.ContainsKey(field):
          if (!this.IsPresent(holder))
            text.Append(pad).Append("static_cast<void>(").Append(this.EmitPresent(holder, this.EmitAlone(holder))).Append(");\n");
          break;

        // A value nobody reads: g++ warns of a statement without an effect, and of a parameter without a use.
        case IrExprStmt { Expression: var value } when IrPurity.IsPure(value):
          text.Append(pad).Append("static_cast<void>(").Append(this.EmitAlone(value)).Append(");\n");
          break;

        case IrExprStmt { Expression: var value }:
          text.Append(pad).Append(this.EmitUnread(value)).Append(";\n");
          break;

        case IrIf write when this.PutOf(write) is { } put:
          this.EmitPut(put, text, indent);
          break;

        case IrIf @if:
          this.EmitIf(@if, text, indent);
          break;

        case IrWhile @while:
          if (this._fronts.Of(@while) is { } front) {
            this.EmitFront(@while, front, text, indent);
            break;
          }

          text.Append(pad).Append("while (").Append(this.EmitCondition(@while.Condition)).Append(") {\n");
          this.EmitBlockStatements(@while.Body, text, indent + 1);
          text.Append(pad).Append("}\n");
          break;

        case IrDoWhile doWhile:
          text.Append(pad).Append("do {\n");
          this.EmitBlockStatements(doWhile.Body, text, indent + 1);
          text.Append(pad).Append("} while (").Append(this.EmitCondition(doWhile.Condition)).Append(");\n");
          break;

        case IrFor @for:
          this.EmitFor(@for, text, indent);
          break;

        case IrSwitch @switch:
          this.EmitSwitch(@switch, text, indent);
          break;

        case IrBreak:
          text.Append(pad).Append("break;\n");
          break;

        case IrContinue:
          text.Append(pad).Append("continue;\n");
          break;

        case IrReturn ret:
          if (this._asyncElementType is { } asyncElem) {
            if (asyncElem.Representation == IrType.Void)
              text.Append(pad).Append("return PlyTask<void>::completed();\n");
            else
              text.Append(pad).Append("return PlyTask<").Append(this.CppType(asyncElem, inHeader: false, this._forms.ResultOf(this._currentFunction!)?.Element))
                .Append(">::from_result(").Append(this.EmitAlone(ret.Value!)).Append(");\n");
          } else if (ret.Value is { } copy && this.FormOf(copy) is not { IsShared: true } && this.LastUseOf(copy) is { } returned) {
            // C++ moves a variable it returns.
            text.Append(pad).Append("return ").Append(this.EmitRead(returned)).Append(";\n");
          } else if (ret.Value is { } val) {
            text.Append(pad).Append("return ").Append(Braced(this.TypeOf(val), this.EmitGiven(val))).Append(";\n");
          } else {
            text.Append(pad).Append("return;\n");
          }
          break;

        case IrThrow @throw:
          text.Append(pad).Append(this.EmitThrow(@throw, @throw.Exception)).Append(";\n");
          break;

        case IrRethrow:
          text.Append(pad).Append("throw;\n");
          break;

        case IrTry @try:
          this.EmitTry(@try, text, indent);
          break;

        case IrForEachCollection each:
          this.EmitForEachCollection(each, text, indent);
          break;

        case IrForEachSequence eachSeq:
          this.EmitForEachSequence(eachSeq, text, indent);
          break;

        case IrYield yieldStmt:
          text.Append(pad).Append(this._seqVecName).Append(".push_back(").Append(yieldStmt.Value is IrConst ? this.EmitGiven(yieldStmt.Value) : this.EmitAlone(yieldStmt.Value)).Append(");\n");
          break;

        case IrYieldBreak:
          text.Append(pad).Append("return ").Append(this._seqVecName).Append(";\n");
          break;

        case IrYieldFrom yieldFrom: {
          this._sourceIncludes.Add("<utility>");
          var itemVar = this.Temp("ply_item");
          text.Append(pad).Append("for (auto&& ").Append(itemVar).Append(" : ").Append(CppText.Operand(this.EmitExpr(yieldFrom.Sequence))).Append("()) {\n");
          text.Append(Indent(indent + 1)).Append(this._seqVecName).Append(".push_back(std::move(").Append(itemVar).Append("));\n");
          text.Append(pad).Append("}\n");
          break;
        }

        case IrUsing @using:
          this.EmitUsing(@using, text, indent);
          break;

        case IrWriteLine write:
          this._sourceIncludes.Add("<iostream>");
          text.Append(pad).Append("std::cout << ").Append(this.EmitWritten(write.Value)).Append(" << '\\n';\n");
          break;

        default:
          this.ReportUnsupportedConstruct(statement.GetType().Name);
          break;
      }
    }

    private void EmitFieldStore(IrFieldStore store, StringBuilder text, int indent) {
      var pad = Indent(indent);
      if (store.Target.Type.IsObject) {
        this.EmitClassFieldStore(store, text, indent);
        return;
      }
      text.Append(pad).Append(this.EmitAssignment(CppText.Member(this.EmitExpr(store.Target), this._fieldNames[store.Field]), new IrFieldLoad(store.Target, store.Field), store.Value)).Append(";\n");
    }

    /// <summary>Writes a choice; a branch that is empty is not written where the test of the other one says as much (#3451).</summary>
    private void EmitIf(IrIf @if, StringBuilder text, int indent) {
      var pad = Indent(indent);
      var current = @if;
      text.Append(pad);
      while (true) {
        var isElseAlone = current is { Then.Statements: [], Else.Statements: not ([] or [IrIf]) };
        text.Append("if (").Append(isElseAlone ? CppText.Condition(CppText.Not(this.EmitExpr(current.Condition))) : this.EmitCondition(current.Condition)).Append(") {\n");
        this.EmitBlockStatements(isElseAlone ? current.Else! : current.Then, text, indent + 1);
        text.Append(pad).Append('}');
        if (isElseAlone || current.Else is not { Statements: [_, ..] } otherwise)
          break;

        text.Append(" else ");
        if (otherwise.Statements is [IrIf nested] && this.PutOf(nested) is null) {
          current = nested;
          continue;
        }

        text.Append("{\n");
        this.EmitBlockStatements(otherwise, text, indent + 1);
        text.Append(pad).Append('}');
        break;
      }

      text.Append('\n');
    }

    private void EmitFor(IrFor @for, StringBuilder text, int indent) {
      if (this.TryEmitStepped(@for, "", text, indent))
        return;

      var pad = Indent(indent);
      var cond = this.EmitCondition(@for.Condition);
      var capturedPerIter = @for.PerIteration.Where(this._capturedLocals.Contains).ToList();
      if (capturedPerIter.Count == 0 && @for.Step.Statements.Count == 0) {
        text.Append(pad).Append("while (").Append(cond).Append(") {\n");
      } else {
        var stepCode = new StringBuilder();
        foreach (var local in capturedPerIter) {
          this._sourceIncludes.Add("<memory>");
          var name = this.LocalName(local);
          var cppType = this.TypeOf(local);
          stepCode.Append(name).Append(" = std::make_shared<").Append(cppType).Append(">(*").Append(name).Append("); ");
        }
        this.EmitBlockStatements(@for.Step, stepCode, 0);
        var flat = stepCode.ToString().Replace("\n", " ", StringComparison.Ordinal).Trim();
        text.Append(pad).Append("for (; ").Append(cond).Append("; [&]() { ").Append(flat).Append(" }()) {\n");
      }
      this.EmitBlockStatements(@for.Body, text, indent + 1);
      text.Append(pad).Append("}\n");
    }

    private void EmitSwitch(IrSwitch @switch, StringBuilder text, int indent) {
      var pad = Indent(indent);
      var casePad = Indent(indent + 1);
      var selType = @switch.Value.Type;
      text.Append(pad).Append("switch (").Append(this.EmitAlone(@switch.Value)).Append(") {\n");
      var hasDefault = false;
      foreach (var section in @switch.Sections) {
        foreach (var label in section.Labels)
          text.Append(casePad).Append("case ").Append(this.FormatScalarConstant(selType, label)).Append(":\n");
        if (section.IsDefault) {
          hasDefault = true;
          text.Append(casePad).Append("default:\n");
        }
        text.Append(casePad).Append("{\n");
        var body = section.Body;
        while (body.Statements is [IrBlock only])
          body = only;
        this.EmitBlockStatements(body, text, indent + 2);
        if (!Ends(body))
          text.Append(Indent(indent + 2)).Append("break;\n");
        text.Append(casePad).Append("}\n");
      }
      if (!hasDefault)
        text.Append(casePad).Append("default:\n").Append(Indent(indent + 2)).Append("break;\n");
      text.Append(pad).Append("}\n");
    }

    /// <summary>Whether a section of a <c>switch</c> ends with a statement (#4693). A loop and a <c>try</c> count as going on, whatever is in them.</summary>
    private static bool Ends(IrStmt statement) => statement switch {
      IrBreak or IrContinue or IrReturn or IrThrow or IrRethrow => true,
      IrBlock block => block.Statements.Any(Ends),
      IrIf { Else: { } otherwise } choice => Ends(choice.Then) && Ends(otherwise),
      _ => false
    };

    private void EmitTry(IrTry @try, StringBuilder text, int indent) {
      var pad = Indent(indent);
      if (@try.Finally is { } final) {
        var mayThrow = this._throws.MayThrow(final);
        text.Append(pad).Append("{\n");
        var guardVar = this.Temp("ply_guard");
        text.Append(Indent(indent + 1)).Append("auto ").Append(guardVar).Append(" = ").Append(this.Guard(mayThrow)).Append("([&]() {\n");
        this.EmitBlockStatements(final, text, indent + 2);
        text.Append(Indent(indent + 1)).Append("});\n");
        this.EmitGuarded(guardVar, mayThrow, text, indent + 1, inner => {
          if (@try.Catches.Count > 0)
            this.EmitTryCatches(@try, text, inner);
          else
            this.EmitBlockStatements(@try.Body, text, inner);
        });
        text.Append(pad).Append("}\n");
        return;
      }

      this.EmitTryCatches(@try, text, indent);
    }

    private string Guard(bool mayThrow) => this.Helper(mayThrow ? CppHelpers.ThrowingGuard : CppHelpers.ScopeGuard);

    /// <summary>Writes what a guard stands in front of; one whose block may throw runs in a handler where an exception is on its way (#4171).</summary>
    private void EmitGuarded(string guard, bool mayThrow, StringBuilder text, int indent, Action<int> body) {
      if (!mayThrow) {
        body(indent);
        return;
      }

      var pad = Indent(indent);
      text.Append(pad).Append("try {\n");
      body(indent + 1);
      text.Append(pad).Append("} catch (...) {\n").Append(pad).Append("  ").Append(guard).Append(".run();\n").Append(pad).Append("  throw;\n").Append(pad).Append("}\n");
    }

    private void EmitForEachCollection(IrForEachCollection each, StringBuilder text, int indent) {
      var pad = Indent(indent);
      var innerPad = Indent(indent + 1);
      var used = CollectReferencedLocals(each.Body);
      var collection = this.EmitHeld(each.Collection);
      // What a call gives back by value, or what is made here, nobody else has.
      var isShared = this.FormOf(each.Collection) is { IsShared: true };
      var walk = isShared || each.Collection is not (IrCall or IrMethodCall or IrInvoke or IrCollection { Op: not IrCollectionOp.ListGet }) ? this._walks.Of(this._currentFunction!, each) : CppWalk.Plain;
      if (isShared) {
        // The loop walks the collection it began with, whatever the place it was read from is given meanwhile.
        var walked = this.Temp("ply_walked");
        text.Append(pad).Append("const auto ").Append(walked).Append(" = ").Append(this.EmitAlone(each.Collection)).Append(";\n");
        collection = this.FormOf(each.Collection)!.MayBeNull && !this.IsPresent(each.Collection) ? $"{CppHelpers.Deref}({walked})" : $"*{walked}";
      } else if (walk != CppWalk.Plain && each.Collection is not (IrLocalRef or IrGlobalRef or IrRefLoad or IrFieldLoad { Target: IrLocalRef })) {
        // The range of a helper refers to what it goes through, which has to last as long as the loop.
        var walked = this.Temp("ply_walked");
        text.Append(pad).Append("const auto& ").Append(walked).Append(" = ").Append(CppText.Alone(collection)).Append(";\n");
        collection = walked;
      }

      if (each.Collection.Type.IsList) {
        var elem = each.Element!;
        var elemType = this.TypeOf(elem);
        var attr = used.Contains(elem) ? "" : "[[maybe_unused]] ";
        if (this._capturedLocals.Contains(elem)) {
          this._sourceIncludes.Add("<memory>");
          var raw = this.Temp("ply_el");
          text.Append(pad).Append("for (const auto& ").Append(raw).Append(" : ").Append(this.Walked(each, walk, collection)).Append(") {\n");
          text.Append(innerPad).Append(attr).Append("auto ").Append(this.LocalName(elem)).Append(" = std::make_shared<").Append(elemType).Append(">(").Append(raw).Append(");\n");
        } else {
          text.Append(pad).Append("for (").Append(attr).Append(elemType).Append(' ').Append(this.LocalName(elem)).Append(" : ").Append(this.Walked(each, walk, collection)).Append(") {\n");
        }
        this.EmitBlockStatements(each.Body, text, indent + 1);
        text.Append(pad).Append("}\n");
        return;
      }

      var entryVar = this.Temp("ply_e");
      text.Append(pad).Append("for (const auto& ").Append(entryVar).Append(" : ").Append(this.Walked(each, walk, collection)).Append(") {\n");
      text.Append(innerPad).Append("if (!").Append(entryVar).Append(".occupied) continue;\n");
      if (each.Element is { } keyLocal) {
        var keyType = this.TypeOf(keyLocal);
        var attr = used.Contains(keyLocal) ? "" : "[[maybe_unused]] ";
        if (this._capturedLocals.Contains(keyLocal)) {
          this._sourceIncludes.Add("<memory>");
          text.Append(innerPad).Append(attr).Append("auto ").Append(this.LocalName(keyLocal)).Append(" = std::make_shared<").Append(keyType).Append(">(").Append(entryVar).Append(".key);\n");
        } else {
          text.Append(innerPad).Append(attr).Append(keyType).Append(' ').Append(this.LocalName(keyLocal)).Append(" = ").Append(entryVar).Append(".key;\n");
        }
      }
      if (each.Value is { } valLocal) {
        var valType = this.TypeOf(valLocal);
        var attr = used.Contains(valLocal) ? "" : "[[maybe_unused]] ";
        if (this._capturedLocals.Contains(valLocal)) {
          this._sourceIncludes.Add("<memory>");
          text.Append(innerPad).Append(attr).Append("auto ").Append(this.LocalName(valLocal)).Append(" = std::make_shared<").Append(valType).Append(">(").Append(entryVar).Append(".value);\n");
        } else {
          text.Append(innerPad).Append(attr).Append(valType).Append(' ').Append(this.LocalName(valLocal)).Append(" = ").Append(entryVar).Append(".value;\n");
        }
      }
      this.EmitBlockStatements(each.Body, text, indent + 1);
      text.Append(pad).Append("}\n");
    }

    /// <summary>What a loop over a collection goes through: the elements themselves, or a range that stands a change of them (#4932, #4936).</summary>
    private string Walked(IrForEachCollection each, CppWalk walk, string collection) {
      var isList = each.Collection.Type.IsList;
      var items = isList ? CppText.Alone(collection) : CppText.Member(collection, "entries");
      switch (walk) {
        case CppWalk.Live:
          return $"{this.Helper(CppHelpers.LiveWalk)}({items})";
        case CppWalk.Checked:
          return $"{this.Helper(CppHelpers.CheckedWalk)}({items}{(isList ? "" : ", " + CppText.Member(collection, "count_"))})";
        case CppWalk.Refused:
          this.ReportUnsupportedConstruct($"a loop over a {each.Collection.Type} whose body may {(isList ? "write an element of such a list, or both lengthen and shorten it" : "both add a key to such a collection and remove one")}");
          return items;
        default:
          return items;
      }
    }

    private void EmitForEachSequence(IrForEachSequence each, StringBuilder text, int indent) {
      var pad = Indent(indent);
      var used = CollectReferencedLocals(each.Body);
      var elem = each.Element;
      var elemType = this.TypeOf(elem);
      var attr = used.Contains(elem) ? "" : "[[maybe_unused]] ";
      if (this._capturedLocals.Contains(elem)) {
        this._sourceIncludes.Add("<memory>");
        var raw = this.Temp("ply_el");
        text.Append(pad).Append("for (const auto& ").Append(raw).Append(" : ").Append(CppText.Operand(this.EmitExpr(each.Sequence))).Append("()) {\n");
        text.Append(Indent(indent + 1)).Append(attr).Append("auto ").Append(this.LocalName(elem)).Append(" = std::make_shared<").Append(elemType).Append(">(").Append(raw).Append(");\n");
      } else {
        text.Append(pad).Append("for (").Append(attr).Append(elemType).Append(' ').Append(this.LocalName(elem)).Append(" : ").Append(CppText.Operand(this.EmitExpr(each.Sequence))).Append("()) {\n");
      }
      this.EmitBlockStatements(each.Body, text, indent + 1);
      text.Append(pad).Append("}\n");
    }

    private void EmitUsing(IrUsing @using, StringBuilder text, int indent) {
      var pad = Indent(indent);
      text.Append(pad).Append("{\n");
      var resName = this.LocalName(@using.Resource);
      var resType = this.CppType(@using.Resource.Type, inHeader: false);
      text.Append(Indent(indent + 1)).Append(resType).Append(' ').Append(resName).Append(" = ").Append(this.EmitAlone(@using.Initializer)).Append(";\n");
      var mayThrow = this._throws.MayThrow(@using.DisposeCall);
      var guardVar = this.Temp("ply_dispose");
      var methodName = this._methodNames[@using.Dispose];
      text.Append(Indent(indent + 1)).Append("auto ").Append(guardVar).Append(" = ").Append(this.Guard(mayThrow))
        .Append("([&]() { if (").Append(resName).Append(" != nullptr) ").Append(resName).Append("->").Append(methodName).Append("(); });\n");
      this.EmitGuarded(guardVar, mayThrow, text, indent + 1, inner => this.EmitBlockStatements(@using.Body, text, inner));
      text.Append(pad).Append("}\n");
    }

  }

}
