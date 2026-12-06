using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// No value, of an optional type <c>T?</c>.
/// <para>
/// The IR states the meaning of optional values once, here, for every node and every implementation:
/// an optional value holds a value of its underlying type or none, and nothing else happens to it on
/// its own. Lifting is no part of the type - C#'s lifted <c>null + 1</c> and JavaScript's coerced
/// <c>null + 1</c> differ - so a frontend writes the lifted operation out with <see cref="IrIsNone"/>,
/// <see cref="IrUnwrap"/>, <see cref="IrSome"/> and <see cref="IrNone"/>, and no backend has to know
/// either language's rule.
/// </para>
/// </summary>
/// <param name="Type">The optional type it is a value of.</param>
public sealed record IrNone(IrType Type) : IrExpr(Type) {

  /// <summary>
  /// Which missing value it is, one of the <see cref="IrType.Missing"/> of its type (#2029): the
  /// first of them unless it is set, so that an optional of one missing value has that one.
  /// </summary>
  public IrMissing Missing { get; init; } = IrMissings.First(Type.Missing);

}

/// <summary>A value as an optional value that holds it.</summary>
/// <param name="Value">The value, of a type an optional type holds.</param>
/// <param name="Missing">The missing values of the optional type it is a value of (#2029): <see cref="IrMissing.Null"/> unless the type holds others.</param>
public sealed record IrSome(IrExpr Value, IrMissing Missing = IrMissing.Null) : IrExpr(IrType.Optional(Value.Type, Missing));

/// <summary>Whether an optional value holds none.</summary>
/// <param name="Value">The optional value, evaluated once.</param>
public sealed record IrIsNone(IrExpr Value) : IrExpr(IrType.Bool) {

  /// <summary>
  /// The missing values it tests for, some of the <see cref="IrType.Missing"/> of the value's type
  /// (#2029); <see cref="IrMissing.None"/>, the default, tests for any of them, as <c>== null</c> does.
  /// </summary>
  public IrMissing Missing { get; init; }

}

/// <summary>
/// The value an optional value holds. It traps with <see cref="IrTrap.MissingValue"/> when it holds
/// none, as C#'s <c>Nullable&lt;T&gt;.Value</c> throws.
/// </summary>
/// <param name="Value">The optional value, evaluated once.</param>
public sealed record IrUnwrap(IrExpr Value) : IrExpr(Value.Type.Underlying ?? IrType.Void) {

  /// <summary>
  /// Whether the frontend has tested the value first, so that it holds one wherever this node is
  /// evaluated - an operand of a lifted operation. A backend may then read the value without the
  /// test; the meaning is the same, because the trap cannot happen.
  /// </summary>
  public bool IsTested { get; init; }

}

/// <summary>
/// The value an optional value holds, or the fallback when it holds none: C#'s and JavaScript's
/// <c>??</c>. The optional value is evaluated once, first; the fallback only when it holds none.
/// </summary>
/// <param name="Value">The optional value.</param>
/// <param name="Fallback">
/// The value in its place: of the underlying type, which makes the node a value of that type, or of
/// the optional type itself, which keeps it optional.
/// </param>
public sealed record IrCoalesce(IrExpr Value, IrExpr Fallback) : IrExpr(Fallback.Type);

/// <summary>Whether a reference - to an object or to an array - is <c>null</c>.</summary>
/// <param name="Value">The reference, evaluated once.</param>
public sealed record IrIsNull(IrExpr Value) : IrExpr(IrType.Bool);

/// <summary>
/// An assignment as an expression: the value is evaluated, assigned to a local in scope and is the
/// value of the node. It is how a frontend evaluates an operand once that it reads twice - the
/// receiver of <c>?.</c>, an operand of a lifted operator - and how C#'s <c>x ??= v</c> yields its value.
/// </summary>
/// <param name="Local">The local assigned; never the receiver of a method.</param>
/// <param name="Value">The value, of the local's type.</param>
public sealed record IrBind(IrLocal Local, IrExpr Value) : IrExpr(Local.Type);

/// <summary>How the JavaScript absent value of an exported function's result is spelled.</summary>
public enum IrAbsent {

  /// <summary><c>null</c>: what C# has, and what a JavaScript source that returns <c>null</c> spells.</summary>
  Null,

  /// <summary><c>undefined</c>: what a JavaScript function that ends without a value, or <c>return;</c>, gives.</summary>
  Undefined

}

/// <summary>
/// The missing values an optional type may hold besides its value (#2029): the <c>null</c> of C# and
/// of JavaScript, JavaScript's <c>undefined</c> and Visual Basic's <c>Empty</c>. An optional type holds
/// one or more of them; the one every frontend makes today is <see cref="Null"/>.
/// </summary>
[System.Flags]
public enum IrMissing {

  /// <summary>No missing value: on a test for none, any of the type's.</summary>
  None = 0,

  /// <summary><c>null</c>, C#'s and Python's <c>None</c> among them: the absent value every target has.</summary>
  Null = 1,

  /// <summary>JavaScript's <c>undefined</c>.</summary>
  Undefined = 2,

  /// <summary>Visual Basic's <c>Empty</c>.</summary>
  Empty = 4

}

/// <summary>The sets of <see cref="IrMissing"/> values.</summary>
public static class IrMissings {

  /// <summary>Every missing value.</summary>
  public const IrMissing All = IrMissing.Null | IrMissing.Undefined | IrMissing.Empty;

  /// <summary>The first missing value of a set, in the order of <see cref="IrMissing"/>; <see cref="IrMissing.Null"/> for an empty set.</summary>
  /// <param name="set">The set.</param>
  /// <returns>One missing value.</returns>
  public static IrMissing First(IrMissing set) => set == IrMissing.None ? IrMissing.Null : set & (IrMissing)(-(int)set);

  /// <summary>Whether a set holds exactly one missing value.</summary>
  /// <param name="set">The set.</param>
  /// <returns>Whether it is one.</returns>
  public static bool IsSingle(IrMissing set) => set != IrMissing.None && (set & (set - 1)) == IrMissing.None;

  /// <summary>Whether a value is a set of missing values that exist: none outside <see cref="All"/>.</summary>
  /// <param name="set">The set.</param>
  /// <returns>Whether it is one.</returns>
  public static bool IsDefined(IrMissing set) => (set & ~All) == IrMissing.None;

  /// <summary>The set as the IR writes it: its members in order, lower case, joined by <c>|</c>.</summary>
  /// <param name="set">A set that is not empty.</param>
  /// <returns>The text, for example <c>null|undefined</c>.</returns>
  public static string Spell(IrMissing set)
    => string.Join("|", new[] { IrMissing.Null, IrMissing.Undefined, IrMissing.Empty }.Where(member => (set & member) != 0).Select(member => member.ToString().ToLowerInvariant()));

}
