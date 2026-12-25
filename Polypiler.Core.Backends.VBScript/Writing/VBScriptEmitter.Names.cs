using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The names VBScript would take for one, as it ignores case (#3387): of the members of a class, which
  /// are found by name when the script runs, and of a local and the module's own names a function uses.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>
    /// Names the fields and the method slots of every class. A member has one name in every class that
    /// has it, so a field avoids those of the base classes; a slot avoids every field and slot of the base classes and the
    /// fields of the derived ones, a class may implement an interface with; an interface's slot the
    /// fields of every class that implements it.
    /// </summary>
    private void AssignMemberNames(IReadOnlyList<IrInterfaceType> interfaces, IReadOnlyList<IrClassType> classes) {
      foreach (var type in classes)
        this.AssignFieldNames(type, type.AllFields, type.Base is { IsLibrary: false } parent ? this._fieldNames[parent] : null);

      IEnumerable<string> Fields(Func<IrClassType, bool> has) => classes.Where(has).SelectMany(type => this._fieldNames[type].Values);

      foreach (var type in interfaces) {
        var taken = MemberNames(Fields(candidate => candidate.AllInterfaces.Contains(type)));
        foreach (var method in type.Methods)
          this._methodSlotNames[method] = VBScriptNaming.Free(VBScriptNaming.Identifier(method.Name, "m_"), taken);
      }

      foreach (var type in classes) {
        var taken = MemberNames(Fields(candidate => candidate.DerivesFrom(type)));
        taken.UnionWith(type.Lineage.Skip(1).SelectMany(ancestor => ancestor.Methods).Where(method => !method.IsStatic).Select(method => this._methodSlotNames.GetValueOrDefault(method)).OfType<string>());
        taken.UnionWith(classes.Where(candidate => candidate.DerivesFrom(type)).SelectMany(candidate => candidate.AllInterfaces).SelectMany(implemented => implemented.Methods).Select(method => this._methodSlotNames[method]));
        foreach (var method in type.Methods.Where(method => !method.IsStatic))
          this._methodSlotNames[method] = method.Overrides is { } overridden && this._methodSlotNames.TryGetValue(overridden.Root, out var inherited) ? inherited
            : method.Implements.Count > 0 && this._methodSlotNames.TryGetValue(method.Implements[0], out var implemented) ? implemented
            : VBScriptNaming.Free(VBScriptNaming.Identifier(method.Name, "m_"), taken);
      }
    }

    /// <summary>The names no method may have: those of the members the writer adds and the ones given.</summary>
    private static HashSet<string> MemberNames(IEnumerable<string> names) => new(names, StringComparer.OrdinalIgnoreCase) { "ply_is", "ply_equals", "ply_kind" };

    private void AssignFieldNames(IrTypeDeclaration declaration, IReadOnlyList<IrField> fields, Dictionary<IrField, string>? inherited = null) {
      var names = new Dictionary<IrField, string>(inherited ?? [], ReferenceEqualityComparer.Instance);
      var taken = MemberNames(names.Values);
      taken.Add("ply_clone");
      if (declaration is IrClassType type && IrExceptionClass.IsException(type))
        taken.UnionWith(["Message", "InnerException"]);
      foreach (var field in fields.Where(field => !names.ContainsKey(field)))
        names[field] = field == IrExceptionClass.Message ? "Message"
          : field == IrExceptionClass.InnerException ? "InnerException"
          : VBScriptNaming.Free(VBScriptNaming.Identifier(field.Name, "f_"), taken);
      this._fieldNames[declaration] = names;
    }

    /// <summary>
    /// Keeps the names of the functions, constants and globals a body uses from its locals: in
    /// <c>limit = LIMIT</c> a local <c>limit</c> would be read in place of the constant.
    /// </summary>
    private void ReserveUsedNames(IrBlock body) {
      foreach (var node in IrTree.Nodes(body))
        if (node switch {
              IrCall call => this._functionNames.GetValueOrDefault(call.Function),
              IrMethodCall call => this._functionNames.GetValueOrDefault(call.Method.Function),
              IrNew created => this._ctorFactories.GetValueOrDefault(created.Constructor),
              IrConstRef constant => this._constNames[constant.Constant],
              IrGlobalRef global => this._globalNames[global.Global],
              _ => null
            } is { } name)
          this._localTaken.Add(name);
      foreach (var assign in Blocks(body).SelectMany(block => block.Statements).OfType<IrGlobalAssign>())
        this._localTaken.Add(this._globalNames[assign.Global]);
    }

  }

}
