using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// pb36's nullable types <c>AS T?</c>, <c>NOTHING</c>, <c>??</c> and <c>?.</c> (#4208). A nullable is a record of
/// its value and whether it holds one; every use evaluates the place it names once, and the test that an implicit
/// read needs stands where the value is read, after what the statement evaluates before it.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The stem of the records pb36's nullables are, as PB-Compiler names them (<c>$nul@Integer</c>).</summary>
  internal const string NullableStem = "$NUL@";

  internal const string HasValue = "HasValue", NullableField = "Value";

  private const string NothingIsNoValue = "NOTHING is only valid assigned to a nullable (AS T?) variable";

  /// <summary>
  /// The record of pb36's nullable of a type: an <c>INTEGER</c> <c>HasValue</c> and a <c>Value</c> of the type, one
  /// record per type, made when a declaration first names it. A sized name (#4262) is its classic type, so
  /// <c>INT16?</c> is <c>INTEGER?</c>; as in PB-Compiler that holds where a <c>TYPE</c> has the name too.
  /// </summary>
  private PbRecord NullableRecord(PbTypeRef inner, PbAt at) {
    if (inner.Length is not null || inner.IsPointer)
      throw this.Unsupported(inner.At, $"a nullable {inner.Name} {(inner.IsPointer ? "PTR" : "* n")} (PB-Compiler's nullables hold a number, a STRING or a TYPE)");
    if (_sized.TryGetValue(inner.Name, out var classic))
      inner = inner with { Name = classic };
    var value = this.TypeOf("", "", inner, at);
    var name = NullableStem + inner.Name;
    if (this._records.TryGetValue(name, out var known))
      return known;
    var record = new PbRecord(name);
    foreach (var (field, type) in new[] { (HasValue, PbType.Integer), (NullableField, value.Stored) }) {
      record.Fields[field] = type;
      record.Ordered.Add((field, type));
    }

    this._records[name] = record;
    return record;
  }

  private static bool IsNullable(PbPlace? place) => place?.Type.Record?.Name.StartsWith(NullableStem, StringComparison.Ordinal) == true;

  /// <summary>Whether a name is pb36's reserved <c>NOTHING</c>.</summary>
  private bool IsNothing(PbExpr expression)
    => this.Pb36 && !this._helper && Bare(expression) is PbName { Suffix: "" } name && name.Name.Equals("NOTHING", StringComparison.OrdinalIgnoreCase);

  private static PbExpr Bare(PbExpr expression) => expression is PbParenthesized parenthesized ? Bare(parenthesized.Inner) : expression;

  /// <summary>The record an expression names, <see langword="null"/> for any other value, whose statements are then not kept.</summary>
  private PbPlace? RecordNamed(PbExpr expression) {
    if (this.IsNothing(expression))
      throw this.Unresolved(expression.At, NothingIsNoValue);
    var before = this.TakePending();
    var place = this.RecordPlace(Bare(expression));
    if (place is not null)
      before.AddRange(this.TakePending());
    this._pending = before;
    return place;
  }

  /// <summary>
  /// The record an expression names as a value, with the test it needs first: a <c>TYPE</c>, or the <c>TYPE</c> a
  /// nullable holds, which raises error 5 when it is empty. <see langword="null"/> for a value that is no record.
  /// </summary>
  private (PbPlace Place, List<IrStmt> Check)? WholeRecord(PbExpr expression) {
    if (this.RecordNamed(expression) is not { } place)
      return null;
    if (!IsNullable(place))
      return (place, []);
    var held = place.Fields![NullableField];
    return held.Fields is null ? null : (held, [this.RequireValue(place)]);
  }

  private static IrExpr Holds(PbPlace nullable) => new IrBinary(IrBinaryOp.NotEqual, new IrConvert(IrType.I32, nullable.Fields![HasValue].Load()), Int32(0));

  /// <summary>Error 5 where a nullable is empty.</summary>
  private IrStmt RequireValue(PbPlace nullable)
    => new IrIf(Not(Holds(nullable)), new IrBlock([new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(5), PbType.Long)).Expr)]), null);

  /// <summary>The value at a place: a scalar's own, a nullable's after the test that it holds one.</summary>
  private PbValue ValueAt(PbPlace? place, PbAt at, string what = "a record") {
    if (place is { Fields: null })
      return this.Read(place);
    if (!IsNullable(place) || place!.Fields![NullableField] is not { Fields: null } held)
      throw this.Unresolved(at, $"{what} is no value here");
    var value = this.Read(held);
    return value with { Expr = After([this.RequireValue(place)], value.Expr) };
  }

  /// <summary><c>x = NOTHING</c> clears the flag, another nullable of the type is copied whole, a value sets both fields, a constructor (#4180) runs on the one held.</summary>
  private void AssignNullable(PbPlace place, PbAssign assign, List<IrStmt> into) {
    var (has, held) = (place.Fields![HasValue], place.Fields[NullableField]);
    if (this.IsNothing(assign.Value)) {
      into.AddRange(this.TakePending());
      into.Add(has.Store(new IrConst(IrType.I16, 0)));
      return;
    }

    if (this.ConstructedBy(assign.Value) is { } constructed && constructed == held.Type.Record) {
      this.CallStatement(this.Construction(constructed, new PbPlaced(held, assign.At), assign), into);
    } else if (this.RecordNamed(assign.Value) is { } source) {
      var target = source.Type.Record == place.Type.Record ? place
        : source.Type.Record == held.Type.Record ? held
        : throw this.Unresolved(assign.At, $"type mismatch: a {source.Type} is assigned to a {place.Type}");
      into.AddRange(this.TakePending());
      CopyRecord(source, target, into);
      if (target == place)
        return;
    } else if (held.Fields is null) {
      this.Store(held, this.Expression(assign.Value), assign.At, into);
    } else {
      throw this.Unresolved(assign.At, $"type mismatch: a {place.Type} is assigned something else");
    }

    into.Add(has.Store(new IrConst(IrType.I16, -1)));
  }

  private static void CopyRecord(PbPlace source, PbPlace target, List<IrStmt> into)
    => into.AddRange(Leaves(target).Zip(Leaves(source), (to, from) => to.Store(from.Load())));

  /// <summary>
  /// <c>x ?? d</c>: <c>IF(x.HasValue, x.Value, d)</c>, or for <c>x?.m ?? d</c> <c>IF(x.HasValue, x.Value.m, d)</c>,
  /// so <c>d</c> is evaluated only when <c>x</c> is empty.
  /// </summary>
  private PbValue Coalesce(PbCoalesce coalesce) {
    var (nullable, held) = this.Held(coalesce.Nullable);
    return this.Choice(Holds(nullable), () => this.Expression(held), _ => this.Expression(coalesce.Default), coalesce.At);
  }

  /// <summary><c>x?.m</c> without a default: 0, or <c>""</c> of a string, when <c>x</c> is empty.</summary>
  private PbValue NullMember(PbNullMember member) {
    var (nullable, held) = this.Held(member);
    return this.Choice(Holds(nullable), () => this.Expression(held),
      type => type.IsString ? new(new IrStrConst(""), PbType.String) : new(new IrConst(IrType.I16, 0), PbType.Integer), member.At);
  }

  /// <summary>
  /// The nullable an operand of <c>??</c> names and the expression of what it holds, for <c>x?.m</c> the member of
  /// it, a field or a call of a <c>FUNCTION</c> member (#4177).
  /// </summary>
  private (PbPlace Nullable, PbExpr Held) Held(PbExpr operand) {
    var member = Bare(operand) as PbNullMember;
    if (this.RecordNamed(member?.Nullable ?? operand) is not { } nullable || !IsNullable(nullable))
      throw this.Unresolved(operand.At, $"'{(member is null ? "??" : "?.")}' needs a nullable on its left (a variable declared AS T?)");
    var held = new PbPlaced(nullable.Fields![NullableField], operand.At);
    if (member is null)
      return (nullable, held);
    return held.Place is { Fields: null, Type.Overlaid: null }
      ? throw this.Unresolved(member.At, $"'?.{member.Name}' needs a nullable of a TYPE on its left")
      : (nullable, new PbMember(held, member.Name, member.At, member.Suffix));
  }

  /// <summary>The kind of what the left operand of <c>??</c> holds; what was pending before it stays.</summary>
  private PbKind HeldKind(PbExpr operand) {
    var pending = this.TakePending();
    var kind = this.Expression(this.Held(operand).Held).Type.Kind;
    this._pending = pending;
    return kind;
  }
}
