using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// A dynamic array no <c>ReDim</c> has sized (#1892): in cscript its <c>UBound</c> and <c>LBound</c>
/// raise 9, as after an <c>Erase</c>, where an array <c>ReDim a(-1)</c> emptied has the upper bound -1.
/// The IR's array has no unsized state, so a dynamic array field of a class, and a dynamic array of the
/// module that a statement replaces, which is a field of the module's object, get a Boolean field beside
/// them that a <c>ReDim</c> or an assignment sets; a dynamic array of the module that nothing replaces is
/// never sized. A local has its flag among those of <see cref="DeclareAllocated"/>.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the Boolean field that says whether the dynamic array field of a name is sized.</summary>
  private static string AllocationField(string name) => "ply" + name + "Allocated";

  /// <summary>The classes of a script with a Boolean field added beside each dynamic array field.</summary>
  private VbaModule AddAllocationFields(VbaModule parsed) {
    if (!this.Script)
      return parsed;

    var declarations = parsed.Declarations.Select(declaration => {
      if (declaration is not VbaClassDeclaration type)
        return declaration;
      // The flag of a public field is public, so that a read from outside the class reaches it late-bound.
      var flags = type.Fields.SelectMany(group => group.Variables.Where(variable => variable.IsDynamicArray)
        .Select(variable => new VbaVariableDeclaration(group.IsPublic, [new VbaVariable(AllocationField(variable.Name), new VbaTypeRef("Boolean", variable.Line), false, [], variable.Line)], variable.Line))).ToList();
      return flags.Count == 0 ? declaration : type with { Fields = [.. type.Fields, .. flags] };
    }).ToList();
    if (this._stateClass is { } state)
      this._stateClass = (VbaClassDeclaration)declarations.Single(declaration => declaration is VbaClassDeclaration { Name: var name } && name == state.Name);
    return parsed with { Declarations = declarations };
  }

  /// <summary>The Boolean field that says whether an array field is sized; none for a field without one.</summary>
  private IrField? AllocationOf(IrField field) {
    foreach (var info in this._classes.Values)
      foreach (var (name, entry) in info.Fields)
        if (ReferenceEquals(entry.Field, field))
          return info.Fields.TryGetValue(AllocationField(name), out var flag) ? flag.Field : null;
    return null;
  }

  /// <summary>The store that marks the array field an object holds as sized or not.</summary>
  private IEnumerable<IrStmt> FieldAllocated(IrExpr owner, IrField field, bool holds)
    => this.AllocationOf(field) is { } flag ? [new IrFieldStore(owner, flag, Mark(flag, holds))] : [];

  /// <summary>
  /// The value of a flag field: a Boolean where the field has that type, else a <c>Variant</c> that is a
  /// Boolean once the array is sized and <c>Empty</c>, a field's first value, before.
  /// </summary>
  private static IrExpr Mark(IrField flag, bool holds)
    => flag.Type == IrType.Bool ? new IrConst(IrType.Bool, holds ? 1 : 0)
      : holds ? new IrVariantOf(IrVariantTag.Bool, new IrConst(IrType.Bool, 1)) : new IrVariantOf(IrVariantTag.Empty, null);

  /// <summary>Whether the flag field an object holds says its array is sized.</summary>
  private static IrExpr Sized(IrExpr owner, IrField flag)
    => flag.Type == IrType.Bool ? new IrFieldLoad(owner, flag)
      : new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(new IrFieldLoad(owner, flag)), I32((int)IrVariantTag.Empty));

  /// <summary>Error 9 where an array is a field no <c>ReDim</c> has sized, or a dynamic array of the module that nothing sizes.</summary>
  private void RequireSized(VbaExpr target, IrExpr array) {
    if (!this.Script)
      return;
    if (array is IrFieldLoad { Target: var owner, Field: var field } && this.AllocationOf(field) is { } flag && Repeatable(owner))
      this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, Sized(owner, flag)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
    else if (array is IrCall { Function: "PlyVarLet", Arguments: [IrCall { Function: var function }] } && function.StartsWith("PlyLateGet0_", System.StringComparison.Ordinal)
        && target is VbaMember { Target: VbaName receiver, Name: var member } && !this._procedures.ContainsKey(receiver.Name) && this.FlaggedEverywhere(member)) {
      // Read late-bound from outside the class: the flag beside the field, read late-bound as well.
      var read = this.ObjectHelper(this.LateHelper(Access.Get, AllocationField(member), 0), this.Box(this.Expression(receiver), target.Line));
      this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(read), I32((int)IrVariantTag.Empty)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
    } else if (target is VbaName name && !this._locals.ContainsKey(name.Name) && this._globals.TryGetValue(name.Name, out var global)
        && global.Type.IsArray && !this._fixedGlobals.Contains(name.Name) && !this.Passed(name.Name))
      this._pending.Add(Throw(IrExceptionClass.IndexOutOfRangeException));
  }

  /// <summary>Whether every class with a public member of a name has it as a dynamic array field with a flag beside it.</summary>
  private bool FlaggedEverywhere(string member) {
    var holders = this._classes.Values.Where(info => info.Fields.TryGetValue(member, out var field) && field.IsPublic || info.Members.ContainsKey(member)).ToList();
    return holders.Count > 0 && holders.All(info => info.Fields.TryGetValue(member, out var field) && this.AllocationOf(field.Field) is not null);
  }

  /// <summary>Whether a procedure of the module passes a name as an argument, which a procedure may size.</summary>
  private bool Passed(string name) {
    var bodies = this._module.OfType<VbaProcedure>().Concat(this._module.OfType<VbaClassDeclaration>().SelectMany(type => type.Members)).Select(procedure => procedure.Body);
    bool Named(IEnumerable<VbaExpr> arguments) => arguments.Any(argument => argument is VbaName passed && string.Equals(passed.Name, name, System.StringComparison.OrdinalIgnoreCase));
    // A procedure of the module or a method of an object may size what it is given; a built-in does not.
    bool Sizes(VbaExpr callee) => callee is VbaMember || callee is VbaName procedure && this._procedures.ContainsKey(procedure.Name);
    return bodies.Any(body => All(body).Any(statement => statement is VbaCallStatement call && Sizes(call.Target) && Named(call.Arguments)
      || Roots(statement).SelectMany(Expressions).OfType<VbaCall>().Any(call => Sizes(call.Target) && Named(call.Arguments))));
  }

  /// <summary>Whether an expression gives the same object read twice: a variable, the module's object, or a field of one.</summary>
  private bool Repeatable(IrExpr owner) => owner switch {
    IrLocalRef or IrGlobalRef => true,
    IrCall { Arguments.Count: 0 } call => this._stateClass is not null && call.Function == this.StateFunction,
    IrFieldLoad { Target: var inner } => this.Repeatable(inner),
    _ => false
  };

}
