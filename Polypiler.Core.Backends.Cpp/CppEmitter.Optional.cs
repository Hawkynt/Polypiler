using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The variables of a function some of a container is made of, which are not given a new value
    /// through a closure's cell: such a variable gives the storage it has to the optional, and
    /// assigning it a new value gives it new storage, which the optional does not see (#1756).
    /// </summary>
    private HashSet<IrLocal> _reboundLocals = [];

    /// <summary>
    /// Whether an optional holds a list, an array or a map: a value in C++, which the optional shares
    /// as a <c>std::shared_ptr</c> so that some never copies it (#1756). A string and a function value
    /// cannot be changed and an object is a <c>std::shared_ptr</c> already: their optional stays a
    /// <c>std::optional</c>.
    /// </summary>
    private static bool IsShared(IrType type) => type.Underlying is { } held && (held.IsList || held.IsArray || held.Kind == IrTypeKind.Map);

    /// <summary>
    /// The variables of a function that live in a <c>std::shared_ptr</c> cell: those a closure captures
    /// and those some of a container is made of. A parameter is not one of the latter: C++ passes it by
    /// value or by reference, and its optional is a new shared value.
    /// </summary>
    private void EnterCells(IrFunction fn) {
      var captured = IrClosures.Captured(fn.Body);
      var held = IrTree.Nodes(fn.Body).OfType<IrSome>()
        .Where(some => IsShared(some.Type))
        .Select(some => some.Value).OfType<IrLocalRef>()
        .Select(reference => reference.Local)
        .Where(local => !fn.Parameters.Contains(local))
        .ToHashSet();
      this._capturedLocals = [.. captured, .. held];
      this._reboundLocals = [.. held.Where(local => !captured.Contains(local))];
    }

    private void LeaveCells() {
      this._capturedLocals = [];
      this._reboundLocals = [];
    }

    /// <summary>The assignment of a value to a variable; a variable an optional shares gets new storage.</summary>
    private string Assignment(IrLocal local, string value) {
      if (!this._reboundLocals.Contains(local))
        return $"{this.LocalAccess(local)} = {value}";

      this._sourceIncludes.Add("<memory>");
      return $"{this._locals[local]} = std::make_shared<{this.CppType(local.Type, inHeader: false)}>({value})";
    }

    private string EmitSome(IrSome some) {
      if (!IsShared(some.Type))
        return $"{this.CppType(some.Type, inHeader: false)}({this.EmitExpr(some.Value)})";

      if (some.Value is IrLocalRef { Local: var local } && this._capturedLocals.Contains(local))
        return this._locals[local];

      this._sourceIncludes.Add("<memory>");
      return $"std::make_shared<{this.CppType(some.Value.Type, inHeader: false)}>({this.EmitExpr(some.Value)})";
    }

    private string EmitIsNone(IrIsNone isNone) => IsShared(isNone.Value.Type)
      ? $"({this.EmitExpr(isNone.Value)} == nullptr)"
      : $"(!({this.EmitExpr(isNone.Value)}).has_value())";

  }

}
