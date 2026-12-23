using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>One row of the Java trap table: a JVM exception class, optionally only with one message, and its trap class.</summary>
/// <param name="Class">The simple name of the class; a subclass of it matches too.</param>
/// <param name="Message">The message the row needs, or <see langword="null"/> for any.</param>
/// <param name="Trap">The trap class.</param>
public sealed record JavaTrapRow(string Class, string? Message, TrapKind Trap);

/// <summary>
/// The trap class of a JVM exception, as #713 states it: <c>ArithmeticException</c> with the message
/// <c>/ by zero</c> is a division by zero, with any other message (<c>integer overflow</c>,
/// <c>long overflow</c>) an overflow; <c>ArrayIndexOutOfBoundsException</c>,
/// <c>StringIndexOutOfBoundsException</c> and <c>IndexOutOfBoundsException</c> a bounds trap;
/// <c>NullPointerException</c> null; <c>IllegalArgumentException</c> and
/// <c>NegativeArraySizeException</c> an invalid argument; every other <c>Throwable</c>
/// <c>other:</c> and its simple name. The rows are tried from the top, the first whose class is the
/// exception's or one of its bases wins. The driver runs the JVM with
/// <c>-XX:-OmitStackTraceInFastThrow</c>, so an implicit exception of compiled code keeps its
/// message, and tests the rows in the same order (<see cref="JavaDriverGenerator"/>).
/// </summary>
public static class JavaTraps {

  /// <summary>The rows, in the order they are tried.</summary>
  public static IReadOnlyList<JavaTrapRow> Rows { get; } = [
    new("ArithmeticException", "/ by zero", TrapKind.DivideByZero),
    new("ArithmeticException", null, TrapKind.Overflow),
    new("ArrayIndexOutOfBoundsException", null, TrapKind.Bounds),
    new("StringIndexOutOfBoundsException", null, TrapKind.Bounds),
    new("IndexOutOfBoundsException", null, TrapKind.Bounds),
    new("NullPointerException", null, TrapKind.Null),
    new("IllegalArgumentException", null, TrapKind.InvalidArgument),
    new("NegativeArraySizeException", null, TrapKind.InvalidArgument)
  ];

  /// <summary>
  /// The trap class of an exception: the first row whose class is the exception's or one of its
  /// bases and whose message is the exception's, or <c>other:</c> and the simple name.
  /// </summary>
  /// <param name="hierarchy">The simple names of the exception's class and its bases, the class first.</param>
  /// <param name="message">The message, or <see langword="null"/>.</param>
  /// <returns>The trap class, and the native name the driver reports with it: the simple name of the exception's class.</returns>
  /// <exception cref="ArgumentException">The hierarchy is empty.</exception>
  public static (TrapClass Trap, string NativeName) Classify(IReadOnlyList<string> hierarchy, string? message) {
    ArgumentNullException.ThrowIfNull(hierarchy);
    if (hierarchy.Count == 0)
      throw new ArgumentException("an exception has a class", nameof(hierarchy));

    var row = Rows.FirstOrDefault(candidate => hierarchy.Contains(candidate.Class) && (candidate.Message is null || candidate.Message == message));
    return (row is null ? new(TrapKind.Other, hierarchy[0]) : new(row.Trap), hierarchy[0]);
  }

}
