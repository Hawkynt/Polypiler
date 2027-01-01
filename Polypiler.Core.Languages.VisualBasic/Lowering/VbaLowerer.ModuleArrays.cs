using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The dynamic arrays of a script's module that a <c>ReDim</c> or an assignment replaces (#1768). An
/// array global of the IR holds one array for its whole life, so such an array is a field of one
/// object of the module's own, a class no script can name, made when the module first uses it.
/// <c>ReDim</c> stores a new array into the field, and an element is stored into the array the field
/// holds.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the class that holds the replaced arrays of the module.</summary>
  private const string StateClass = "PlyModuleState";

  /// <summary>The replaced arrays of the module, by name: the field of the module's object that holds each.</summary>
  private readonly Dictionary<string, (IrField Field, VbaType Type)> _held = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The global that holds the module's object, when the module replaces an array.</summary>
  private IrGlobal? _state;

  /// <summary>The class of the module's object, made of the replaced arrays of a script before anything is declared.</summary>
  private VbaClassDeclaration? _stateClass;

  /// <summary>
  /// Moves the dynamic arrays of a script's module that a statement replaces out of the module's
  /// variables into the class of the module's object.
  /// </summary>
  private VbaModule HoldReplacedArrays(VbaModule parsed) {
    if (!this.Script)
      return parsed;

    var bodies = parsed.Declarations.OfType<VbaProcedure>()
      .Concat(parsed.Declarations.OfType<VbaClassDeclaration>().SelectMany(type => type.Members))
      .Select(procedure => procedure.Body).ToList();
    bool Replaced(VbaVariable variable) => variable.IsDynamicArray && bodies.Any(body => Assigns(body, variable.Name, false));
    var held = parsed.Declarations.OfType<VbaVariableDeclaration>().SelectMany(declaration => declaration.Variables).Where(Replaced).ToList();
    if (held.Count == 0)
      return parsed;

    var taken = new HashSet<string>(parsed.Declarations.OfType<VbaClassDeclaration>().Select(type => type.Name), StringComparer.OrdinalIgnoreCase);
    var name = StateClass;
    for (var suffix = 2; taken.Contains(name); ++suffix)
      name = StateClass + suffix;

    this._stateClass = new VbaClassDeclaration(name, [new VbaVariableDeclaration(true, held, held[0].Line)], [], held[0].Line);
    var declarations = parsed.Declarations
      .Select(declaration => declaration is VbaVariableDeclaration variables && variables.Variables.Any(held.Contains)
        ? variables with { Variables = [.. variables.Variables.Where(variable => !held.Contains(variable))] }
        : declaration)
      .Append(this._stateClass)
      .ToList();
    return parsed with { Declarations = declarations };
  }

  /// <summary>The global of the module's object and the field of each replaced array, once the class is declared.</summary>
  private void DeclareState() {
    if (this._stateClass is not { } declaration)
      return;

    var info = this._classes[declaration.Name];
    this._state = new IrGlobal("g" + declaration.Name, IrType.Object(info.Type), null);
    foreach (var (name, field) in info.Fields)
      this._held[name] = (field.Field, field.Type);
  }

  /// <summary>The name of the function that gives the module's object, made on first use.</summary>
  private string StateFunction => "ply" + this._stateClass!.Name;

  /// <summary>
  /// The function that gives the module's object, which it makes the first time: a call of a procedure
  /// may come before the code at the top of the script runs, and no initializer of an IR global makes
  /// an object. <see langword="null"/> where no array is replaced.
  /// </summary>
  private IrFunction? StateAccessor() {
    if (this._state is not { } state)
      return null;

    var made = new IrNew(state.Type, this._classes[this._stateClass!.Name].Constructor, []);
    var missing = new IrReferenceEquals(new IrGlobalRef(state), new IrNull(state.Type));
    return new IrFunction(this.StateFunction, false, state.Type, [], [], new IrBlock([
      new IrIf(missing, new IrBlock([new IrGlobalAssign(state, made)]), null),
      new IrReturn(new IrGlobalRef(state))
    ]));
  }

  /// <summary>The array a replaced array's field holds.</summary>
  private IrFieldLoad Held(IrField field) => new(this.State(), field);

  /// <summary>The module's object.</summary>
  private IrCall State() => new(this.StateFunction, this._state!.Type, []);

  /// <summary>The value of a variable: a local, a global, or the field of a replaced array.</summary>
  private IrExpr Read((IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held) variable)
    => variable.Local is { } local ? new IrLocalRef(local)
      : variable.Held is { } field ? this.Held(field)
      : new IrGlobalRef(variable.Global!);

  /// <summary>The store of a value into a variable: a local, a global, or the field of a replaced array.</summary>
  private IrStmt Write((IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held) variable, IrExpr value)
    => variable.Local is { } local ? new IrAssign(local, value)
      : variable.Held is { } field ? new IrFieldStore(this.State(), field, value)
      : new IrGlobalAssign(variable.Global!, value);

}
