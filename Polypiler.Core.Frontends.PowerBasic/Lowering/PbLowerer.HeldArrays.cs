using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The dynamic arrays that live in globals (#2356): a <c>STATIC</c> dynamic array of a procedure and a
/// shared dynamic array of the main program. The IR never assigns an array global anew nor passes one
/// by reference, so each such array is a field of one object of the module's own, which <c>Main</c>
/// makes first: <c>REDIM</c> stores a new array into the field, and a procedure that resizes the array
/// takes the field by reference.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The class of the object that holds the arrays, once one is held.</summary>
  private IrClassType? _heldClass;

  /// <summary>The global that holds the object.</summary>
  private IrGlobal? _heldState;

  /// <summary>The fields of the class with the array each starts with.</summary>
  private readonly List<(IrField Field, IrExpr Initial)> _heldArrays = [];

  /// <summary>The variable of an array held in a field of the module's object.</summary>
  private PbSlot HeldArray(string name, PbType element, IrType storageType, IrExpr initial) {
    if (this._heldClass is null) {
      this._heldClass = new IrClassType(this.ModuleName("PlyArrays"));
      this._heldState = new IrGlobal(this.ModuleName("PlyArraysState"), IrType.Object(this._heldClass), null);
      this._globals.Add(this._heldState);
    }

    var field = new IrField(this.ModuleName(name), storageType, false);
    this._heldArrays.Add((field, initial));
    return new PbSlot(element, null, this._heldState) { Held = field };
  }

  /// <summary>The class of the held arrays and its constructor, and <c>Main</c> that makes the object first; nothing where no array is held.</summary>
  private IReadOnlyList<IrTypeDeclaration> HoldArrays(List<IrFunction> functions) {
    if (this._heldClass is not { } type)
      return [];

    var constructor = new IrConstructor(this.ModuleName("PlyArraysNew"));
    type.Inherit(null, []);
    type.Define([.. this._heldArrays.Select(held => held.Field)]);
    type.DefineMembers([constructor], [], [], []);
    var self = new IrLocal("self", IrType.Object(type));
    functions.Add(new IrFunction(constructor.Function, false, IrType.Void, [self], [], new IrBlock([
      .. this._heldArrays.Select(held => (IrStmt)new IrFieldStore(new IrLocalRef(self), held.Field, held.Initial)),
      new IrReturn(null)
    ])));
    var main = functions[0];
    functions[0] = main with {
      Body = new IrBlock([new IrGlobalAssign(this._heldState!, new IrNew(IrType.Object(type), constructor, [])), .. main.Body.Statements])
    };
    return [type];
  }

}
