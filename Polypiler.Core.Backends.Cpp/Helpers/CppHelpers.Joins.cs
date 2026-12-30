namespace Polypiler.Core.Backends.Cpp;

/// <summary>Arrays put together to a new one (#4334).</summary>
internal static partial class CppHelpers {

  public const string Join = "ply_join";

  private static HelperSpec JoinSpec => new("""
    template <typename T, typename... Parts>
    std::vector<T> ply_join(const Parts&... parts) {
      std::vector<T> joined((parts.size() + ...));
      auto end = joined.begin();
      ((end = std::copy(parts.begin(), parts.end(), end)), ...);
      return joined;
    }
    """, ["<algorithm>", "<vector>"]);

}
