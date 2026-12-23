using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// A <c>Variant</c> local that holds an array where a scalar reaches the same read (#1755): the live
/// ranges split the webs that never meet apart, and where they meet the local stays a <c>Variant</c>
/// that holds the array as an <see cref="IrVariantTag.Sequence"/>, an array of <c>Variant</c>s from 0.
/// <c>ReDim</c>, <c>ReDim Preserve</c>, <c>Erase</c>, an element, <c>UBound</c>, <c>LBound</c>,
/// <c>IsArray</c>, <c>VarType</c> (8204, <c>vbArray</c> + <c>vbVariant</c>) and <c>TypeName</c>
/// (<c>Variant()</c>) take the array from it; one that holds no array is error 13, as the payload of
/// another tag traps. Such a value stays in the locals of its procedure: passed or stored anywhere
/// else, where the kinds of a value from outside hold no array, it is refused.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The array of <c>Variant</c>s from 0 a <c>Sequence</c> holds.</summary>
  private static readonly VbaType _sequence = VbaType.ArrayOf(VbaType.Variant, 0);

  /// <summary>Whether a value is one of a <c>Variant</c> that may hold an array.</summary>
  private static bool HoldsArray(VbaValue value) => value.Type.IsVariant && (value.Tags & VbaTags.ArrayFrom0) != VbaTags.None;

  /// <summary>An array of <c>Variant</c>s from 0 as a <c>Variant</c>.</summary>
  private static IrVariantOf Sequence(IrExpr array) => new(IrVariantTag.Sequence, array);

  /// <summary>The array a <c>Variant</c> holds; error 13 where it holds none.</summary>
  private static IrVariantValue Payload(IrExpr variant) => new(variant, IrVariantTag.Sequence);

  /// <summary>
  /// An array operation of a script on a value that holds no array (#1822): the operands evaluated in
  /// order, then error 13, as cscript raises it; the result, which no read sees, a default.
  /// </summary>
  private VbaValue NoArray(VbaType result, params VbaValue[] operands) {
    foreach (var operand in operands) {
      if (!Pure(operand.Expr))
        this._pending.Add(new IrExprStmt(operand.Expr));
    }

    this._pending.Add(Throw(IrExceptionClass.InvalidCastException));
    return result.Kind switch {
      VbaKind.Long => new(I32(0), VbaType.Long),
      VbaKind.String => new(new IrStrConst(""), VbaType.String),
      _ => new(new IrVariantOf(IrVariantTag.Empty, null), VbaType.Variant) { Tags = VbaTags.Empty }
    };
  }

  /// <summary>A <c>Variant</c> local of the procedure: what <c>ReDim</c> and <c>Erase</c> may make an array of.</summary>
  private IrLocal? VariantLocal(VbaExpr target)
    => target is VbaName name && this._inference?.Candidates.Contains(name.Name) == true && this._locals.TryGetValue(name.Name, out var local) && local.Type.IsVariant ? local.Local : null;

  /// <summary>A <c>Variant</c> local that may hold an array where it is read, as its value; <see langword="null"/> for any other expression.</summary>
  private VbaValue? ArrayHolder(VbaExpr target)
    => target is VbaName name && (this.VariantLocal(target) is not null || this._hasSequences && !this._procedures.ContainsKey(name.Name) && this.Lookup(name.Name) is { Type.IsVariant: true })
      && this.Name(name) is var value && HoldsArray(value) ? value : null;

  /// <summary>
  /// <c>ReDim</c> of a <c>Variant</c> local: a new array of <c>Empty</c> elements from 0 as a
  /// <c>Sequence</c>. <c>Preserve</c> copies what fits of the array the local holds, and is error 13
  /// where it holds none.
  /// </summary>
  private IEnumerable<IrStmt> VariantReDim(string name, IrLocal local, VbaReDimItem item, bool preserve, int line) {
    var lower = item.Bounds[0].Lower is { } given ? this.ConstantValue(given, line) : this._optionBase;
    if (lower != 0)
      throw this.Unsupported(line, $"ReDim of the Variant '{name}' with the lower bound {lower}, which an array in a Variant does not keep");

    var upper = this.Coerce(this.Expression(item.Bounds[0].Upper), VbaType.Long, line);
    var length = this.Temporary(IrType.I32, new IrBinary(IrBinaryOp.AddChecked, upper, I32(1)));
    // An upper bound below the lower one is "Subscript out of range" (error 9), as for an array variable.
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(length), I32(1)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
    IrExpr created = NewArray(_sequence, new IrLocalRef(length));
    var statements = new List<IrStmt>();
    if (preserve) {
      // A hypothesis, which the Windows job's cscript settles: ReDim Preserve of a Variant that holds
      // no array, Empty too, is error 13, as Erase of one is (Wine's tests, run against Windows).
      var old = this.Temporary(_sequence.Ir, Payload(new IrLocalRef(local)));
      var fresh = this.Temporary(_sequence.Ir, created);
      var kept = new IrConditional(new IrBinary(IrBinaryOp.Less, new IrArrayLength(new IrLocalRef(old)), new IrLocalRef(length)), new IrArrayLength(new IrLocalRef(old)), new IrLocalRef(length));
      statements.Add(this.CopyElements(_sequence, new IrLocalRef(old), new IrLocalRef(fresh), kept));
      created = new IrLocalRef(fresh);
    }

    this.Record(name, new VbaValue(created, _sequence));
    statements.Add(new IrAssign(local, Sequence(created)));
    statements.AddRange(this.Allocated(name, true));
    return statements;
  }

  /// <summary><c>Erase</c> of a <c>Variant</c> local: the array it holds gives way to an empty one; error 13 where it holds none.</summary>
  private IrStmt VariantErase(string name, IrLocal local) {
    // Erase of a Variant that holds no array, Empty too, is error 13, as Wine's cscript confirms (#1775).
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(new IrLocalRef(local)), I32((int)IrVariantTag.Sequence)), new IrBlock([Throw(IrExceptionClass.InvalidCastException)]), null));
    var empty = new IrNewArray(_sequence.Ir, I32(0));
    this.Record(name, new VbaValue(empty, _sequence));
    return new IrAssign(local, Sequence(empty));
  }

  /// <summary>An element of the array a <c>Variant</c> holds, as an element of an array variable is read.</summary>
  private VbaValue VariantElement(VbaValue holder, VbaExpr index, int line)
    => this.Element(new IrArrayLoad(Payload(holder.Expr), this.Index(index, _sequence, line)), VbaType.Variant);

  /// <summary>
  /// A value an operator works on: one of a <c>Variant</c> that may hold an array tested first, error 13
  /// where it does; an array variable a value whose evaluation is error 13, as cscript raises it there.
  /// </summary>
  private VbaValue Operand(VbaValue value, bool helped = true) {
    // A value from outside goes to the Variant helpers, which raise error 13 for an array themselves
    // (#1822) - but for an addition, which gives the other operand back where one is Empty.
    var outside = this.Outside & ~VbaTags.ArrayFrom0;
    if (helped && HoldsArray(value) && this._hasSequences && (value.Tags & outside) == outside)
      return value with { Tags = value.Tags & ~VbaTags.ArrayFrom0 };
    if (HoldsArray(value)) {
      var held = this.Temporary(IrType.Variant, value.Expr);
      this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(held)), I32((int)IrVariantTag.Sequence)), new IrBlock([Throw(IrExceptionClass.InvalidCastException)]), null));
      var tags = value.Tags & ~VbaTags.ArrayFrom0;
      return value with { Expr = new IrLocalRef(held), Tags = tags == VbaTags.None ? VbaTags.Empty : tags };
    }

    if (this.Script && value.Type == _sequence)
      return new(new IrVariantValue(Sequence(value.Expr), IrVariantTag.I16), VbaType.Integer);
    return value;
  }

  /// <summary>The value of a <c>Variant</c> that may hold an array, assigned: the array copied, as Visual Basic's assignment copies one.</summary>
  private IrExpr CopiedSequence(VbaValue value) {
    var held = this.Temporary(IrType.Variant, value.Expr);
    var source = new IrLocal($"ply{++this._temporaries}", _sequence.Ir);
    var copy = new IrLocal($"ply{++this._temporaries}", _sequence.Ir);
    this._declared.Add(source);
    this._declared.Add(copy);
    var length = new IrArrayLength(new IrLocalRef(source));
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(held)), I32((int)IrVariantTag.Sequence)), new IrBlock([
      new IrDeclare(source, new IrVariantValue(new IrLocalRef(held), IrVariantTag.Sequence) { IsTested = true }),
      new IrDeclare(copy, new IrNewArray(_sequence.Ir, length)),
      this.CopyElements(_sequence, new IrLocalRef(source), new IrLocalRef(copy), length),
      new IrAssign(held, Sequence(new IrLocalRef(copy)))
    ]), null));
    return new IrLocalRef(held);
  }

  /// <summary>
  /// An assignment to a <c>Variant</c> local of an array, or of a <c>Variant</c> that may hold one: the
  /// array copied into a <c>Sequence</c>, or shared where the value is bound as it is (the holder of a
  /// <c>For Each</c>); <see langword="null"/> for any other.
  /// </summary>
  private IrStmt? AssignedArray(IrLocal local, VbaValue assigned, bool binds) {
    if (assigned.Type == _sequence)
      return new IrAssign(local, Sequence((binds ? assigned : this.Copied(assigned)).Expr));
    if (!HoldsArray(assigned))
      return null;
    return new IrAssign(local, binds || assigned.Expr is IrCall ? assigned.Expr : this.CopiedSequence(assigned));
  }

  /// <summary>
  /// The statements one way of lowering gives, with those its expressions need first: a branch of a
  /// value that may hold an array or an object, which only one of the branches reads.
  /// </summary>
  private List<IrStmt> Branch(Func<IrStmt> lower) {
    var saved = this._pending;
    this._pending = [];
    try {
      var statement = lower();
      return [.. this._pending, statement];
    } finally {
      this._pending = saved;
    }
  }

  /// <summary>Whether a value may hold an array and an object both, as a value from outside does in a module of classes that makes arrays (#1912).</summary>
  private bool ArrayOrObject(VbaValue value, IReadOnlyList<VbaExpr> indices)
    => indices.Count == 1 && this._hasSequences && HoldsArray(value) && (value.Tags & VbaTags.Object) != VbaTags.None;

  /// <summary>
  /// <c>x(i)</c> of a <c>Variant</c> that may hold an array or an object: the element where it holds an
  /// array, the default member's value otherwise, decided when it runs.
  /// </summary>
  private VbaValue ElementOrDefault(VbaExpr target, VbaValue held, IReadOnlyList<VbaExpr> indices, int line) {
    var result = new IrLocal($"ply{++this._temporaries}", IrType.Variant);
    this._declared.Add(result);
    var element = this.Branch(() => new IrAssign(result, this.Box(this.VariantElement(held, indices[0], line), line)));
    var member = this.Branch(() => new IrAssign(result, this.Box(this.DefaultCall(held, indices, line), line)));
    this.RequireAllocated(target);
    this._pending.Add(new IrDeclare(result, new IrVariantOf(IrVariantTag.Empty, null)));
    this._pending.Add(new IrIf(IsSequence(held.Expr), new IrBlock(element), new IrBlock(member)));
    return new(new IrLocalRef(result), VbaType.Variant) { Tags = this.Outside };
  }

  /// <summary>
  /// <c>x(i) = v</c> or <c>Set x(i) = v</c> into a <c>Variant</c> that may hold an array or an object: the
  /// element where it holds an array, the default member otherwise, decided when it runs.
  /// </summary>
  private IrStmt StoreElementOrDefault(VbaValue held, IReadOnlyList<VbaExpr> indices, VbaExpr value, int line, Access access) {
    var element = this.Branch(() => {
      var stored = this.Expression(value);
      return new IrStore(Payload(held.Expr), this.Index(indices[0], _sequence, line), this.Coerce(access == Access.Set ? this.SetValue(stored) : this.LetValue(stored), VbaType.Variant, line));
    });
    var member = this.Branch(() => this.DefaultStore(held, indices, value, line, access));
    return new IrIf(IsSequence(held.Expr), new IrBlock(element), new IrBlock(member));
  }

  /// <summary>Whether a <c>Variant</c> holds an array.</summary>
  private static IrExpr IsSequence(IrExpr variant) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(variant), I32((int)IrVariantTag.Sequence));

}
