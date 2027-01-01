using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// The trap class of the exception a Ruby method raised, from the table of #733: the exact class name,
/// never a superclass, picks the row; every other class is <c>other:&lt;class name&gt;</c>, so
/// <c>NoMethodError</c> on <c>nil</c> is <c>other:NoMethodError</c>. The native name is the class name.
/// The generated driver applies the same table in Ruby (<see cref="Script"/>).
/// </summary>
public static class RubyTraps {

  /// <summary>The exception classes with a trap class of their own.</summary>
  public static IReadOnlyDictionary<string, TrapKind> Table { get; } = new Dictionary<string, TrapKind>(StringComparer.Ordinal) {
    ["ZeroDivisionError"] = TrapKind.DivideByZero,
    ["IndexError"] = TrapKind.Bounds,
    ["KeyError"] = TrapKind.Bounds,
    ["StopIteration"] = TrapKind.Bounds,
    ["RangeError"] = TrapKind.Overflow,
    ["FloatDomainError"] = TrapKind.Overflow,
    ["ArgumentError"] = TrapKind.InvalidArgument,
    ["TypeError"] = TrapKind.InvalidArgument,
    ["NotImplementedError"] = TrapKind.Unreachable
  };

  /// <summary>The trap class of an exception class.</summary>
  /// <param name="exceptionClassName">The class name, such as <c>ZeroDivisionError</c> or <c>Foo::Error</c>.</param>
  /// <exception cref="ArgumentException">The name is empty or holds white space.</exception>
  public static TrapClass Classify(string exceptionClassName) {
    ArgumentException.ThrowIfNullOrWhiteSpace(exceptionClassName);
    if (exceptionClassName.Any(char.IsWhiteSpace))
      throw new ArgumentException($"'{exceptionClassName}' is no Ruby class name", nameof(exceptionClassName));

    return Table.TryGetValue(exceptionClassName, out var kind) ? new(kind) : new(TrapKind.Other, exceptionClassName);
  }

  /// <summary>The table as the driver declares it: <c>KINDS = { 'ZeroDivisionError' =&gt; 'divide-by-zero', … }.freeze</c>.</summary>
  public static string Script { get; } = "KINDS = { " + string.Join(", ", Table.Select(pair => $"'{pair.Key}' => '{new TrapClass(pair.Value)}'")) + " }.freeze";

}
