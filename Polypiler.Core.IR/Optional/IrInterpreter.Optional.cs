namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// The value of an optional value that holds none, of one of the missing values (#2029). One that
  /// holds a value is that value itself. It crosses the boundary as <see langword="null"/>.
  /// </summary>
  private sealed class Absent {

    private static readonly Absent _undefined = new(IrMissing.Undefined);

    private static readonly Absent _empty = new(IrMissing.Empty);

    /// <summary>The missing value every optional type of one missing value had before #2029: <c>null</c>.</summary>
    public static Absent Value { get; } = new(IrMissing.Null);

    private Absent(IrMissing missing) => this.Missing = missing;

    /// <summary>Which missing value it is.</summary>
    public IrMissing Missing { get; }

    /// <summary>The default of an optional type, and what <see langword="null"/> from the host is of it: its first missing value.</summary>
    public static Absent Default(IrType type) => Of(IrMissings.First(type.Missing));

    /// <summary>The value of a missing value.</summary>
    public static Absent Of(IrMissing missing) => missing switch {
      IrMissing.Undefined => _undefined,
      IrMissing.Empty => _empty,
      _ => Value
    };

  }

  /// <summary>An optional value taken across the boundary: <see langword="null"/> is none, anything else a value of the underlying type.</summary>
  private static object? AcceptedOptional(IrType type, object? value) => value is null ? Absent.Default(type) : Accepted(type.Underlying!, value);

  /// <summary>An optional value given back across the boundary: none as <see langword="null"/>.</summary>
  private static object? OptionalToHost(IrType type, object value) => value is Absent ? null : ToHost(type.Underlying!, value);

  private sealed partial class Machine {

    /// <summary>The nodes of optional values and of tests for <c>null</c>.</summary>
    private object Optional(IrExpr expression, Frame frame) {
      switch (expression) {
        case IrNone none:
          return Absent.Of(none.Missing);
        case IrSome some:
          return this.Evaluate(some.Value, frame);
        case IrIsNone test:
          return this.Evaluate(test.Value, frame) is Absent absent && (test.Missing == IrMissing.None || (test.Missing & absent.Missing) != 0);
        case IrUnwrap unwrap:
          var held = this.Evaluate(unwrap.Value, frame);
          return held is Absent ? throw new IrTrapException(IrTrap.MissingValue) : held;
        case IrCoalesce coalesce:
          var value = this.Evaluate(coalesce.Value, frame);
          return value is Absent ? this.Evaluate(coalesce.Fallback, frame) : value;
        case IrIsNull test:
          return this.Evaluate(test.Value, frame) is NullReference;
        default:
          var bind = (IrBind)expression;
          var bound = this.Evaluate(bind.Value, frame);
          frame.Set(bind.Local, bound);
          return Copied(bound);
      }
    }

  }

}
