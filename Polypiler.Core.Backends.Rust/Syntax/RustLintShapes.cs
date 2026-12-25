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
/// value itself (<c>needless_borrow</c>), a vector copied twice once, and a copy of a slice borrowed for a call as the
/// slice (<c>unnecessary_to_owned</c>).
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
    RsIf { Condition: not RsLetCondition, Else: RsIf { Condition: not RsLetCondition } next } choice when RustPrinter.Print(new RsBlockExpression(choice.Then)) == RustPrinter.Print(new RsBlockExpression(next.Then))
      => choice with { Condition = new RsBinary(Operand(choice.Condition), "||", Operand(next.Condition)) { Type = choice.Condition.Type }, Else = next.Else },
    RsBlock block when block.Statements.Any(IsEmptyIf) => block with { Statements = [.. block.Statements.SelectMany(WithoutEmptyIf)] },
    RsExpressionStatement { Expression: RsReference { Operand: var operand } } => new RsExpressionStatement(operand),
    // `&mut x.fill(0);` is read as a reference to what fill gives: as a statement, the call itself.
    RsExpressionStatement { Expression: RsMethodCall { Receiver: RsReference { Operand: var receiver } } call } => new RsExpressionStatement(call with { Receiver = receiver }),
    RsMethodCall { Name: "to_vec" or "len" } call when Borrowed(call.Receiver) is { } operand => call with { Receiver = operand },
    RsMethodCall { Name: "to_vec", Arguments.Count: 0, Receiver: RsMethodCall { Name: "to_vec", Arguments.Count: 0 } inner } => inner,
    RsCall call when call.Arguments.Any(IsBorrowedSliceCopy) => call with { Arguments = [.. call.Arguments.Select(argument => IsBorrowedSliceCopy(argument) ? Sliced(argument) : argument)] },
    _ => node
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
    => argument is RsReference { Mutable: false, Operand: RsMethodCall { Name: "to_vec", Arguments.Count: 0, Receiver: RsIndex { Index: RsRange or RsCall { Callee: RsPath { Name: "ply_range" } } } } };

  private static RsExpression Sliced(RsExpression argument) {
    var reference = (RsReference)argument;
    return reference with { Operand = ((RsMethodCall)reference.Operand).Receiver };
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
