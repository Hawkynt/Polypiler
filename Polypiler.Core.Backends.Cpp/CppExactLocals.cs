using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The <c>i64</c> variables <see cref="FloatCounters"/> made of floats, by the functions that have them. It follows the
/// statements and takes a variable alone whose every value is a whole number inside <c>±2^53</c>; the type does not say
/// so, but what looks for whole numbers behind it has to know: the variable read as a float is one.
/// </summary>
internal sealed class CppExactLocals {

  private static readonly IReadOnlySet<IrLocal> _noLocals = new HashSet<IrLocal>();

  /// <summary>No variables.</summary>
  public static readonly CppExactLocals None = new([]);

  private readonly Dictionary<string, HashSet<IrLocal>> _locals;

  private CppExactLocals(Dictionary<string, HashSet<IrLocal>> locals) => this._locals = locals;

  /// <summary>The variables the pass made, whose functions have them behind it alone.</summary>
  /// <param name="before">The module in front of <see cref="FloatCounters"/>.</param>
  /// <param name="after">The module behind it, with the same functions.</param>
  public static CppExactLocals Of(IrModule before, IrModule after) {
    ArgumentNullException.ThrowIfNull(before);
    ArgumentNullException.ThrowIfNull(after);
    return ReferenceEquals(before, after) ? None : new(before.Functions.Zip(after.Functions).Where(pair => !ReferenceEquals(pair.First, pair.Second))
      .ToDictionary(pair => pair.Second.Name, pair => pair.Second.Locals.Where(local => local.Type == IrType.I64).Except(pair.First.Locals).ToHashSet(), StringComparer.Ordinal));
  }

  /// <summary>Those of a function.</summary>
  /// <param name="function">The name of the function.</param>
  public IReadOnlySet<IrLocal> In(string function) => this._locals.TryGetValue(function, out var locals) ? locals : _noLocals;

}
