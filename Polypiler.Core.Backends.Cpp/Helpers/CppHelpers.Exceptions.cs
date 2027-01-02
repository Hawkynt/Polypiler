using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>The library classes of the exceptions the helpers throw, for the modules that tell them apart (#4139).</summary>
internal static partial class CppHelpers {

  /// <summary>An element of a list, which <see cref="ArrayAt"/> is where nobody asks for the class of the exception.</summary>
  public const string ListItem = "ply_item";

  public const string AppendItems = "ply_append_items";

  private static HelperSpec ListItemSpec(HelperSpec element) => element with {
    Code = element.Code.Replace(ArrayAt + "(", ListItem + "(", StringComparison.Ordinal).Replace("ply_throw_index", "ply_throw_item", StringComparison.Ordinal)
  };

  private static HelperSpec AppendItemsSpec => AppendSpec with {
    Code = AppendSpec.Code.Replace(Append + "(", AppendItems + "(", StringComparison.Ordinal).Replace(ArrayAt + "(", ListItem + "(", StringComparison.Ordinal)
  };

  /// <summary>The library class of an exception a helper throws, as .NET throws it.</summary>
  /// <param name="helper">The helper.</param>
  /// <param name="type">The class of <c>std</c>, without its namespace.</param>
  /// <param name="message">The message.</param>
  public static IrClassType Thrown(string helper, string type, string message) => (type, message) switch {
    ("overflow_error", _) => IrExceptionClass.OverflowException,
    ("domain_error", _) => IrExceptionClass.DivideByZeroException,
    ("logic_error", _) => IrExceptionClass.InvalidOperationException,
    ("invalid_argument", "invalid format") => IrExceptionClass.FormatException,
    ("invalid_argument", _) => IrExceptionClass.ArgumentException,
    ("out_of_range", "key not found") => IrExceptionClass.KeyNotFoundException,
    ("out_of_range", "slice out of range" or "number of digits out of range") => IrExceptionClass.ArgumentOutOfRangeException,
    ("out_of_range", _) => helper is ListItem or ListInsert or ListRemoveAt ? IrExceptionClass.ArgumentOutOfRangeException : IrExceptionClass.IndexOutOfRangeException,
    ("runtime_error", "NaN has no sign") => IrExceptionClass.ArithmeticException,
    ("runtime_error", "null reference") => IrExceptionClass.NullReferenceException,
    ("runtime_error", "codec can't encode a character above 255") => IrExceptionClass.IoError,
    _ => throw new ArgumentException($"{helper} throws std::{type}(\"{message}\"), which has no library class.", nameof(type))
  };

}
