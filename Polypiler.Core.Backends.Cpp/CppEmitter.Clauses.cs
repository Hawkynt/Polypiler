using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The clauses of a <c>try</c> and the library classes they select by (#4139). The classes of <c>std</c> are fewer than those of
/// the IR and derive from each other in another way, so a library class a module asks for has a class of its own, derived from the
/// one of <c>std</c> it is thrown as elsewhere; the operations of the helpers throw that one too.
/// </summary>
public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The names of the library classes that have a class of their own in the module.</summary>
    private readonly Dictionary<IrClassType, string> _libraryNames = new(ReferenceEqualityComparer.Instance);

    [GeneratedRegex("""throw std::(?<type>\w+)\("(?<message>[^"]*)"\)""")]
    private static partial Regex LibraryThrow();

    /// <summary>Names the library classes the module asks for; they give way to its own types.</summary>
    private void AssignLibraryExceptions(HashSet<string> takenTypes) {
      foreach (var type in this._exceptions.Asked) {
        var name = CppNaming.Free(type.Name, takenTypes.Contains);
        takenTypes.Add(name);
        this._libraryNames[type] = name;
      }
    }

    /// <summary>The library classes the module asks for, in front of everything that throws or names one.</summary>
    private string LibraryExceptions() {
      var text = new StringBuilder();
      foreach (var type in this._exceptions.Asked) {
        this._headerIncludes.Add("<stdexcept>");
        var above = StdException(type);
        text.Append("class ").Append(this._libraryNames[type]).Append(" : public ").Append(above).Append(" {\npublic:\n  using ").Append(above).Append("::").Append(above["std::".Length..]).Append(";\n};\n\n");
      }

      return text.ToString();
    }

    /// <summary>The class of <c>std</c> that stands for a library class where nothing asks for it.</summary>
    private static string StdException(IrClassType type) => type.Name switch {
      "OverflowException" => "std::overflow_error",
      "DivideByZeroException" => "std::domain_error",
      "IndexOutOfRangeException" or "ArgumentOutOfRangeException" or "KeyNotFoundException" => "std::out_of_range",
      "ArgumentException" or "FormatException" => "std::invalid_argument",
      "InvalidOperationException" or "AssertionException" => "std::logic_error",
      _ => "std::runtime_error"
    };

    /// <summary>The code of a helper, whose throws are those of the classes of the module.</summary>
    private string HelperCode(string helper) {
      if (helper == CppHelpers.PlyVariant)
        return this.VariantCode();

      var code = helper == CppHelpers.ArrayAt && this._hasWideIndex ? CppHelpers.WideArrayAt : CppHelpers.Get(helper, this._isWide).Code;
      if (helper is CppHelpers.LoadEndian or CppHelpers.LoadView && this._hasWideIndex)
        code = code.Replace("std::int32_t offset", "std::int64_t offset", StringComparison.Ordinal);
      if (this._libraryNames.Count == 0)
        return code;
      if (helper == CppHelpers.ListTake)
        code = code.Replace(CppHelpers.ArrayAt + "(", this.ListElement + "(", StringComparison.Ordinal);

      return LibraryThrow().Replace(code, thrown => this.LibraryThrown(CppHelpers.Thrown(helper, thrown.Groups["type"].Value, thrown.Groups["message"].Value), thrown.Groups["message"].Value));
    }

    private string LibraryThrown(IrClassType type, string message) => $"throw {this._libraryNames.GetValueOrDefault(type) ?? StdException(type)}(\"{message}\")";

    /// <summary>The access to an element of a list: one outside of it is another exception than one outside of an array, which counts only where a module asks.</summary>
    private string ListElement => this.TellsRangesApart ? CppHelpers.ListItem : CppHelpers.ArrayAt;

    /// <summary>Whether the module asks for one of the two exceptions that are both <c>std::out_of_range</c>.</summary>
    private bool TellsRangesApart => this._libraryNames.ContainsKey(IrExceptionClass.ArgumentOutOfRangeException) || this._libraryNames.ContainsKey(IrExceptionClass.IndexOutOfRangeException);

    /// <summary>The helper of an access to a number in bytes: one outside of a view is another exception than one outside of an array, which counts only where a module asks.</summary>
    private string EndianAccess(IrIntrinsic access, string ofBytes, string ofView)
      => this.Helper(IrViews.IsEndianOnView(access) && this.TellsRangesApart ? [ofBytes, ofView] : [ofBytes]);

    /// <summary>
    /// The class a reference to an exception has. The library classes below <c>ArithmeticException</c> and <c>ArgumentException</c>
    /// derive from other classes of <c>std</c> than these do, so that only <c>std::exception</c> is above them all.
    /// </summary>
    private string ReferredException(IrClassType type, bool inHeader) => this.ExceptionCppType(CppExceptions.IsSplit(type) ? IrExceptionClass.Exception : type, inHeader);

    /// <summary>A pointer to what a text names: <c>p</c> for <c>*p</c>.</summary>
    private static string AddressOf(string text) => CppText.Alone(text) is ['*', .. var pointer] ? pointer : "&" + CppText.Operand(text);

    /// <summary>Whether an exception is of a class, which the type of its name does not answer.</summary>
    private string IsOfClass(IrClassType type, string address) {
      this._sourceIncludes.Add("<typeinfo>");
      var tests = CppExceptions.Parts(type).Select(part => $"dynamic_cast<const {this.ExceptionCppType(part, inHeader: false)}*>({address}) != nullptr");
      return $"({string.Join(" || ", tests)})";
    }

    private void EmitTryCatches(IrTry @try, StringBuilder text, int indent) {
      var pad = Indent(indent);
      text.Append(pad).Append("try {\n");
      this.EmitBlockStatements(@try.Body, text, indent + 1);
      var clauses = @try.Catches;
      for (var index = 0; index < clauses.Count; ++index) {
        var clause = clauses[index];
        if (index + 1 < clauses.Count && NeedsSelection(clause, clauses.Skip(index + 1))) {
          this.EmitSelection([.. clauses.Skip(index)], text, indent);
          break;
        }

        this.EmitHandler(clause, text, indent);
      }

      text.Append(pad).Append("}\n");
    }

    /// <summary>
    /// Whether a handler of its own would keep an exception from a clause behind it: one that is not of the class, or one its
    /// filter leaves, which a <c>throw;</c> takes out of the whole <c>try</c>.
    /// </summary>
    private static bool NeedsSelection(IrCatch clause, IEnumerable<IrCatch> behind)
      => CppExceptions.IsSplit(clause.Class) || clause.Filter is not null && behind.Any(other => other.Class.DerivesFrom(clause.Class) || clause.Class.DerivesFrom(other.Class));

    private bool IsChanged(IrCatch clause) => clause.Local is { } caught && this._exceptions.IsChanged(this.FunctionName, caught);

    private void EmitHandler(IrCatch clause, StringBuilder text, int indent) {
      var inner = Indent(indent + 1);
      var isSplit = CppExceptions.IsSplit(clause.Class);
      var name = clause.Local is { } local ? this.LocalName(local) : isSplit ? this.Temp("ply_caught") : null;
      text.Append(Indent(indent)).Append("} catch (").Append(this.IsChanged(clause) ? "" : "const ").Append(this.ReferredException(clause.Class, inHeader: false)).Append('&');
      if (name is not null)
        text.Append(' ').Append(name);
      text.Append(") {\n");
      if (isSplit)
        text.Append(inner).Append("if (!").Append(this.IsOfClass(clause.Class, "&" + name)).Append(") throw;\n");
      if (clause.Filter is { } filter)
        text.Append(inner).Append("if (").Append(CppText.Alone(CppText.Not(this.EmitExpr(filter)))).Append(") throw;\n");
      this.EmitBlockStatements(clause.Body, text, indent + 1);
    }

    /// <summary>One handler that tries clauses in their order and throws on what none of them takes.</summary>
    private void EmitSelection(IReadOnlyList<IrCatch> clauses, StringBuilder text, int indent) {
      var inner = Indent(indent + 1);
      var named = clauses.FirstOrDefault(clause => clause.Local is not null && NamesAny(clause.Class));
      var caught = named is null ? this.Temp("ply_caught") : this.LocalName(named.Local!);
      this._sourceIncludes.Add("<exception>");
      text.Append(Indent(indent)).Append("} catch (").Append(clauses.Any(this.IsChanged) ? "" : "const ").Append("std::exception& ").Append(caught).Append(") {\n");
      var isFirst = true;
      foreach (var clause in clauses) {
        var start = "";
        var tests = new List<string>();
        // Clauses may share a variable.
        var kept = clause.Local is { } own ? this.LocalName(own) : null;
        if (clause.Local is { } local && !NamesAny(clause.Class)) {
          var isConst = this.IsChanged(clause) ? "" : "const ";
          start = $"{isConst}auto* {kept} = dynamic_cast<{isConst}{this.ExceptionCppType(clause.Class, inHeader: false)}*>(&{caught}); ";
          tests.Add($"{kept} != nullptr");
          this._locals[local] = $"(*{kept})";
        } else {
          if (clause.Local is { } whole)
            this._locals[whole] = caught;
          if (clause.Class != IrExceptionClass.Exception)
            tests.Add(this.IsOfClass(clause.Class, "&" + caught));
        }

        if (clause.Filter is { } filter)
          tests.Add(this.EmitExpr(filter));
        text.Append(isFirst ? inner : " else ");
        if (tests.Count > 0)
          text.Append("if (").Append(start).Append(tests.Count == 1 ? CppText.Condition(tests[0]) : string.Join(" && ", tests)).Append(") ");
        text.Append("{\n");
        this.EmitBlockStatements(clause.Body, text, indent + 2);
        text.Append(inner).Append('}');
        if (kept is not null)
          this._locals[clause.Local!] = kept;
        isFirst = false;
        if (tests.Count == 0) {
          text.Append('\n');
          return;
        }
      }

      text.Append(" else {\n").Append(inner).Append("  throw;\n").Append(inner).Append("}\n");
    }

    /// <summary>Whether the variable of a clause is a reference to any exception.</summary>
    private static bool NamesAny(IrClassType type) => type == IrExceptionClass.Exception || CppExceptions.IsSplit(type);

  }

}
