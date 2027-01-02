using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Local functions that call themselves or each other (<see cref="CppRecursiveFunctions"/>):
    /// <c>const auto fib = [d](const auto&amp; self, std::int32_t k) -> std::int32_t { … self(self, k - 1) … };</c>,
    /// and one that is only called: <c>const auto add = [s](std::int32_t k) -> void { … };</c>.
    /// </summary>
    private void EmitRecursiveFunctions(CppRecursiveFunctions.Group functions, StringBuilder text, int indent) {
      this._recursive.Enter(functions);
      foreach (var (local, lambda) in functions.Members)
        text.Append(Indent(indent)).Append(functions.IsNamed ? "" : "[[maybe_unused]] ").Append("const auto ").Append(this._locals[local]).Append(" = ").Append(this.EmitLambda(lambda, functions: functions)).Append(";\n");
    }

    /// <summary>The parameters by which each of the functions is given all of them, whose names they have in its body.</summary>
    private List<string> EmitFunctionParameters(CppRecursiveFunctions.Group functions, HashSet<string> taken) {
      var parameters = new List<string>();
      if (functions.Form != CppRecursiveFunctions.Form.GivenItself)
        return parameters;

      foreach (var (local, _) in functions.Members) {
        var name = CppNaming.Free(functions.Members.Count == 1 ? "self" : this._locals[local] + "_self", taken.Contains);
        taken.Add(name);
        this._variableNames.Add(name);
        this._locals[local] = name;
        parameters.Add($"const auto& {name}");
      }

      return parameters;
    }

    /// <summary>What the functions are called where the code being written stands: in one of them, the names of its parameters.</summary>
    private IEnumerable<string> NamesOf(CppRecursiveFunctions.Group functions) => functions.Members.Select(member => this._locals[member.Local]);

    /// <summary>One of the functions as a value: a closure that holds them all and gives them to it, which no function of them owns.</summary>
    private string EmitRecursiveValue(IrLocalRef value, CppRecursiveFunctions.Group functions) {
      var form = this.FormOf(value);
      var signature = value.Type.Signature!;
      var names = signature.Parameters.Select((_, i) => $"ply_p{i + 1}").ToList();
      var parameters = signature.Parameters.Select((type, i) => $"{this.CppType(type, inHeader: false, form?.Part(i + 1))} {names[i]}");
      var given = this.NamesOf(functions).ToList();
      return $"{this.CppType(value.Type, inHeader: false, form)}([{string.Join(", ", given)}]({string.Join(", ", parameters)}) {{ return {this._locals[value.Local]}({string.Join(", ", given.Concat(names))}); }})";
    }

    /// <summary>
    /// An expression whose type C++ knows where a member template is called on it: what one of the functions returns has
    /// its type only once <c>self</c> has one, and <c>self(self).fit&lt;int&gt;()</c> would read as a comparison.
    /// </summary>
    private string OfItsType(IrExpr expression, string code)
      => expression is IrInvoke { Callee: IrLocalRef { Local: var local } } && this._recursive.Of(local) is { Form: CppRecursiveFunctions.Form.GivenItself } ? $"{this.TypeOf(expression)}({code})" : code;

  }

}
