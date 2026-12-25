using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Rust.Printing;

namespace Polypiler.Core.Backends.Rust.Syntax;

/// <summary>
/// The shapes of the finished tree clippy warns about that the statement-by-statement translation writes (#2897), each
/// written as a Rust developer writes it with the same meaning: the minimum or the maximum of two integer literals as
/// the one it is (<c>unnecessary_min_or_max</c>), an <c>else if</c> whose block is the block before it joined to that
/// one's condition by <c>||</c>, which evaluates the conditions as the chain did (<c>if_same_then_else</c>), an empty
/// <c>if</c> as the call of its condition, or nothing where it does nothing (<c>needless_if</c>), a reference made and dropped as a statement as the expression
/// it refers to (<c>unused_must_use</c>, <c>no_effect</c>), a method called through a reference made for it on the
/// value itself (<c>needless_borrow</c>), a vector copied twice once, and a copy of a slice or a view borrowed for a call as the
/// slice (<c>unnecessary_to_owned</c>), the minimum of a type's largest value and anything as that thing, the maximum of
/// an unsigned type's zero too (<c>unnecessary_min_or_max</c>), a slice dereferenced for a view as the reference to it
/// (<c>explicit_auto_deref</c>), and <c>if x.is_none() { return None; }</c> as <c>x?;</c>, of a place <c>x.as_ref()?;</c> (<c>question_mark</c>).
/// </summary>
public static class RustLintShapes {

  /// <summary>Every function of a file in the shapes clippy accepts.</summary>
  /// <param name="file">The file.</param>
  /// <returns>The file.</returns>
  public static RsFile Run(RsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return RustSyntaxRewriter.Rewrite(file, Shape);
  }

  private static RsNode Shape(RsNode node) => node switch {
    RsMethodCall { Name: "min" or "max", Receiver: RsLiteral left, Arguments: [RsLiteral right] } call when Folded(call.Name, left, right) is { } folded => folded with { Type = call.Type },
    RsMethodCall { Name: "min" or "max", Receiver: RsLiteral bound, Arguments: [var other] } call when IsTypeBound(call.Name, bound) => other,
    RsCall { Callee: RsPath { Name: "ply_view" or "ply_view_from" }, Arguments: [RsUnary { Operator: "*", Operand: RsCall { Callee: RsPath { Name: "ply_non_null" } } source }, ..] } view
      => view with { Arguments = [source, .. view.Arguments.Skip(1)] },
    RsIf { Condition: not RsLetCondition, Else: RsIf { Condition: not RsLetCondition } next } choice when RustPrinter.Print(new RsBlockExpression(choice.Then)) == RustPrinter.Print(new RsBlockExpression(next.Then))
      => choice with { Condition = new RsBinary(Operand(choice.Condition), "||", Operand(next.Condition)) { Type = choice.Condition.Type }, Else = next.Else },
    RsBlock block when block.Statements.Any(IsEmptyIf) => block with { Statements = [.. block.Statements.SelectMany(WithoutEmptyIf)] },
    RsExpressionStatement { Expression: RsReference { Operand: var operand } } => new RsExpressionStatement(operand),
    RsExpressionStatement { Expression: RsIf { Condition: RsMethodCall { Name: "is_none", Arguments: [], Receiver: var tested }, Else: null, Then: var then } } when ReturnsNone(then)
      => new RsExpressionStatement(new RsTry(tested is RsCall or RsMethodCall ? tested : new RsMethodCall(tested, "as_ref", []))),
    // `&mut x.fill(0);` is read as a reference to what fill gives: as a statement, the call itself.
    RsExpressionStatement { Expression: RsMethodCall { Receiver: RsReference { Operand: var receiver } } call } => new RsExpressionStatement(call with { Receiver = receiver }),
    RsMethodCall { Name: "to_vec" or "len" } call when Borrowed(call.Receiver) is { } operand => call with { Receiver = operand },
    RsMethodCall { Name: "to_vec", Arguments.Count: 0, Receiver: RsMethodCall { Name: "to_vec", Arguments.Count: 0 } inner } => inner,
    RsCall call when call.Arguments.Any(IsBorrowedSliceCopy) => call with { Arguments = [.. call.Arguments.Select(argument => IsBorrowedSliceCopy(argument) ? Sliced(argument) : argument)] },
    _ => node
  };

  /// <summary>Whether a block does nothing but <c>return None</c>.</summary>
  private static bool ReturnsNone(RsBlock block) => block switch {
    { Statements: [RsExpressionStatement { Expression: RsReturn { Value: RsPath { Name: "None" } } }], Tail: null } => true,
    { Statements: [], Tail: RsReturn { Value: RsPath { Name: "None" } } } => true,
    _ => false
  };

  /// <summary>An <c>if</c> with nothing in it and no <c>else</c> whose condition is a call or does nothing.</summary>
  private static bool IsEmptyIf(RsStatement statement)
    => statement is RsExpressionStatement { Expression: RsIf { Condition: not RsLetCondition and var condition, Else: null, Then: { Statements.Count: 0, Tail: null } } }
      && (condition is RsCall or RsMethodCall || IsPure(condition));

  /// <summary>A statement, an empty <c>if</c> as the call of its condition, or nothing where the condition does nothing.</summary>
  private static RsStatement[] WithoutEmptyIf(RsStatement statement)
    => !IsEmptyIf(statement) ? [statement]
      : ((RsIf)((RsExpressionStatement)statement).Expression).Condition is var condition && IsPure(condition) ? [] : [new RsExpressionStatement(condition)];

  /// <summary>Whether an expression neither calls, assigns nor traps: paths and literals compared and joined by the operators of truth values.</summary>
  private static bool IsPure(RsExpression expression)
    => RustSyntaxRewriter.DescendantsAndSelf(expression).All(node => node is RsPath or RsLiteral or RsUnary { Operator: "!" } or RsParenthesized
      or RsBinary { Operator: "==" or "!=" or "<" or ">" or "<=" or ">=" or "&&" or "||" });

  /// <summary>What a shared reference made for a receiver refers to, <c>(&amp;x)</c> as <c>x</c>; <see langword="null"/> for any other receiver.</summary>
  private static RsExpression? Borrowed(RsExpression receiver) => receiver switch {
    RsReference { Mutable: false } reference => reference.Operand,
    RsParenthesized { Inner: RsReference { Mutable: false } reference } => reference.Operand,
    _ => null
  };

  /// <summary><c>&amp;x[range].to_vec()</c>: a copy of a slice of a range, made to be borrowed.</summary>
  private static bool IsBorrowedSliceCopy(RsExpression argument)
    => argument is RsReference { Mutable: false, Operand: RsMethodCall { Name: "to_vec", Arguments.Count: 0, Receiver: RsIndex { Index: RsRange or RsCall { Callee: RsPath { Name: "ply_range" } } } or RsCall { Callee: RsPath { Name: "ply_view" or "ply_view_from" } } } };

  /// <summary>The slice a borrowed copy was made of: <c>&amp;x[range]</c> borrowed again, a view, which is a slice, as it is.</summary>
  private static RsExpression Sliced(RsExpression argument) {
    var reference = (RsReference)argument;
    var receiver = ((RsMethodCall)reference.Operand).Receiver;
    return receiver is RsCall ? receiver : reference with { Operand = receiver };
  }

  /// <summary>
  /// Whether a literal is the largest value of its type taken as a minimum, or the smallest one as a maximum, which leaves
  /// the other operand as it is; a literal without a suffix has no type of its own.
  /// </summary>
  private static bool IsTypeBound(string name, RsLiteral bound) {
    if (Integer(bound.Text) is not ( { } value, var suffix) || suffix.Length == 0)
      return false;
    var bits = suffix[1..] switch { "8" => 8, "16" => 16, "32" => 32, "64" => 64, "128" => 128, _ => 64 };
    var signed = suffix[0] == 'i';
    return name == "min" ? value == (BigInteger.One << (signed ? bits - 1 : bits)) - 1 : !signed && value.IsZero;
  }

  /// <summary>A condition as an operand of <c>||</c>: in parentheses where it binds looser.</summary>
  private static RsExpression Operand(RsExpression condition)
    => condition is RsBinary { Operator: not "||" } binary && RustPrinter.Precedence(binary.Operator) <= RustPrinter.Precedence("||") ? new RsParenthesized(condition) { Type = condition.Type } : condition;

  /// <summary>The literal the minimum or the maximum of two non-negative integer literals is, written with the receiver's suffix.</summary>
  private static RsLiteral? Folded(string name, RsLiteral left, RsLiteral right) {
    if (Integer(left.Text) is not ( { } a, var suffix) || Integer(right.Text) is not ( { } b, var other) || suffix.Length > 0 && other.Length > 0 && other != suffix)
      return null;
    var chosen = name == "max" ? BigInteger.Max(a, b) : BigInteger.Min(a, b);
    return new RsLiteral(chosen.ToString(CultureInfo.InvariantCulture) + (suffix.Length > 0 ? suffix : other));
  }

  /// <summary>The value and the type suffix of a decimal integer literal without a sign, <c>2i32</c>; <see langword="null"/> for any other text.</summary>
  private static (BigInteger? Value, string Suffix) Integer(string text) {
    var digits = text.TakeWhile(char.IsAsciiDigit).Count();
    var suffix = text[digits..];
    return digits > 0 && suffix is "" or "i8" or "i16" or "i32" or "i64" or "i128" or "isize" or "u8" or "u16" or "u32" or "u64" or "u128" or "usize"
      ? (BigInteger.Parse(text[..digits], CultureInfo.InvariantCulture), suffix)
      : (null, "");
  }

}
