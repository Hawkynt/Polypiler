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

  /// <summary>
  /// The parameters each procedure of the module may release (#1914): one it erases, or passes on to
  /// another such parameter, by position. A call tells the procedure whether the array it passes is
  /// released, and the procedure tells the call whether the array it leaves is, through
  /// <see cref="Released(string)"/>.
  /// </summary>
  private readonly Dictionary<string, bool[]> _releases = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Whether the array of each parameter a procedure may release is released, going in and coming out, by procedure.</summary>
  private readonly Dictionary<string, IrGlobal> _released = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Marks the <c>Variant</c> parameters of VBScript's procedures that an <c>Erase</c> may release, until no call passes on another.</summary>
  private void ReleaseParameters(List<VbaProcedure> procedures) {
    if (!this.Script)
      return;

    var modular = procedures.Where(procedure => !this._ownerOf.ContainsKey(procedure.Name)).ToList();
    var releases = modular.ToDictionary(procedure => procedure.Name, procedure => new bool[procedure.Parameters.Count], StringComparer.OrdinalIgnoreCase);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var procedure in modular) {
        var erased = Erased(procedure.Body).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < procedure.Parameters.Count; ++index) {
          var name = procedure.Parameters[index].Name;
          if (releases[procedure.Name][index] || !(erased.Contains(name) || PassesOn(procedure.Body, name, releases)))
            continue;
          releases[procedure.Name][index] = true;
          changed = true;
        }
      }
    }

    foreach (var (name, released) in releases.Where(pair => pair.Value.Any(value => value)))
      this._releases[name] = released;
  }

  /// <summary>The flags of a procedure that may release a parameter: a global array of a number for each parameter, 1 where its array is released.</summary>
  private IrGlobal Released(string procedure) {
    if (!this._released.TryGetValue(procedure, out var released)) {
      var type = VbaType.ArrayOf(VbaType.Long, 0).Ir;
      this._released[procedure] = released = new IrGlobal($"plyFree{procedure}", type, new IrNewArray(type, I32(this._releases[procedure].Length)));
    }

    return released;
  }

  /// <summary>Whether the parameter at an index of a procedure may be released.</summary>
  private bool Releases(string procedure, int index)
    => this._releases.TryGetValue(procedure, out var releases) && index < releases.Length && releases[index];

  /// <summary>
  /// The argument of a parameter a procedure may release (#1914): the call tells it whether the array
  /// passed is released, and a local passed by reference takes back whether it is; a variable of the
  /// module, or an element, has no flag to take it, and is refused. A local without one holds no
  /// array an <c>Erase</c> could release.
  /// </summary>
  private void PassReleased(Signature signature, int index, VbaExpr? argument, bool byReference, List<IrStmt> after, int line) {
    var procedure = signature.Source!.Name;
    var flag = argument is VbaName name && this._allocated.TryGetValue(name.Name, out var allocated) ? allocated : null;
    this._pending.Add(new IrStore(new IrGlobalRef(this.Released(procedure)), I32(index), flag is null ? I32(0) : new IrConditional(new IrLocalRef(flag), I32(0), I32(1))));
    if (!byReference || flag is null && argument is VbaName { Name: var local } && this.Lookup(local) is { Global: null, Held: null })
      return;
    if (flag is null)
      throw this.Unsupported(line, $"{(argument is VbaName passed ? $"the module-level variable '{passed.Name}'" : "an element")} passed by reference to '{procedure}', which may Erase it, where only a local of a procedure keeps the release");
    after.Add(new IrAssign(flag, new IrBinary(IrBinaryOp.Equal, new IrArrayLoad(new IrGlobalRef(this.Released(procedure)), I32(index)), I32(0))));
  }

  /// <summary>The names a body passes to a parameter a procedure of the module may release.</summary>
  private IEnumerable<string> PassedToRelease(IReadOnlyList<VbaStatement> body) {
    IEnumerable<string> Passed(VbaExpr target, IReadOnlyList<VbaExpr> arguments)
      => target is VbaName callee && this._releases.TryGetValue(callee.Name, out var releases)
        ? arguments.Take(releases.Length).Where((argument, index) => releases[index] && argument is VbaName).Select(argument => ((VbaName)argument).Name)
        : [];

    return All(body).SelectMany(statement => (statement is VbaCallStatement call ? Passed(call.Target, call.Arguments) : [])
      .Concat(Roots(statement).SelectMany(Expressions).OfType<VbaCall>().SelectMany(call => Passed(call.Target, call.Arguments))));
  }

  /// <summary>The <c>Variant</c> parameter of a script a name is, which an <c>Erase</c> or a <c>ReDim</c> may give an array; none for any other expression.</summary>
  private IrLocal? VariantParameter(VbaExpr target)
    => this.Script && target is VbaName name && this._locals.TryGetValue(name.Name, out var parameter) && parameter is { IsParameter: true, Type.IsVariant: true } ? parameter.Local : null;

  /// <summary>The names every <c>Erase</c> of a body names, in its blocks too.</summary>
  private static IEnumerable<string> Erased(IReadOnlyList<VbaStatement> body)
    => body.SelectMany(statement => (statement is VbaErase erase ? erase.Targets.OfType<VbaName>().Select(target => target.Name) : [])
      .Concat(Blocks(statement).SelectMany(Erased)));

  /// <summary>
  /// The Booleans of the dynamic array locals the procedure erases, each declared true: an array the
  /// procedure has not erased holds its elements, or none as before (#1775).
  /// </summary>
  private IEnumerable<IrStmt> DeclareAllocated(VbaProcedure procedure) {
    if (!this.Script)
      yield break;
    // A dynamic array the procedure declares holds no array until a ReDim or an assignment gives it one (#1892).
    var unsized = Dims(procedure.Body).SelectMany(dim => dim.Variables).Where(variable => variable.IsDynamicArray).Select(variable => variable.Name)
      .ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var name in Erased(procedure.Body).Concat(this.PassedToRelease(procedure.Body)).Concat(unsized).Distinct(StringComparer.OrdinalIgnoreCase)) {
      if (this._fixedArrays.Contains(name) || !this._locals.TryGetValue(name, out var local))
        continue;
      if (!local.Type.IsArray && this.VariantLocal(new VbaName(name, "", 0)) is null && this.VariantParameter(new VbaName(name, "", 0)) is null)
        continue;

      var flag = new IrLocal($"ply{name}Allocated", IrType.Bool);
      this._allocated[name] = flag;
      this._declared.Add(flag);
      // A parameter the procedure may release starts released where the call passed a released array (#1914).
      var index = procedure.Parameters.ToList().FindIndex(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase));
      yield return new IrDeclare(flag, local.IsParameter && this.Releases(procedure.Name, index)
        ? new IrBinary(IrBinaryOp.Equal, new IrArrayLoad(new IrGlobalRef(this.Released(procedure.Name)), I32(index)), I32(0))
        : new IrConst(IrType.Bool, unsized.Contains(name) && !local.IsParameter ? 0 : 1));
    }
  }

  /// <summary>The store that says whether a local an <c>Erase</c> releases holds an array; none for any other variable.</summary>
  private IEnumerable<IrStmt> Allocated(string name, bool holds)
    => this._allocated.TryGetValue(name, out var flag) ? [new IrAssign(flag, new IrConst(IrType.Bool, holds ? 1 : 0))]
      : this.Lookup(name) is { Held: { } held } ? this.FieldAllocated(this.State(), held, holds)
      : [];

  /// <summary>A store of a whole value into a variable: a local an <c>Erase</c> releases, or an array of the module that is sized, holds what it is given.</summary>
  private IrStmt Holding(string name, IrStmt store)
    => this.Allocated(name, true).ToList() is { Count: > 0 } marks ? new IrBlock([store, .. marks]) : store;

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
    var holder = this.VariantLocal(target) ?? this.VariantParameter(target);
    if (this.Script && target is VbaName named && this.Lookup(named.Name) is { Type.IsArray: false } && (holder is null || !HoldsArray(this.Name(named))))
      return [Throw(IrExceptionClass.InvalidCastException)];
    if (holder is not null)
      return [this.VariantErase(((VbaName)target).Name, holder), .. this.Allocated(((VbaName)target).Name, false)];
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
