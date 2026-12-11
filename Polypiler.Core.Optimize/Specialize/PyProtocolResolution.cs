namespace Polypiler.Core.Optimize.Specialize;

/// <summary>
/// O0063: the protocols of Python's data model resolved statically where the type of the receiver is
/// proven (#780). Subscription, slicing, <c>len</c>, iteration, <c>in</c> and attribute access call the
/// one special method the built-in type or the closed-shape class has, with Python's semantics:
/// negative indices, slices clamped and copied, a list iterated against its current length. The Python
/// frontend does the resolution while it lowers; this entry gives it its number. It is required: it runs
/// at every optimization level, and <c>--disable-opt O0063</c> switches it off, which refuses the first
/// such operation, because the frontend has no dynamic form of it.
/// </summary>
public static class PyProtocolResolution {

  /// <summary>The optimization number.</summary>
  public const string Id = "O0063";

  /// <summary>What the pass does, as <c>--explain-opt</c> names it.</summary>
  public const string Name = "Python protocol resolution";

}
