using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// pb36's type aliases and <c>ENUM</c>s (#4242, docs/PB36-LANGUAGE.md "ENUM blocks", "Type aliases"), and the
/// constant integers their values, the equates, the bounds and the lengths are. Converted from PB-Compiler
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e, Semantics/Binder.cs: DefineEnum, ResolveTypeName;
/// Semantics/ConstantFolder.cs).
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The type aliases and the names of the <c>ENUM</c>s, each with the type it names.</summary>
  private readonly Dictionary<string, PbTypeRef> _aliases = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The members of the <c>ENUM</c>s, each with the constant it reads as.</summary>
  private readonly Dictionary<string, PbValue> _members = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The values of the members as written or counted, which a constant expression computes with: one its type does not hold is not wrapped there.</summary>
  private readonly Dictionary<string, long> _memberValues = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>
  /// The names of the aliases and the <c>ENUM</c>s, <c>INTEGER</c> for one without <c>AS</c>: a name that is a type
  /// already is refused, and so is a chain of aliases that comes back to itself.
  /// </summary>
  private void DeclareAliases(IReadOnlyList<PbStatement> statements) {
    var records = statements.OfType<PbTypeDeclaration>().Select(record => record.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var statement in statements) {
      var (name, type) = statement switch {
        PbTypeAlias alias => (alias.Name, alias.Type),
        PbEnum enumeration => (enumeration.Name, enumeration.Type ?? new PbTypeRef("INTEGER", null, enumeration.At)),
        _ => (null, null)
      };
      if (name is null)
        continue;
      if (PbType.OfKeyword(name) is not null || records.Contains(name) || !this._aliases.TryAdd(name, type!))
        throw this.Unresolved(statement.At, $"duplicate type name '{name}'");
    }

    foreach (var (name, type) in this._aliases) {
      var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
      for (var next = type; this._aliases.TryGetValue(next.Name, out var target); next = target)
        if (!seen.Add(next.Name))
          throw this.Unresolved(type.At, $"type alias '{name}' is circular");
    }
  }

  /// <summary>The type an <c>AS</c> clause names once its aliases are resolved: an alias of a pointer is the pointer.</summary>
  private PbTypeRef? Unaliased(PbTypeRef? declared) {
    while (declared is { IsPointer: false, Length: null } && this._aliases.TryGetValue(declared.Name, out var target))
      declared = target;
    return declared;
  }

  /// <summary>An equate, whose value may name the equates and the members before it; one the lowering does not fold is of the narrowest type that holds it.</summary>
  private void DeclareEquate(PbEquate equate) {
    var value = this.Expression(equate.Value);
    if (this.Constant(equate.Value) is { } folded && (value.Expr is not IrConst { Value: var lowered } || lowered != folded))
      value = Folded(folded, PbType.Integer);
    if (value.Expr is not (IrConst or IrStrConst))
      throw this.Unresolved(equate.At, $"the equate {equate.Name} is not a constant");
    this._equates[equate.Name] = value;
  }

  /// <summary>The members of an <c>ENUM</c>: they count up from 0 or from the value set before, and a later one of a name replaces the earlier.</summary>
  private void DeclareMembers(PbEnum enumeration) {
    var named = this._aliases[enumeration.Name];
    var type = this.TypeOf(enumeration.Name, "", named, enumeration.At);
    if (!type.IsInteger || this.Unaliased(named)!.IsPointer)
      throw this.Unsupported(enumeration.At, $"the ENUM '{enumeration.Name}' of a type that is no integer");
    var next = 0L;
    foreach (var member in enumeration.Members) {
      if (member.Value is { } written)
        next = this.Constant(written) ?? throw this.Unresolved(member.At, $"ENUM member {member.Name} value is not a compile-time constant");
      this._memberValues[member.Name] = next;
      this._members[member.Name] = new(new IrConst(type.Ir, IrOperators.Wrap(type.Ir, next)), type);
      next = unchecked(next + 1);
    }
  }

  /// <summary>Whether a name reads as a member of an <c>ENUM</c>: no variable of its name is in scope yet.</summary>
  private bool IsMember(PbName name)
    => name.Suffix.Length == 0 && this._members.ContainsKey(name.Name) && !this.IsVariable(name)
      && (this._scope.IsMain || !this._main.Shared.Contains(this.KeyOf(this._main, name.Name, "")));

  /// <summary>
  /// The value of a constant integer expression, or <see langword="null"/> for any other and for one 64 bits do not
  /// hold. A member of an <c>ENUM</c> is its value here even where a variable has its name, as pbc folds it.
  /// </summary>
  private long? Constant(PbExpr expression) {
    switch (expression) {
      case PbInteger literal:
        return IntegerLiteral(literal).Expr is IrConst { Value: var written } ? written : null;
      case PbName name when name.Name.StartsWith('%'):
        return this._equates.TryGetValue(name.Name, out var equate) && equate is { Expr: IrConst { Value: var known }, Type.IsInteger: true } ? known : null;
      case PbName { Suffix: "" } name:
        return this._memberValues.TryGetValue(name.Name, out var member) ? member : null;
      case PbParenthesized parenthesized:
        return this.Constant(parenthesized.Inner);
      case PbUnary unary when this.Constant(unary.Operand) is { } operand:
        return unary.Operator.ToUpperInvariant() switch { "NOT" => ~operand, "-" => InRange(-(Int128)operand), _ => operand };
      case PbBinary binary when this.Constant(binary.Left) is { } left && this.Constant(binary.Right) is { } right:
        return ConstantOf(binary.Operator.ToUpperInvariant(), left, right);
      default:
        return null;
    }
  }

  /// <summary>An operator on two constant integers; <see langword="null"/> for <c>/</c> and <c>^</c>, whose results are reals, and for a division by zero.</summary>
  private static long? ConstantOf(string op, long left, long right) => op switch {
    "+" => InRange((Int128)left + right),
    "-" => InRange((Int128)left - right),
    "*" => InRange((Int128)left * right),
    "\\" when right != 0 => InRange((Int128)left / right),
    "MOD" when right != 0 => (long)((Int128)left % right),
    "AND" => left & right,
    "OR" => left | right,
    "XOR" => left ^ right,
    "EQV" => ~(left ^ right),
    "IMP" => ~left | right,
    _ => Relation(op) switch {
      IrBinaryOp.Equal => left == right ? -1 : 0,
      IrBinaryOp.NotEqual => left != right ? -1 : 0,
      IrBinaryOp.Less => left < right ? -1 : 0,
      IrBinaryOp.LessOrEqual => left <= right ? -1 : 0,
      IrBinaryOp.Greater => left > right ? -1 : 0,
      IrBinaryOp.GreaterOrEqual => left >= right ? -1 : 0,
      _ => null
    }
  };

  private static long? InRange(Int128 value) => value >= long.MinValue && value <= long.MaxValue ? (long)value : null;

}
