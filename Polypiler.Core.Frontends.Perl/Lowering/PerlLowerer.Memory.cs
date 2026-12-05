using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

internal sealed partial class PerlLowerer {

  private static bool IsIntConst(PerlExpr op, long value)
    => op is PerlNumber { Value: { Kind: PerlNumericKind.Integer } n } && n.Integer == value;

  private static readonly Dictionary<string, string> _compoundOps = new(StringComparer.Ordinal) {
    ["+="] = "+", ["-="] = "-", ["*="] = "*", ["/="] = "/", ["%="] = "%", ["&="] = "&", ["|="] = "|", ["^="] = "^",
    ["<<="] = "<<", [">>="] = ">>"
  };

  private bool TryLowerAssignmentStatement(PerlExpr node, List<IrStmt> statements) {
    switch (node) {
      // `my $x;` / `my @a;` / `my %h;` / `my ($x, $y);`
      case PerlDeclaration { Kind: PerlDeclarator.My or PerlDeclarator.State } declaration:
        foreach (var variable in declaration.Variables.Where(v => v.Lexical is not null))
          this.DeclareUninitialized(variable, statements);
        return true;
      case PerlDeclaration { Kind: PerlDeclarator.Our }:
        return true;
      case PerlAssign { Operator: "=" } assign:
        return this.LowerAssign(assign, statements);
      case PerlAssign { Operator: ".=" } append:
        return this.LowerAppend(append, statements);
      case PerlAssign compound when _compoundOps.TryGetValue(compound.Operator, out var op):
        return this.LowerCompoundAssign(compound, op, statements);
      case PerlAssign { Operator: "||=" or "&&=" or "//=" } logical:
        return this.LowerLogicalAssign(logical, statements);
    }
    return false;
  }

  /// <summary>
  /// <c>x ||= y</c>, <c>x &amp;&amp;= y</c>, <c>x //= y</c> as a statement (perlop, "Assignment Operators"): the
  /// value is assigned where the target is false, true or undefined, and the right side is evaluated only then.
  /// </summary>
  private bool LowerLogicalAssign(PerlAssign assign, List<IrStmt> statements) {
    // perl's &&= creates a missing element as undef, which a hash of one type of value cannot hold.
    if (assign is { Operator: "&&=", Target: PerlElement { Hash: true } })
      throw this.Fail(PerlFrontend.ScalarUnsupported, "&&= on a hash element");
    var current = this.LiftExpr(assign.Target, PerlWant.Scalar);
    var test = assign.Operator == "//=" ? DefinedOf(current) : this.Truth(current);
    var then = new List<IrStmt>();
    this.StoreBack(assign.Target, this.LiftExpr(assign.Value, PerlWant.Scalar), then);
    statements.Add(new IrIf(assign.Operator == "&&=" ? test : new IrUnary(IrUnaryOp.LogicalNot, test), new(then), null));
    return true;
  }

  private void DeclareUninitialized(PerlVariable variable, List<IrStmt> statements) {
    // A variable of the state keeps what a sub stored in it before its `my` ran, as perl's does.
    if (this._variables.ContainsKey(variable.Lexical!))
      return;
    switch (variable.Sigil) {
      case '$': {
        var local = this.DeclareLocal(variable.Name, IrType.Variant, variable.Lexical);
        statements.Add(new IrDeclare(local, Undefined()));
        break;
      }
      case '@': {
        var local = this.DeclareLocal(variable.Name, IrType.List(IrType.I64), variable.Lexical);
        statements.Add(new IrDeclare(local, new IrCollection(IrCollectionOp.ListNew, local.Type, [])));
        break;
      }
      default: {
        var local = this.DeclareLocal(variable.Name, IrType.Map(IrType.String, IrType.I64, MapOrder.Insertion), variable.Lexical);
        statements.Add(new IrDeclare(local, new IrCollection(IrCollectionOp.MapNew, local.Type, [])));
        break;
      }
    }
  }

  private bool LowerAssign(PerlAssign assign, List<IrStmt> statements) {
    var target = assign.Target;
    var value = assign.Value;

    // `my $x = EXPR;`
    if (target is PerlDeclaration { Parenthesized: false, Variables: [{ Sigil: '$', Lexical: { } slot } variable] } declaration) {
      if (declaration.Kind == PerlDeclarator.Our)
        throw this.Fail(PerlFrontend.MagicUnsupported, $"global scalar ${variable.Name}");
      if (this._closureLocals.ContainsKey(slot))
        throw this.Fail(PerlFrontend.EscapingClosure, variable.Name, cause: "OBJ-CLOSURES");
      if (value is PerlAnonSub anon) {
        var lambda = this.LowerClosureExpr(anon.Sub);
        var local = this.DeclareLocal(variable.Name, lambda.Type, slot);
        this._closureLocals[slot] = lambda;
        statements.Add(new IrDeclare(local, lambda));
        return true;
      }
      this.EmitScalarAssign(slot, variable.Name, this.LiftScalarValue(value), statements);
      return true;
    }

    // `my @a = (...)`, `my %h = (...)`, `my ($x, $y) = (...)`, `($x, $y) = ...`, `@a = ...`, `%h = ...`
    if (target is PerlDeclaration { Kind: PerlDeclarator.My or PerlDeclarator.State } listDeclaration)
      return this.LowerListAssign(value, listDeclaration.Variables.Cast<PerlExpr>().ToList(), statements);
    if (target is PerlList { Parenthesized: true } targetList)
      return this.LowerListAssign(value, targetList.Items, statements);
    if (target is PerlVariable { Sigil: '@' or '%', Lexical: not null } aggregate)
      return this.LowerListAssign(value, [aggregate], statements);

    // `$| = 1`: the targets write without perl's buffering, so a constant autoflush changes nothing (#1905).
    if (target is PerlVariable { Sigil: '$', Name: "|", Lexical: null } && this.Fold(value) is not null)
      return true;

    // Write to `$_[N]` -> PLY1730 (#436)
    if (target is PerlElement { Aggregate: PerlVariable { Sigil: '@', Name: "_" } })
      throw this.Fail(PerlFrontend.SubUnsupported, "writing to @_/argument aliasing");

    if (target is PerlVariable { Sigil: '$', Lexical: { Kind: not PerlDeclarator.Our } lexical } scalar) {
      if (this._closureLocals.ContainsKey(lexical))
        throw this.Fail(PerlFrontend.EscapingClosure, scalar.Name, cause: "OBJ-CLOSURES");
      this.EmitScalarAssign(lexical, scalar.Name, this.LiftScalarValue(value), statements);
      return true;
    }

    if (target is PerlVariable { Sigil: '$', Name: "_" } && this._topicVar is not null) {
      var val = this.LiftScalarValue(value);
      statements.Add(new IrAssign(this._topicVar, this.ToType(val, this._topicVar.Type)));
      return true;
    }

    if (target is PerlElement element) {
      this.LowerIndexedStore(element, this.LiftScalarValue(value), statements);
      return true;
    }
    return false;
  }

  /// <summary>The value of the right side of a scalar assignment; an empty <c>[]</c> or <c>{}</c> is perl's empty anonymous aggregate.</summary>
  private IrExpr LiftScalarValue(PerlExpr value) => this.LiftExpr(value, PerlWant.Scalar);

  private bool LowerCompoundAssign(PerlAssign assign, string op, List<IrStmt> statements) {
    var name = this.OpName(op);
    var target = assign.Target;
    var current = this.LiftExpr(target, PerlWant.Scalar);
    var val = this.LowerNumericBinary(name, current, this.LiftExpr(assign.Value, PerlWant.Scalar));
    return this.StoreBack(target, val, statements);
  }

  private bool LowerAppend(PerlAssign assign, List<IrStmt> statements) {
    var current = this.LiftExpr(assign.Target, PerlWant.Scalar);
    var parts = new List<IrExpr> { this.ToStringExpr(current) };
    parts.AddRange(this.ConcatParts(assign.Value).Select(p => p is PerlString s ? (IrExpr)new IrStrConst(s.Value) : this.ToStringExpr(this.LiftExpr(p, PerlWant.Scalar))));
    return this.StoreBack(assign.Target, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts), statements);
  }

  private bool StoreBack(PerlExpr target, IrExpr val, List<IrStmt> statements) {
    switch (target) {
      case PerlVariable { Sigil: '$', Lexical: { Kind: not PerlDeclarator.Our } lexical } scalar:
        this.EmitScalarAssign(lexical, scalar.Name, val, statements);
        return true;
      case PerlVariable { Sigil: '$', Name: "_" } when this._topicVar is not null:
        statements.Add(new IrAssign(this._topicVar, this.ToType(val, this._topicVar.Type)));
        return true;
      case PerlElement element:
        this.LowerIndexedStore(element, val, statements);
        return true;
    }
    throw this.Fail(PerlFrontend.ScalarUnsupported, "compound assignment target");
  }

  private void EmitScalarAssign(PerlLexical slot, string name, IrExpr val, List<IrStmt> statements) {
    if (this.TryLocal(slot, out var existing)) {
      statements.Add(new IrAssign(existing, this.ToType(val, existing.Type)));
      return;
    }
    // A scalar lexical holds a scalar of any kind; the shared framework types it where it can.
    var type = IsScalar(val.Type) ? IrType.Variant : val.Type;
    var local = this.DeclareLocal(name, type, slot);
    if (!type.IsVariant) {
      statements.Add(new IrDeclare(local, val));
      return;
    }
    // Declared, then assigned: the framework keeps a variant whose declaration may trap (`my $t = $a % $b`)
    // as it is, and types one that is assigned.
    statements.Add(new IrDeclare(local, null));
    statements.Add(new IrAssign(local, this.ToType(val, type)));
  }

  private static IReadOnlyList<PerlExpr> ListItems(PerlExpr value) => value switch {
    PerlList list => list.Items,
    PerlWords words => [.. words.Words.Select(w => new PerlString(w) { Line = value.Line })],
    _ => [value]
  };

  private bool LowerListAssign(PerlExpr rhsList, IReadOnlyList<PerlExpr> lhsItems, List<IrStmt> statements) {
    var rhsItems = ListItems(rhsList);

    // A single array target: `my @a = (1, 2, 3);`, `@m = (0, @l)`.
    if (lhsItems is [PerlVariable { Sigil: '@', Lexical: { } arrSlot } array]) {
      // An array declared before keeps its element type; a map or a grep alone gives a new list of its own (#1906).
      var declared = this.TryLocal(arrSlot, out var existing);
      var init = !declared && rhsItems is [var only] && IsListBlockCall(only)
        ? this.LiftExpr(only, PerlWant.List)
        : this.ListOfItems(rhsItems, statements, declared ? existing!.Type.Element : null);
      if (declared)
        statements.Add(new IrAssign(existing!, init));
      else {
        var local = this.DeclareLocal(array.Name, init.Type, arrSlot);
        statements.Add(new IrDeclare(local, init));
      }
      return true;
    }

    // A single hash target: `my %h = (a => 1, b => 2);`, `%k = (%h, c => 3)`.
    if (lhsItems is [PerlVariable { Sigil: '%', Lexical: { } hashSlot } hash]) {
      if (rhsItems is [var pairs] && IsListBlockCall(pairs)) {
        this.LowerPairsAssign(hash, this.LiftExpr(pairs, PerlWant.List), statements);
        return true;
      }
      if (rhsItems.Any(IsListBlockCall))
        throw this.Fail(PerlFrontend.HashOrderUnsupported, "a map or a grep among other items assigned to a hash");
      var items = rhsItems.Select(item => (Hash: item is PerlVariable { Sigil: '%' } or PerlDeref { Sigil: '%' }, Value: this.LiftExpr(item, PerlWant.List))).ToArray();
      var valType = HashValueType(items, rhsItems);
      // A hash that exists is replaced: its new pairs are gathered first, as they may read it (#1915).
      var existed = this.TryLocal(hashSlot, out var target);
      var mapType = existed ? target.Type : IrType.Map(IrType.String, valType, MapOrder.Insertion);
      var local = existed ? this.TempLocal(mapType, "_copy") : this.DeclareLocal(hash.Name, mapType, hashSlot);
      statements.Add(new IrDeclare(local, new IrCollection(IrCollectionOp.MapNew, mapType, [])));
      IrExpr? key = null;
      foreach (var (isHash, value) in items) {
        if (isHash) {
          var (k, v) = (this.TempLocal(IrType.String, "_k"), this.TempLocal(value.Type.Element!, "_v"));
          statements.Add(new IrForEachCollection(value, EnumerationMode.Live, k, v, new([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void,
            [new IrLocalRef(local), new IrLocalRef(k), this.ToType(new IrLocalRef(v), mapType.Element!)]))])));
        } else if (key is null)
          key = value;
        else {
          // A key is its text: `10 => 3` stores the key "10" (#1961).
          statements.Add(new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [new IrLocalRef(local), this.ToStringExpr(key), this.ToType(value, mapType.Element!)])));
          key = null;
        }
      }
      if (existed)
        statements.Add(new IrAssign(target, new IrLocalRef(local)));
      return true;
    }

    // Scalars, then an array or a hash that takes the rest: `my ($h, @t) = (1, 2, 3);` (#1905).
    if (lhsItems is [.., PerlVariable { Sigil: '@' or '%', Lexical: not null }] && lhsItems.Count > 1
        && lhsItems.Take(lhsItems.Count - 1).All(l => l is PerlVariable { Sigil: '$', Lexical: not null })) {
      this.LowerSlurpingAssign(rhsItems, lhsItems, statements);
      return true;
    }

    // Parallel scalar assignment `my ($x, $y) = (E1, E2);`
    if (lhsItems.All(l => l is PerlVariable { Sigil: '$', Lexical: not null })) {
      var temps = new List<IrLocal>();
      for (var i = 0; i < lhsItems.Count; ++i) {
        var val = i < rhsItems.Count ? this.LiftExpr(rhsItems[i], PerlWant.List) : new IrNone(IrType.Optional(IrType.I64));
        var t = this.TempLocal(val.Type, "_la");
        statements.Add(new IrDeclare(t, val));
        temps.Add(t);
      }
      for (var i = 0; i < lhsItems.Count; ++i) {
        var variable = (PerlVariable)lhsItems[i];
        this.EmitScalarAssign(variable.Lexical!, variable.Name, new IrLocalRef(temps[i]), statements);
      }
      return true;
    }

    return false;
  }

  /// <summary>
  /// <c>($s1, …, $sk, @a) = LIST</c> or <c>(…, %h) = LIST</c> (perldata, "List value constructors"): the
  /// list is gathered first, each scalar takes its value or <c>undef</c> past the end, and the array the
  /// values that are left - none when nothing is - or the hash their pairs, a key without a value taking
  /// the element type's empty value.
  /// </summary>
  private void LowerSlurpingAssign(IReadOnlyList<PerlExpr> rhsItems, IReadOnlyList<PerlExpr> lhsItems, List<IrStmt> statements) {
    // Values of several kinds, `(0, 'a', 1)`, are gathered as scalars of any kind.
    var lifted = rhsItems.Select(item => this.LiftExpr(item, PerlWant.List)).ToArray();
    var gathered = !rhsItems.Any(IsArrayItem) && lifted.Select(value => value.Type).Distinct().Count() > 1
      ? new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.Variant), [.. lifted.Select(this.Boxed)])
      : this.ListOfItems(rhsItems, statements);
    var values = this.TempLocal(gathered.Type, "_la");
    statements.Add(new IrDeclare(values, gathered));
    var elemType = gathered.Type.Element!;
    IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(values)]);
    IrExpr At(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, elemType, [new IrLocalRef(values), index]);
    IrExpr Int(int value) => new IrConst(IrType.I32, value);
    var scalars = lhsItems.Count - 1;
    for (var i = 0; i < scalars; ++i) {
      var variable = (PerlVariable)lhsItems[i];
      var value = new IrConditional(new IrBinary(IrBinaryOp.Greater, Count(), Int(i)), this.Boxed(At(Int(i))), Undefined());
      this.EmitScalarAssign(variable.Lexical!, variable.Name, value, statements);
    }

    var rest = (PerlVariable)lhsItems[^1];
    var hash = rest.Sigil == '%';
    var restType = hash ? IrType.Map(IrType.String, elemType, MapOrder.Insertion) : IrType.List(elemType);
    var collected = this.TempLocal(restType, "_rest");
    statements.Add(new IrDeclare(collected, new IrCollection(hash ? IrCollectionOp.MapNew : IrCollectionOp.ListNew, restType, [])));
    var at = this.TempLocal(IrType.I32, "_i");
    statements.Add(new IrDeclare(at, Int(scalars)));
    var step = new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), Int(hash ? 2 : 1)));
    IrStmt body = hash
      ? new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [new IrLocalRef(collected), this.ToStringExpr(At(new IrLocalRef(at))),
        new IrConditional(new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), Int(1)), Count()),
          At(new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), Int(1))), DefaultExpr(elemType))]))
      : new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(collected), At(new IrLocalRef(at))]));
    statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), Count()), new([body, step])));
    if (this.TryLocal(rest.Lexical!, out var existing))
      statements.Add(new IrAssign(existing, this.ToType(new IrLocalRef(collected), existing.Type)));
    else
      statements.Add(new IrDeclare(this.DeclareLocal(rest.Name, restType, rest.Lexical), new IrLocalRef(collected)));
  }

  /// <summary>Whether an item of a list is an array, which perl interpolates into the list as its elements.</summary>
  private static bool IsArrayItem(PerlExpr item) => item is PerlVariable { Sigil: '@' } or PerlDeref { Sigil: '@' };

  /// <summary>
  /// A new list of the items of a list assigned to an array, in order: a scalar as one element, an array
  /// as its elements (perlop, "List value constructors"), all of the element type of the first item.
  /// A list with an array among its items is gathered into a list of its own first, so that the target
  /// may stand on the right side (#1915). An array of another element type is refused.
  /// </summary>
  private IrExpr ListOfItems(IReadOnlyList<PerlExpr> rhsItems, List<IrStmt> statements, IrType? held = null) {
    var items = rhsItems.Select(item => (Spread: IsArrayItem(item) || IsListBlockCall(item), Value: this.LiftExpr(item, PerlWant.List))).ToArray();
    var types = items.Select(item => item.Spread ? item.Value.Type.Element! : item.Value.Type).ToArray();
    // The items share one type, the wider of numbers of one kind, or are scalars of any kind (#1953).
    var elemType = held ?? (types.Length > 0 ? types.Skip(1).Aggregate(types[0], (shared, type) => this.CommonOrVariant(Sample(shared), Sample(type))) : IrType.I64);
    IrExpr Converted(IrExpr value) => held is null ? this.ToCommon(value, elemType) : this.ToType(value, elemType);
    var listType = IrType.List(elemType);
    if (!items.Any(item => item.Spread))
      return new IrCollection(IrCollectionOp.ListOf, listType, [.. items.Select(item => Converted(item.Value))]);

    var copy = this.TempLocal(listType, "_copy");
    statements.Add(new IrDeclare(copy, new IrCollection(IrCollectionOp.ListNew, listType, [])));
    foreach (var (spread, value) in items) {
      if (!spread) {
        statements.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(copy), Converted(value)])));
        continue;
      }
      var inner = value.Type.Element!;
      // The elements of an array among scalars of any kind are boxed one by one.
      if (inner != elemType && !(elemType.IsVariant && held is null))
        throw this.Fail(PerlFrontend.ArrayUnsupported, $"an array of {inner} in a list of {elemType}");
      var element = this.TempLocal(inner, "_e");
      var source = value.Type.IsArray ? new IrCollection(IrCollectionOp.ListFromArray, IrType.List(inner), [value]) : value;
      statements.Add(new IrForEachCollection(source, EnumerationMode.Live, element, null,
        new([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(copy), Converted(new IrLocalRef(element))]))])));
    }
    return new IrLocalRef(copy);
  }

  /// <summary>
  /// The type of the values of a list assigned to a hash: that of the first value, a scalar after a key or
  /// the values of a hash. A hash where a value stands, an array, or a key without its value is refused:
  /// the list would not pair up as the frontend reads it (#1915).
  /// </summary>
  private IrType HashValueType(IReadOnlyList<(bool Hash, IrExpr Value)> items, IReadOnlyList<PerlExpr> rhsItems) {
    if (rhsItems.Any(IsArrayItem))
      throw this.Fail(PerlFrontend.HashOrderUnsupported, "an array assigned to a hash");
    IrType? valType = null;
    var position = 0;
    foreach (var (isHash, value) in items) {
      if (isHash) {
        if (position % 2 == 1)
          throw this.Fail(PerlFrontend.HashOrderUnsupported, "a hash where a value of a list assigned to a hash stands");
        valType ??= value.Type.Element;
        continue;
      }
      if (position++ % 2 == 1)
        valType ??= value.Type;
    }
    if (position % 2 == 1)
      throw this.Fail(PerlFrontend.HashOrderUnsupported, "an odd number of elements assigned to a hash");
    return valType ?? IrType.I64;
  }

  private IrExpr LowerScalarContext(PerlExpr inner) {
    var expr = this.LiftExpr(inner, PerlWant.Scalar);
    if (expr.Type.IsList)
      return new IrCollection(IrCollectionOp.ListCount, IrType.I32, [expr]);
    if (expr.Type.IsArray)
      return new IrArrayLength(expr);
    if (expr.Type.Kind == IrTypeKind.Map)
      return new IrCollection(IrCollectionOp.MapCount, IrType.I32, [expr]);
    return expr;
  }

  private IrExpr LowerPadAvRead(PerlLexical lexical, string name) {
    if (!this.TryLocal(lexical, out var local))
      throw this.Fail(PerlFrontend.ArrayUnsupported, $"the array @{name} of an enclosing scope");
    return new IrLocalRef(local);
  }

  private IrExpr LowerAnonList(PerlAnonArray op) {
    var items = op.Items.Select(e => this.LiftExpr(e, PerlWant.List)).ToArray();
    var elemType = items.Length > 0 ? items[0].Type : IrType.I64;
    var arrType = IrType.Array(elemType);
    return new IrIntrinsic(IrIntrinsicOp.ArrayOf, arrType, items.Select(e => this.ToType(e, elemType)).ToArray());
  }

  private IrExpr LowerRefGen(PerlExpr operand) {
    var inner = operand is PerlList { Parenthesized: true, Items: [var only] } ? only : operand;
    switch (inner) {
      case PerlCall { Ampersand: true, Arguments: null }:
        throw this.Fail(PerlFrontend.EscapingClosure, "\\&sub", cause: "OBJ-CLOSURES");
      case PerlVariable { Sigil: '@', Lexical: { } a } array:
        return this.LowerPadAvRead(a, array.Name);
      case PerlVariable { Sigil: '%', Lexical: { } h } hash:
        return this.LowerPadHvRead(h, hash.Name);
      case PerlVariable { Sigil: '$', Lexical: { } s }:
        if (this.TryLocal(s, out var local))
          return new IrLocalRef(local);
        throw this.Fail(PerlFrontend.ScalarUnsupported, "reference to an undeclared scalar");
    }
    throw this.Fail(PerlFrontend.ReferenceUnsupported, inner is PerlList ? "refgen" : "srefgen");
  }

  private IrExpr LowerDeref(PerlDeref deref, PerlWant want) {
    switch (deref.Sigil) {
      case '$':
        if (deref.Reference is PerlVariable { Sigil: '$', Lexical: { } lexical } && this.TryLocal(lexical, out var scalar))
          return new IrLocalRef(scalar);
        throw this.Fail(PerlFrontend.ReferenceUnsupported, "symbolic or indirect scalar dereference");
      case '@':
        if (deref.Reference is PerlVariable { Sigil: '$', Lexical: { } arrayRef } && this.TryLocal(arrayRef, out var local)) {
          if (want == PerlWant.Scalar)
            return local.Type.IsList
              ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(local)])
              : new IrArrayLength(new IrLocalRef(local));
          return new IrLocalRef(local);
        }
        throw this.Fail(PerlFrontend.ReferenceUnsupported, "array dereference");
      case '%':
        if (deref.Reference is PerlVariable { Sigil: '$', Lexical: { } hashRef } && this.TryLocal(hashRef, out var map))
          return new IrLocalRef(map);
        throw this.Fail(PerlFrontend.ReferenceUnsupported, "hash dereference");
    }
    throw this.Fail(PerlFrontend.ReferenceUnsupported, $"{deref.Sigil} dereference");
  }

  private IrExpr LowerLastIndex(PerlLastIndex op) {
    var arr = op.Array is PerlDeref { Sigil: '@', Reference: PerlVariable { Sigil: '$' } reference }
      ? this.LiftExpr(reference, PerlWant.Scalar)
      : this.LiftExpr(op.Array, PerlWant.List);
    var len = arr.Type.IsList
      ? (IrExpr)new IrCollection(IrCollectionOp.ListCount, IrType.I32, [arr])
      : new IrArrayLength(arr);
    return new IrBinary(IrBinaryOp.Subtract, len, new IrConst(IrType.I32, 1));
  }

  // ---- elements ----

  /// <summary>The aggregate an element reads: a lexical array or hash, or the reference a subscript chain or an expression gives.</summary>
  private IrExpr LowerAggregate(PerlExpr aggregate) {
    switch (aggregate) {
      case PerlVariable { Sigil: '@', Lexical: { Kind: not PerlDeclarator.Our } a } array:
        return this.LowerPadAvRead(a, array.Name);
      case PerlVariable { Sigil: '%', Lexical: { Kind: not PerlDeclarator.Our } h } hash:
        return this.LowerPadHvRead(h, hash.Name);
      case PerlVariable { Sigil: '%' or '@' } global:
        if (_magicGlobals.Contains(ShortName(global.Name)))
          throw this.Fail(PerlFrontend.MagicUnsupported, $"%{ShortName(global.Name)}/@{ShortName(global.Name)}");
        if (global is { Sigil: '@', Name: "_" })
          return this._argsList is { } args ? new IrLocalRef(args) : throw this.Fail(PerlFrontend.SubUnsupported, "@_ outside parameter unpacking");
        throw this.Fail(PerlFrontend.ReferenceUnsupported, "multideref target");
      case PerlDeref { Sigil: '@' or '%', Reference: var reference }:
        return this.LiftExpr(reference, PerlWant.Scalar);
    }
    throw this.Fail(PerlFrontend.ReferenceUnsupported, "multideref target");
  }

  private IrExpr LowerElementRead(PerlElement element) {
    if (this.TryLowerInsideOutRead(element, out var insideOut))
      return insideOut;
    if (element is { Hash: false, Aggregate: PerlVariable { Sigil: '@', Name: "_", Lexical: null }, Index: PerlNumber { Value.IsIntegral: true } argIndex }
        && argIndex.Value.Integer >= 0 && argIndex.Value.Integer < this._argParams.Count)
      return new IrLocalRef(this._argParams[(int)argIndex.Value.Integer]);
    if (this._argsList is not null && element is { Hash: false, Aggregate: PerlVariable { Sigil: '@', Name: "_", Lexical: null } })
      return this.ArgumentAt(this.ToType(this.LiftExpr(element.Index, PerlWant.Scalar), IrType.I32));
    var current = this.LowerAggregate(element.Aggregate);
    if (!element.Hash) {
      var idx = this.ToType(this.LiftExpr(element.Index, PerlWant.Scalar), IrType.I32);
      return this.BuildIndexedRead(current, idx);
    }
    return this.BuildHashRead(current, element.Index, IsSimpleKey(element.Index));
  }

  /// <summary>Whether perl reads a key without evaluating an expression (a constant or a plain scalar), which its multideref op does.</summary>
  private static bool IsSimpleKey(PerlExpr key) => key is PerlString or PerlNumber or PerlVariable { Sigil: '$' };

  private IrExpr BuildIndexedRead(IrExpr arr, IrExpr idx) {
    if (arr.Type.IsList) {
      var len = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [arr]);
      var norm = new IrConditional(new IrBinary(IrBinaryOp.Less, idx, new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Add, len, idx), idx);
      return new IrCollection(IrCollectionOp.ListGet, arr.Type.Element!, [arr, norm]);
    }
    if (arr.Type.IsArray) {
      var len = new IrArrayLength(arr);
      var norm = new IrConditional(new IrBinary(IrBinaryOp.Less, idx, new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Add, len, idx), idx);
      return new IrArrayLoad(arr, norm);
    }
    throw this.Fail(PerlFrontend.ArrayUnsupported, $"indexing {arr.Type}");
  }

  private void LowerIndexedStore(PerlElement element, IrExpr value, List<IrStmt> statements) {
    if (this.TryLowerInsideOutStore(element, value, statements))
      return;
    var current = this.LowerAggregate(element.Aggregate);
    if (!element.Hash) {
      var idx = this.ToType(this.LiftExpr(element.Index, PerlWant.Scalar), IrType.I32);
      if (current.Type.IsList)
        statements.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [current, idx, this.ToType(value, current.Type.Element!)])));
      else if (current.Type.IsArray)
        statements.Add(new IrStore(current, idx, this.ToType(value, current.Type.Element!)));
      else
        throw this.Fail(PerlFrontend.ArrayUnsupported, $"indexing {current.Type}");
      return;
    }
    this.EmitHashStore(current, element.Index, value, statements);
  }

  /// <summary>
  /// <c>push @a, LIST;</c> or <c>unshift @a, LIST;</c> as a statement (#1952, perlfunc): every value of
  /// the list is added, in order - at the end, or in front with the first value first - and an array
  /// among them adds its elements, as they were before the statement. <see langword="false"/> where the
  /// target is no list, which <see cref="LowerListMutation"/> refuses.
  /// </summary>
  private bool LowerAddStatement(PerlCall op, List<IrStmt> statements) {
    var kids = op.Arguments!;
    var target = this.LiftExpr(kids[0], PerlWant.List);
    if (!target.Type.IsList)
      return false;
    var elemType = target.Type.Element!;
    var list = this.TempLocal(target.Type, "_target");
    statements.Add(new IrDeclare(list, target));
    var front = op.Name == "unshift";
    var at = front ? this.TempLocal(IrType.I32, "_at") : null;
    if (at is not null)
      statements.Add(new IrDeclare(at, new IrConst(IrType.I32, 0)));
    IEnumerable<IrStmt> Add(IrExpr value) => at is null
      ? [new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), this.ToType(value, elemType)]))]
      : [new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [new IrLocalRef(list), new IrLocalRef(at), this.ToType(value, elemType)])),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 1)))];
    foreach (var kid in kids.Skip(1)) {
      if (kid is not (PerlVariable { Sigil: '@' } or PerlDeref { Sigil: '@' })) {
        statements.AddRange(Add(this.LiftExpr(kid, PerlWant.List)));
        continue;
      }
      // The elements are copied first, so that `push @a, @a` adds each once.
      var values = this.LiftExpr(kid, PerlWant.List);
      var copy = new IrCollection(IrCollectionOp.ListFromArray, IrType.List(values.Type.Element!),
        [values.Type.IsArray ? values : new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(values.Type.Element!), [values])]);
      var element = this.TempLocal(values.Type.Element!, "_e");
      statements.Add(new IrForEachCollection(copy, EnumerationMode.Live, element, null, new([.. Add(new IrLocalRef(element))])));
    }
    return true;
  }

  private IrExpr LowerListMutation(PerlCall op) {
    var kids = op.Arguments ?? [];
    if (kids.Count == 0)
      throw this.Fail(PerlFrontend.ArrayUnsupported, op.Name);
    var target = this.LiftExpr(kids[0], PerlWant.List);
    if (!target.Type.IsList)
      throw this.Fail(PerlFrontend.ArrayUnsupported, $"{op.Name} on non-list {target.Type}");

    var elemType = target.Type.Element!;
    // As a value only one value is added here; several, or an array, only as a statement (#1952).
    if (op.Name is "push" or "unshift" && (kids.Count > 2 || kids.Count == 2 && kids[1] is PerlVariable { Sigil: '@' } or PerlDeref { Sigil: '@' }))
      throw this.Fail(PerlFrontend.ArrayUnsupported, $"{op.Name} of several values as a value");
    if (op.Name == "push" && kids.Count >= 2)
      return new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [target, this.ToType(this.LiftExpr(kids[1], PerlWant.List), elemType)]);
    if (op.Name == "pop")
      return new IrCollection(IrCollectionOp.ListRemoveLast, IrCollections.Absent(elemType)!, [target]);
    if (op.Name == "unshift" && kids.Count >= 2)
      return new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [target, new IrConst(IrType.I32, 0), this.ToType(this.LiftExpr(kids[1], PerlWant.List), elemType)]);
    if (op.Name == "shift")
      return new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [target, new IrConst(IrType.I32, 0)]);

    throw this.Fail(PerlFrontend.ArrayUnsupported, op.Name);
  }

  private IrExpr LowerJoin(PerlCall op) {
    var kids = op.Arguments ?? [];
    if (kids.Count >= 2) {
      var sep = this.StringOperand(this.LiftExpr(kids[0], PerlWant.Scalar));
      if (sep.Type == IrType.String) {
        if (kids.Count == 2) {
          var arr = this.LiftExpr(kids[1], PerlWant.List);
          if (arr.Type == IrType.Array(IrType.String))
            return new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [sep, arr]);
          if (arr.Type == IrType.List(IrType.String))
            return new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [sep, new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(IrType.String), [arr])]);
          if (arr.Type is { IsArray: true } or { IsList: true })
            return this.JoinConverted(sep, arr);
        }
        var elems = kids.Skip(1).Select(k => this.ToStringExpr(this.LiftExpr(k, PerlWant.List))).ToArray();
        var arrExpr = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.String), elems);
        return new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [sep, arrExpr]);
      }
    }
    throw this.Fail(PerlFrontend.ArrayUnsupported, "join");
  }

  /// <summary>
  /// <c>join</c> over an array or list whose elements are no strings (#1789): each element as <c>.</c>
  /// converts it - a scalar of any kind by its text, a number as perl prints it - joined with the
  /// separator. A function of the module, so that the separator and the items are evaluated once.
  /// Elements that have no text in the subset are refused as <c>.</c> refuses them.
  /// </summary>
  private IrExpr JoinConverted(IrExpr separator, IrExpr items) {
    var element = items.Type.Element!;
    this.ToStringExpr(new IrLocalRef(new IrLocal("item", element)));
    var name = "PerlJoin_" + new string([.. items.Type.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
    return this.CallGenerated(name, () => {
      var (glue, source) = (new IrLocal("separator", IrType.String), new IrLocal("items", items.Type));
      var (parts, index) = (new IrLocal("parts", IrType.List(IrType.String)), new IrLocal("index", IrType.I32));
      var at = new IrLocalRef(index);
      var (count, item) = items.Type.IsArray
        ? ((IrExpr)new IrArrayLength(new IrLocalRef(source)), (IrExpr)new IrArrayLoad(new IrLocalRef(source), at))
        : (new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(source)]), new IrCollection(IrCollectionOp.ListGet, element, [new IrLocalRef(source), at]));
      var add = new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(parts), this.ToStringExpr(item)]));
      var step = new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, at, new IrConst(IrType.I32, 1)))]);
      var joined = new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String,
        [new IrLocalRef(glue), new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(IrType.String), [new IrLocalRef(parts)])]);
      return new IrFunction(name, false, IrType.String, [glue, source], [parts, index], new IrBlock([
        new IrDeclare(parts, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])),
        new IrDeclare(index, new IrConst(IrType.I32, 0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, at, count), new IrBlock([add]), step),
        new IrReturn(joined)
      ]));
    }, separator, items);
  }

  private IrExpr LowerLength(PerlCall op) {
    var arg = this.StringOperand(this.LiftExpr(op.Arguments![0], PerlWant.Scalar));
    if (arg.Type == IrType.String)
      return new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [arg]);
    if (arg.Type.IsArray)
      return new IrArrayLength(arg);
    throw this.Fail(PerlFrontend.StringUnsupported, $"length on {arg.Type}");
  }

  // ---- strings ----

  /// <summary>The parts a chain of <c>.</c> and interpolations concatenates, as perl's multiconcat op takes them: constants merged.</summary>
  private List<PerlExpr> ConcatParts(PerlExpr expression) {
    var parts = new List<PerlExpr>();
    void Add(PerlExpr e) {
      switch (e) {
        case PerlBinary { Operator: "." } concat when this.Fold(concat) is null:
          Add(concat.Left);
          AddOperand(concat.Right);
          return;
        case PerlInterpolation interpolation:
          foreach (var part in interpolation.Parts)
            AddOperand(part);
          return;
      }
      AddOperand(e);
    }
    void AddOperand(PerlExpr e) {
      if (e is PerlInterpolation nested) {
        foreach (var part in nested.Parts)
          AddOperand(part);
        return;
      }
      var folded = this.Fold(e);
      if (folded is not null && (folded.Text is not null || folded.Number is not null)) {
        var text = folded.AsString();
        if (parts.Count > 0 && parts[^1] is PerlString previous)
          parts[^1] = new PerlString(previous.Value + text) { Line = previous.Line };
        else
          parts.Add(new PerlString(text) { Line = e.Line });
        return;
      }
      parts.Add(e);
    }
    Add(expression);
    return parts;
  }

  private IrExpr LowerConcatParts(List<PerlExpr> parts) {
    var lowered = parts.Select(p => p is PerlString s ? this.LowerString(s.Value) : this.ToStringExpr(this.LiftExpr(p, PerlWant.Scalar))).ToList();
    return lowered.Count == 1 ? lowered[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, lowered);
  }

  private IrExpr ToStringExpr(IrExpr expr)
    => expr.Type == IrType.String ? expr
      : expr.Type.IsVariant ? new IrCall(PerlHelpers.ToString, IrType.String, [expr])
      // An element that may be missing is undef there, which is the empty text (#1905).
      : expr.Type.IsOptional && IsScalar(expr.Type) ? new IrCall(PerlHelpers.ToString, IrType.String, [this.Boxed(expr)])
      : expr.Type.IsFloat ? new IrCall(PerlHelpers.NumberText, IrType.String, [PerlBounds.Promote(expr, IrType.F64)])
      : expr.Type.IsNumeric ? new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [expr])
      : expr.Type == IrType.Bool ? new IrConditional(expr, new IrStrConst("1"), new IrStrConst(""))
      : throw this.Fail(PerlFrontend.StringUnsupported, $"string conversion of {expr.Type}");

  /// <summary>An operand a string operator takes: a scalar of any kind as its text, any other value as it is.</summary>
  private IrExpr StringOperand(IrExpr expr) => expr.Type.IsVariant ? this.Unboxed(expr, IrType.String) : expr;

  private IrExpr LowerRepeat(PerlBinary op) {
    if (op.Left is PerlList { Parenthesized: true } || op.Left is PerlWords)
      throw this.Fail(PerlFrontend.ArrayUnsupported, "repeat");
    var s = this.StringOperand(this.LiftExpr(op.Left, PerlWant.Scalar));
    var n = this.ToType(this.LiftExpr(op.Right, PerlWant.Scalar), IrType.I32);
    if (s.Type == IrType.String)
      return new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [s, n]);
    throw this.Fail(PerlFrontend.ArrayUnsupported, "repeat");
  }

  private IrExpr LowerSubstr(PerlCall op) {
    var kids = op.Arguments ?? [];
    if (kids.Count >= 4)
      throw this.Fail(PerlFrontend.StringUnsupported, "4-argument substr");
    if (kids.Count == 3 && IsIntConst(kids[1], 0)) {
      var s = this.StringOperand(this.LiftExpr(kids[0], PerlWant.Scalar));
      if (s.Type == IrType.String)
        return new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [s, new IrConst(IrType.I32, 0), this.ToType(this.LiftExpr(kids[2], PerlWant.Scalar), IrType.I32)]);
    }
    var str = this.StringOperand(this.LiftExpr(kids[0], PerlWant.Scalar));
    var off = this.ToType(this.LiftExpr(kids[1], PerlWant.Scalar), IrType.I32);
    if (str.Type == IrType.String) {
      return kids.Count == 2
        ? new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [str, off])
        : new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [str, off, this.ToType(this.LiftExpr(kids[2], PerlWant.Scalar), IrType.I32)]);
    }
    throw this.Fail(PerlFrontend.StringUnsupported, "substr");
  }

  private IrExpr LowerOrd(PerlCall op) {
    // Fast path: `ord(substr($bytes, $i, 1))` on a `u8[]` byte buffer (#437).
    var argOp = op.Arguments![0];
    if (argOp is PerlCall { Builtin: true, Name: "substr", Arguments: var skids }) {
      if (skids is [var buffer, var start, var length] && IsIntConst(length, 1)) {
        var buf = this.LiftExpr(buffer, PerlWant.Scalar);
        if (buf.Type == IrType.Array(IrType.U8))
          return new IrConvert(IrType.I32, new IrArrayLoad(buf, IsIntConst(start, 0) ? new IrConst(IrType.I32, 0) : this.ToType(this.LiftExpr(start, PerlWant.Scalar), IrType.I32)));
      }
    }

    var s = this.StringOperand(this.LiftExpr(argOp, PerlWant.Scalar));
    if (s.Type == IrType.String) {
      var len = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [s]);
      return new IrConditional(new IrBinary(IrBinaryOp.Equal, len, new IrConst(IrType.I32, 0)),
        new IrConst(IrType.I32, 0),
        new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [s, new IrConst(IrType.I32, 0)])));
    }
    throw this.Fail(PerlFrontend.StringUnsupported, "ord");
  }

  private IrExpr LowerChr(PerlCall op) {
    var n = this.ToType(this.LiftExpr(op.Arguments![0], PerlWant.Scalar), IrType.U16);
    return new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [n]);
  }

  private IrExpr LowerVec(PerlCall op) {
    var kids = op.Arguments ?? [];
    if (kids.Count == 3 && IsIntConst(kids[2], 8)) {
      var buf = this.StringOperand(this.LiftExpr(kids[0], PerlWant.Scalar));
      var idx = this.ToType(this.LiftExpr(kids[1], PerlWant.Scalar), IrType.I32);
      if (buf.Type == IrType.Array(IrType.U8))
        return new IrArrayLoad(buf, idx);
      if (buf.Type == IrType.String)
        return new IrConvert(IrType.U8, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [buf, idx]));
    }
    throw this.Fail(PerlFrontend.StringUnsupported, "vec");
  }

  private string? ConstantTemplate(PerlExpr expression) => this.Fold(expression)?.Text;

  private IrExpr LowerUnpack(PerlCall op, PerlWant want) {
    var kids = op.Arguments ?? [];
    if (kids.Count < 2 || this.ConstantTemplate(kids[0]) is not { } tmpl)
      throw this.Fail(PerlFrontend.PackTemplateUnsupported, "<dynamic>", "template must be a constant string");

    var items = PerlPackTemplate.Parse(tmpl, out var error);
    if (error is not null)
      throw this.Fail(PerlFrontend.PackTemplateUnsupported, tmpl, error);

    var buf = this.LiftExpr(kids[1], PerlWant.Scalar);
    var first = items[0];
    // A byte buffer in scalar context gives the first value of a field of many too, not the buffer (#1833).
    if (want == PerlWant.Scalar && first is { IsPad: false, Count: not (0 or 1) } && buf.Type == IrType.Array(IrType.U8))
      return this.UnpackBytes(first, buf);
    if (first.Type == IrType.U8 && first.Count == -1 && buf.Type == IrType.Array(IrType.U8))
      return buf;
    if (first.Type is { Kind: IrTypeKind.U8 or IrTypeKind.I8 } && first.Count == 1 && buf.Type == IrType.Array(IrType.U8)) {
      var ld = new IrArrayLoad(buf, new IrConst(IrType.I32, 0));
      return first.Type == IrType.U8 ? ld : new IrConvert(IrType.I8, ld);
    }
    if (first.Type.Size is 2 or 4 or 8 && buf.Type == IrType.Array(IrType.U8)) {
      var loadOp = first.LittleEndian ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig;
      return new IrIntrinsic(loadOp, first.Type, [buf, new IrConst(IrType.I32, 0)]);
    }
    if (items is [{ IsPad: false, Count: 1 } field] && (buf.Type == IrType.String || buf.Type.IsVariant))
      return this.UnpackText(field, this.StringOperand(buf));
    // In scalar context perl gives the first value the template produces, whatever its count (#1789).
    if (want == PerlWant.Scalar && first is { IsPad: false, Count: not 0 } && (buf.Type == IrType.String || buf.Type.IsVariant))
      return this.UnpackText(first, this.StringOperand(buf));
    throw this.Fail(PerlFrontend.PackTemplateUnsupported, tmpl, "unsupported buffer type or multi-field unpack");
  }

  /// <summary>
  /// One integer field unpacked from a string of bytes, as perl reads it: the low eight bits of each of
  /// the first characters in the field's byte order (a wider character wraps, as perl warns), and
  /// <c>undef</c> where the string is shorter than the field. The call of a function of the module.
  /// </summary>
  private IrExpr UnpackText(PerlPackItem field, IrExpr text) {
    var size = field.Type.Size;
    var name = $"PerlUnpack_{field.Type}_{(field.LittleEndian || size == 1 ? "le" : "be")}";
    return this.CallGenerated(name, () => {
      var parameter = new IrLocal("text", IrType.String);
      IrExpr value = new IrConst(IrType.U64, 0);
      for (var index = 0; index < size; ++index) {
        var unit = new IrConvert(IrType.U64, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [new IrLocalRef(parameter), new IrConst(IrType.I32, index)]));
        var octet = new IrBinary(IrBinaryOp.And, unit, new IrConst(IrType.U64, 0xFF));
        var shift = 8 * (field.LittleEndian ? index : size - 1 - index);
        value = new IrBinary(IrBinaryOp.Or, value, shift == 0 ? octet : new IrBinary(IrBinaryOp.ShiftLeft, octet, new IrConst(IrType.I32, shift)));
      }

      var shortText = new IrBinary(IrBinaryOp.Less, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrLocalRef(parameter)]), new IrConst(IrType.I32, size));
      return new IrFunction(name, false, IrType.Variant, [parameter], [], new IrBlock([
        new IrIf(shortText, new IrBlock([new IrReturn(Undefined())]), null),
        new IrReturn(this.Boxed(new IrConvert(field.Type, value, IrConversion.Wrap)))
      ]));
    }, text);
  }

  /// <summary>
  /// The first value of an integer field unpacked from a byte buffer in scalar context (#1833): the field
  /// read in its byte order from the start, <c>undef</c> where the buffer is shorter than the field. The
  /// call of a function of the module.
  /// </summary>
  private IrExpr UnpackBytes(PerlPackItem field, IrExpr bytes) {
    var size = field.Type.Size;
    var name = $"PerlUnpackBytes_{field.Type}_{(field.LittleEndian || size == 1 ? "le" : "be")}";
    return this.CallGenerated(name, () => {
      var parameter = new IrLocal("bytes", bytes.Type);
      var start = new IrConst(IrType.I32, 0);
      var load = new IrArrayLoad(new IrLocalRef(parameter), start);
      IrExpr value = size > 1 ? new IrIntrinsic(field.LittleEndian ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig, field.Type, [new IrLocalRef(parameter), start])
        : field.Type == IrType.U8 ? load : new IrConvert(field.Type, load, IrConversion.Wrap);
      var shortBuffer = new IrBinary(IrBinaryOp.Less, new IrArrayLength(new IrLocalRef(parameter)), new IrConst(IrType.I32, size));
      return new IrFunction(name, false, IrType.Variant, [parameter], [], new IrBlock([
        new IrIf(shortBuffer, new IrBlock([new IrReturn(Undefined())]), null),
        new IrReturn(this.Boxed(value))
      ]));
    }, bytes);
  }

  private IrExpr LowerPack(PerlCall op) {
    var kids = op.Arguments ?? [];
    if (kids.Count < 1 || this.ConstantTemplate(kids[0]) is not { } tmpl)
      throw this.Fail(PerlFrontend.PackTemplateUnsupported, "<dynamic>", "template must be a constant string");

    var items = PerlPackTemplate.Parse(tmpl, out var error);
    if (error is not null)
      throw this.Fail(PerlFrontend.PackTemplateUnsupported, tmpl, error);

    if (items is [{ Type.Kind: IrTypeKind.U8, Count: 1 }] && kids.Count == 2) {
      var b = this.ToType(this.LiftExpr(kids[1], PerlWant.List), IrType.U8);
      return new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U8), [b]);
    }
    throw this.Fail(PerlFrontend.PackTemplateUnsupported, tmpl, "unsupported pack form");
  }

  private IrExpr LowerStringCompare(string name, PerlExpr leftOp, PerlExpr rightOp) {
    var left = this.LiftExpr(leftOp, PerlWant.Scalar);
    var right = this.LiftExpr(rightOp, PerlWant.Scalar);
    if (Dynamic(left, right)) {
      var (a, b) = (this.Boxed(left), this.Boxed(right));
      return name == "scmp"
        ? new IrCall(PerlHelpers.Cmp, IrType.I64, [a, b])
        : new IrCall(PerlHelpers.StringCompare, IrType.Bool, [new IrConst(IrType.I32, Array.IndexOf(_stringComparisons, name)), a, b]);
    }
    var l = this.ToStringExpr(left);
    var r = this.ToStringExpr(right);
    if (name == "seq") return new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [l, r]);
    if (name == "sne") return new IrUnary(IrUnaryOp.LogicalNot, new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [l, r]));
    var cmp = new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [l, r]);
    return name switch {
      "scmp" => cmp,
      "slt" => new IrBinary(IrBinaryOp.Less, cmp, new IrConst(IrType.I32, 0)),
      "sle" => new IrBinary(IrBinaryOp.LessOrEqual, cmp, new IrConst(IrType.I32, 0)),
      "sgt" => new IrBinary(IrBinaryOp.Greater, cmp, new IrConst(IrType.I32, 0)),
      _ => new IrBinary(IrBinaryOp.GreaterOrEqual, cmp, new IrConst(IrType.I32, 0))
    };
  }

}
