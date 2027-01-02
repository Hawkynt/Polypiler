using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Rust.Passes;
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
/// slice (<c>unnecessary_to_owned</c>) unless the call may write what was copied, the minimum of a type's largest value and anything as that thing, the maximum of
/// an unsigned type's zero too (<c>unnecessary_min_or_max</c>), a slice dereferenced for a view as the reference to it
/// (<c>explicit_auto_deref</c>), a slice copied to be appended, an array copied to be joined and a list of elements copied to be
/// lent as they are (<c>unnecessary_to_owned</c>, <c>needless_borrow</c>, #4814), a choice by the comparison of two integer literals as the
/// branch it takes (<c>eq_op</c>, #4814), and <c>if x.is_none() { return None; }</c> as <c>x?;</c>, of a place <c>x.as_ref()?;</c> (<c>question_mark</c>).
/// </summary>
public static class RustLintShapes {

  /// <summary>Every function of a file in the shapes clippy accepts.</summary>
  /// <param name="file">The file.</param>
  /// <returns>The file.</returns>
  public static RsFile Run(RsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var wrapped = false;
    var shaped = RustSyntaxRewriter.Rewrite(file, node => {
      var shape = Shape(node);
      wrapped |= shape is RsParenthesized && node is not RsParenthesized;
      return shape;
    });
    return wrapped ? RustTargetPasses.Unparenthesized(shaped) : shaped;
  }

  private static RsNode Shape(RsNode node) => node switch {
    RsMethodCall { Name: "min" or "max", Receiver: RsLiteral left, Arguments: [RsLiteral right] } call when Folded(call.Name, left, right) is { } folded => folded with { Type = call.Type },
    RsMethodCall { Name: "min" or "max", Receiver: RsLiteral bound, Arguments: [var other] } call when IsTypeBound(call.Name, bound) && other is not RsLiteral and not RsIf
      => RustEmitter.Precedence(other) >= 15 ? other : new RsParenthesized(other) { Type = call.Type },
    RsCall { Callee: RsPath { Name: "ply_view" or "ply_view_from" }, Arguments: [RsUnary { Operator: "*", Operand: RsCall { Callee: RsPath { Name: "ply_non_null" } } source }, ..] } view
      => view with { Arguments = [source, .. view.Arguments.Skip(1)] },
    RsIf { Condition: not RsLetCondition, Else: RsIf { Condition: not RsLetCondition } next } choice when RustPrinter.Print(new RsBlockExpression(choice.Then)) == RustPrinter.Print(new RsBlockExpression(next.Then))
      => choice with { Condition = new RsBinary(Operand(choice.Condition), "||", Operand(next.Condition)) { Type = choice.Condition.Type }, Else = next.Else },
    RsIf choice when Taken(choice) is { } taken => RustEmitter.Precedence(taken) >= 15 ? taken : new RsParenthesized(taken) { Type = choice.Type },
    RsBlock block when block.Statements.Any(IsEmptyIf) => block with { Statements = [.. block.Statements.SelectMany(WithoutEmptyIf)] },
    RsExpressionStatement { Expression: RsReference { Operand: var operand } } => new RsExpressionStatement(operand),
    RsExpressionStatement { Expression: RsIf { Condition: RsMethodCall { Name: "is_none", Arguments: [], Receiver: var tested }, Else: null, Then: var then } } when ReturnsNone(then)
      => new RsExpressionStatement(new RsTry(IsOwnOption(tested) ? tested : new RsMethodCall(tested, "as_ref", []))),
    // `&mut x.fill(0);` is read as a reference to what fill gives: as a statement, the call itself.
    RsExpressionStatement { Expression: RsMethodCall { Receiver: RsReference { Operand: var receiver } } call } => new RsExpressionStatement(call with { Receiver = receiver }),
    RsMethodCall { Name: "to_vec" or "len" } call when Borrowed(call.Receiver) is { } operand => call with { Receiver = operand },
    RsMethodCall { Name: "to_vec", Arguments.Count: 0, Receiver: RsMethodCall { Name: "to_vec", Arguments.Count: 0 } inner } => inner,
    RsMethodCall { Name: "extend_from_slice", Arguments: [var appended] } append when IsSliceOfAnother(append.Receiver, appended) => append with { Arguments = [Sliced(appended)] },
    RsMethodCall { Name: "join", Arguments: [var separator] } join when Joined(join.Receiver) is { } parts && !MayWrite(separator, Names(parts), false) => join with { Receiver = parts },
    RsCall { Callee: not RsPath { Name: "Some" } } call when call.Arguments.Any(argument => IsNeedlessCopy(call, argument)) => call with { Arguments = [.. call.Arguments.Select(argument => IsNeedlessCopy(call, argument) ? Sliced(argument) : argument)] },
    _ => node
  };

  /// <summary>Whether a block does nothing but <c>return None</c>.</summary>
  private static bool ReturnsNone(RsBlock block) => block switch {
    { Statements: [RsExpressionStatement { Expression: RsReturn { Value: RsPath { Name: "None" } } }], Tail: null } => true,
    { Statements: [], Tail: RsReturn { Value: RsPath { Name: "None" } } } => true,
    _ => false
  };

  /// <summary>
  /// Whether an expression makes an option of its own, which <c>?</c> takes: a call of a function of the module, a clone,
  /// a checked operation. A place, the guard of a cell and what a helper lends are asked by reference.
  /// </summary>
  private static bool IsOwnOption(RsExpression tested)
    => tested is RsCall { Callee: RsPath { Name: var name } } && !name.StartsWith("ply_", StringComparison.Ordinal)
      || tested is RsMethodCall { Name: "clone" or "get" or "checked_add" or "checked_sub" or "checked_mul" };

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

  /// <summary>
  /// Whether an argument is the borrowed copy of a slice the call can take instead: no other argument lends what was
  /// copied to be written.
  /// </summary>
  private static bool IsNeedlessCopy(RsCall call, RsExpression argument) {
    if (Copied(argument) is not { } slice)
      return false;

    // The elements are values of their own: nothing the call writes reaches them.
    if (slice is RsArray)
      return true;

    var names = Names(Source(slice));
    return !call.Arguments.Any(other => !ReferenceEquals(other, argument) && MayWrite(other, names, false));
  }

  /// <summary>Whether what is appended is the borrowed copy of a slice of something the target does not name: a vector cannot be written while a slice of it is lent.</summary>
  private static bool IsSliceOfAnother(RsExpression target, RsExpression appended)
    => Copied(appended) is { } slice && (slice is RsArray || !Names(target).Overlaps(Names(Source(slice))));

  /// <summary>The array a slice or a view is a part of.</summary>
  private static RsExpression Source(RsExpression slice) => slice is RsIndex index ? index.Target : ((RsCall)slice).Arguments[0];

  /// <summary>The variables and functions an expression names.</summary>
  private static HashSet<string> Names(RsExpression expression)
    => RustSyntaxRewriter.DescendantsAndSelf(expression).OfType<RsPath>().Select(path => path.Name).ToHashSet(StringComparer.Ordinal);

  /// <summary>The array whose copy <c>join</c> is called on, <c>x</c> of <c>(&amp;x.to_vec())</c> or <c>x.to_vec()</c>; <see langword="null"/> for any other receiver.</summary>
  private static RsExpression? Joined(RsExpression receiver)
    => (Borrowed(receiver) ?? receiver) is RsMethodCall { Name: "to_vec", Arguments.Count: 0 } copy ? copy.Receiver : null;

  /// <summary>
  /// The branch a choice by the comparison of two integer literals of one type takes (#4814); <see langword="null"/> where
  /// a branch has statements or calls a function, or the one taken names nothing that gives it its type.
  /// </summary>
  private static RsExpression? Taken(RsIf choice) {
    if (choice is not {
      Condition: RsBinary { Left: RsLiteral left, Right: RsLiteral right } condition,
      Then: { Statements.Count: 0, Tail: { } then },
      Else: RsBlockExpression { Block: { Statements.Count: 0, Tail: { } otherwise } }
    } || Compared(left, condition.Operator, right) is not { } holds)
      return null;

    var taken = holds ? then : otherwise;
    return Names(taken).Count > 0 && !CallsAFunction(then) && !CallsAFunction(otherwise) ? taken : null;
  }

  /// <summary>Whether an expression calls a function, which the crate may have for that call alone.</summary>
  private static bool CallsAFunction(RsExpression expression) => RustSyntaxRewriter.DescendantsAndSelf(expression).Any(node => node is RsCall);

  /// <summary>What the comparison of two integer literals of one type gives; <see langword="null"/> for other literals and operators.</summary>
  private static bool? Compared(RsLiteral left, string comparison, RsLiteral right) {
    if (Signed(left.Text) is not ( { } a, var suffix) || Signed(right.Text) is not ( { } b, var other) || suffix.Length > 0 && other.Length > 0 && other != suffix)
      return null;
    return comparison switch {
      "<" => a < b,
      "<=" => a <= b,
      ">" => a > b,
      ">=" => a >= b,
      "==" => a == b,
      "!=" => a != b,
      _ => null
    };
  }

  /// <summary>The value and the type suffix of a decimal integer literal that may have a sign, <c>-2i32</c>.</summary>
  private static (BigInteger? Value, string Suffix) Signed(string text) {
    if (!text.StartsWith('-'))
      return Integer(text);
    var (value, suffix) = Integer(text[1..]);
    return (-value, suffix);
  }

  /// <summary>
  /// Whether an argument hands one of some variables on so that it may be written: borrowed exclusively, or named as it
  /// is, which hands an exclusive reference on; a shared borrow and a length only read it.
  /// </summary>
  private static bool MayWrite(RsNode node, IReadOnlySet<string> names, bool shared) => node switch {
    RsPath path => !shared && names.Contains(path.Name),
    RsMethodCall { Name: "len", Receiver: RsPath } => false,
    RsReference reference => MayWrite(reference.Operand, names, !reference.Mutable),
    _ => RustSyntaxRewriter.Children(node).Any(child => MayWrite(child, names, shared))
  };

  /// <summary>
  /// The slice a borrowed copy was made of, <c>x[range]</c>, a view or a list of elements in <c>&amp;x[range].to_vec()</c>, also in
  /// <c>Some</c>; <see langword="null"/> for any other argument.
  /// </summary>
  private static RsExpression? Copied(RsExpression argument) => argument switch {
    RsCall { Callee: RsPath { Name: "Some" }, Arguments: [RsReference inner] } => Copied(inner),
    RsReference {
      Mutable: false, Operand: RsMethodCall {
        Name: "to_vec", Arguments.Count: 0,
        Receiver: RsIndex { Index: RsRange or RsCall { Callee: RsPath { Name: "ply_range" } } } or RsCall { Callee: RsPath { Name: "ply_view" or "ply_view_from" } } or RsArray { Count: null }
      } copy
    } => copy.Receiver,
    _ => null
  };

  /// <summary>The slice a borrowed copy was made of: <c>&amp;x[range]</c> borrowed again, a view, which is a slice, as it is.</summary>
  private static RsExpression Sliced(RsExpression argument) {
    if (argument is RsCall option)
      return option with { Arguments = [Sliced(option.Arguments[0])] };

    var receiver = Copied(argument)!;
    return receiver is RsCall ? receiver : ((RsReference)argument) with { Operand = receiver };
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
