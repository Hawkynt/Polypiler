namespace Polypiler.Core.Backends.Cpp;

/// <summary>A value that ends with the expression, as the place a function writes into (#4695).</summary>
internal static partial class CppHelpers {

  /// <summary>Names a new value for the rest of the expression, so that a view a function returns of it can be read there.</summary>
  public const string Kept = "ply_kept";

  // The cast: from C++23 on, the name of an rvalue reference that is returned is an rvalue.
  private static HelperSpec KeptSpec => new("""
    // A new value as one a function may write: it lasts as long as the expression it stands in.
    template <typename T>
    T& ply_kept(T&& value) {
      return static_cast<T&>(value);
    }
    """, []);

}
