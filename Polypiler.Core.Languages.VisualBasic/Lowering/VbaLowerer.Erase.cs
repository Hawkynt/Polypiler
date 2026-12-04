using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Erase</c> as Visual Basic and VBScript run it (#1775). A fixed array keeps its bounds and gets
/// the defaults of its element type back: <c>Empty</c>, zero, an empty string, <c>Nothing</c>. A
/// dynamic array is released: until a <c>ReDim</c> or an assignment gives it elements again, its
/// bounds and its elements are "Subscript out of range" (error 9), where an array <c>ReDim a(-1)</c>
/// emptied has the upper bound -1. The IR's array has no released state, so a local an <c>Erase</c>
/// releases gets a Boolean beside it that says whether it holds an array, which <c>UBound</c>,
/// <c>LBound</c> and an element check first. The classic frontend, whose oracle gives the upper bound
/// -1 of an erased array, keeps its own <c>Erase</c>: an array without elements.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The locals of the procedure whose <c>Dim</c> gave them bounds: fixed arrays.</summary>
  private readonly HashSet<string> _fixedArrays = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The variables of the module whose declaration gave them bounds.</summary>
  private readonly HashSet<string> _fixedGlobals = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The dynamic array locals an <c>Erase</c> of the procedure releases, each with the Boolean that says it holds an array.</summary>
  private readonly Dictionary<string, IrLocal> _allocated = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The names every <c>Erase</c> of a body names, in its blocks too.</summary>
  private static IEnumerable<string> Erased(IReadOnlyList<VbaStatement> body)
    => body.SelectMany(statement => (statement is VbaErase erase ? erase.Targets.OfType<VbaName>().Select(target => target.Name) : [])
      .Concat(Blocks(statement).SelectMany(Erased)));

  /// <summary>
  /// The Booleans of the dynamic array locals the procedure erases, each declared true: an array the
  /// procedure has not erased holds its elements, or none as before (#1775).
  /// </summary>
  private IEnumerable<IrStmt> DeclareAllocated(IReadOnlyList<VbaStatement> body) {
    if (!this.Script)
      yield break;
    foreach (var name in Erased(body).Distinct(StringComparer.OrdinalIgnoreCase)) {
      if (this._fixedArrays.Contains(name) || !this._locals.TryGetValue(name, out var local))
        continue;
      if (!local.Type.IsArray && this.VariantLocal(new VbaName(name, "", 0)) is null)
        continue;

      var flag = new IrLocal($"ply{name}Allocated", IrType.Bool);
      this._allocated[name] = flag;
      this._declared.Add(flag);
      yield return new IrDeclare(flag, new IrConst(IrType.Bool, 1));
    }
  }

  /// <summary>The store that says whether a local an <c>Erase</c> releases holds an array; none for any other variable.</summary>
  private IEnumerable<IrStmt> Allocated(string name, bool holds)
    => this._allocated.TryGetValue(name, out var flag) ? [new IrAssign(flag, new IrConst(IrType.Bool, holds ? 1 : 0))] : [];

  /// <summary>A store of a whole value into a variable: a local an <c>Erase</c> releases holds what it is given.</summary>
  private IrStmt Holding(string name, IrStmt store)
    => this._allocated.ContainsKey(name) ? new IrBlock([store, .. this.Allocated(name, true)]) : store;

  /// <summary>Error 9 where the array an expression names is released, before its bounds or an element are read.</summary>
  private void RequireAllocated(VbaExpr array) {
    if (array is VbaName name && this._allocated.TryGetValue(name.Name, out var flag))
      this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(flag)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
  }

  /// <summary>
  /// <c>Erase</c> of a name: the elements of a fixed array back to their defaults, a dynamic array
  /// released, a <c>Variant</c> that holds an array as well; error 13 where a <c>Variant</c> holds none.
  /// </summary>
  private IEnumerable<IrStmt> Erase(VbaExpr target, int line) {
    // A variable of a script that holds no array where the Erase runs is cscript's error 13 there.
    if (this.Script && target is VbaName named && this.Lookup(named.Name) is { Type.IsArray: false } && (this.VariantLocal(target) is null || !HoldsArray(this.Name(named))))
      return [Throw(IrExceptionClass.InvalidCastException)];
    if (this.VariantLocal(target) is { } held)
      return [this.VariantErase(((VbaName)target).Name, held), .. this.Allocated(((VbaName)target).Name, false)];
    if (target is not VbaName name || this.Lookup(name.Name) is not { Type.IsArray: true } variable)
      throw this.Unresolved(line, "Erase of something that is no array variable");
    if (this.Script && (variable.Local is not null ? this._fixedArrays.Contains(name.Name) : variable.Global is not null && this._fixedGlobals.Contains(name.Name)))
      return [this.Cleared(variable, line)];
    if (variable.Global is not null)
      throw this.Unsupported(line, $"Erase of the module-level array '{name.Name}', which the IR's globals cannot replace");
    if (variable.Held is not null)
      throw this.Unsupported(line, $"Erase of the module-level dynamic array '{name.Name}', whose release the IR does not keep");

    return [this.Write(variable, new IrNewArray(variable.Type.Ir, I32(0))), .. this.Allocated(name.Name, false)];
  }

  /// <summary>Every element of a fixed array given the default of its type, its bounds kept.</summary>
  private IrStmt Cleared((IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held) variable, int line) {
    var index = this.Temporary(IrType.I32, I32(0));
    var limit = this.Temporary(IrType.I32, new IrArrayLength(this.Read(variable)));
    return new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrLocalRef(limit)), new IrBlock([
      new IrStore(this.Read(variable), new IrLocalRef(index), this.Default(variable.Type.Element!, line)),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I32(1)))
    ]));
  }

}
