using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Property patterns, <c>x is { Length: &gt; 3 }</c> and <c>x is not { CanSeek: true }</c> (#4317): the test that there is
/// a value, where its type has <c>null</c>, and then the patterns of its members from left to right, which are the
/// patterns on scalars or property patterns again. The value is evaluated once.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a pattern is a property pattern or tests only that there is a value, in parentheses or behind <c>not</c> or neither.</summary>
  private bool IsPropertyPattern(PatternSyntax pattern) => pattern switch {
    ParenthesizedPatternSyntax parenthesized => this.IsPropertyPattern(parenthesized.Pattern),
    UnaryPatternSyntax negated => this.IsPropertyPattern(negated.Pattern),
    _ => this.ValueTested(pattern) is not null
  };

  /// <summary>Whether a value matches a property pattern, <c>not</c> in front of it included.</summary>
  private IrExpr PropertyTest(PatternSyntax pattern, IrExpr value) {
    switch (pattern) {
      case ParenthesizedPatternSyntax parenthesized:
        return this.PropertyTest(parenthesized.Pattern, value);
      case UnaryPatternSyntax negated:
        return Not(this.PropertyTest(negated.Pattern, value));
    }

    var (members, name) = this.ValueTested(pattern)!.Value;
    // Between two members nothing runs but a getter, so the value may be read again where there is none.
    var isStill = IsPlace(value) && (members.Count <= 1 || members.All(member => !this.IsComputed(NameOf(member)) && !this.IsPropertyPattern(member.Pattern)));
    var (first, again) = name is not null && (value.Type.IsOptional || value.Type.IsNullable) ? this.Named(name, value) : isStill ? (value, value) : this.Bound(value);
    var test = value.Type.IsOptional ? Not(new IrIsNone(first))
      : value.Type.IsNullable ? Not(new IrIsNull(first))
      : name is null && (value.Type.IsStruct || value.Type.IsView) ? null
      : throw new UnsupportedException(pattern, name is null ? $"a property pattern on {value.Type}" : $"a pattern that names a value of the type {value.Type}, which is never missing");
    if (value.Type.IsOptional)
      again = Held(again);

    foreach (var member in members) {
      var next = this.MemberTest(member.Pattern, this.MemberOf(test is null ? first : again, NameOf(member)), NameOf(member));
      test = test is null ? next : new IrBinary(IrBinaryOp.LogicalAnd, test, next);
    }

    return test ?? throw new UnsupportedException(pattern, "a property pattern every value matches");
  }

  /// <summary>The member a part of a property pattern names; a path of several is refused.</summary>
  private static IdentifierNameSyntax NameOf(SubpatternSyntax member)
    => member.ExpressionColon!.Expression as IdentifierNameSyntax ?? throw new UnsupportedException(member, "a property pattern that names a member of a member");

  /// <summary>Whether a member of the value matches its pattern: a property pattern, <c>null</c>, or one on a scalar.</summary>
  private IrExpr MemberTest(PatternSyntax pattern, IrExpr value, IdentifierNameSyntax name) => pattern switch {
    _ when this.IsPropertyPattern(pattern) => this.PropertyTest(pattern, value),
    ConstantPatternSyntax { Expression: var constant } when IsNull(constant) => Absent(value),
    UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: var constant } } when IsNull(constant) => Not(Absent(value)),
    _ when Tests(pattern) is > 0 and var tests => this.Test(pattern, this.PatternOperand(name, value, tests, [])),
    _ => throw new UnsupportedException(pattern, "a property pattern every value matches")
  };

  /// <summary>A length, a count, a field or a property of a value that is there.</summary>
  private IrExpr MemberOf(IrExpr owner, IdentifierNameSyntax name) {
    var (type, member) = (owner.Type, name.Identifier.Text);
    if (type.IsArray && member == "Length")
      return new IrArrayLength(owner);
    if (type.IsString && member == "Length")
      return Str(IrIntrinsicOp.StrLength, IrType.I32, owner);
    if (type.IsList && member == "Count")
      return new IrCollection(IrCollectionOp.ListCount, IrType.I32, [owner]);
    if (type.IsView && member is "Length" or "IsEmpty") {
      IrExpr length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [owner]);
      return member == "Length" ? length : new IrBinary(IrBinaryOp.Equal, length, new IrConst(IrType.I32, 0));
    }

    var symbol = model.GetSymbolInfo(name).Symbol!;
    if (type.IsObject && this.AccessedProperty(symbol, name) is { Getter: { } getter } computed)
      return this.Site(new IrMethodCall(computed.Type, getter, owner, []) { Kind = this.CallKind(name, getter) }, name);

    return (type.IsObject || type.IsStruct) && this.AccessedField(symbol, name) is { } field
      ? new IrFieldLoad(owner, field)
      : throw new UnsupportedException(name, $"{symbol.ContainingType.Name}.{member} in a property pattern");
  }

  /// <summary>Whether reading a value again does nothing and gives the same: a variable, a field of one, a static field.</summary>
  private static bool IsPlace(IrExpr value) => value switch {
    IrLocalRef or IrGlobalRef => true,
    IrFieldLoad field => IsPlace(field.Target),
    _ => false
  };

}
