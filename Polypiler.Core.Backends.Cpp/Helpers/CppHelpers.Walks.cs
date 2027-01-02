namespace Polypiler.Core.Backends.Cpp;

/// <summary>The ranges of the loops whose body may change what they go through (#4932, #4936): iterators of a <c>std::vector</c> end with its first reallocation.</summary>
internal static partial class CppHelpers {

  public const string LiveWalk = "ply_live_walk";

  private static HelperSpec LiveWalkSpec => new("""
    // The elements of a list by their positions, up to the length it has at each step.
    template <typename Items>
    struct PlyLiveWalk {
      struct End {};
      struct Step {
        const Items& items;
        std::size_t at;
        decltype(auto) operator*() const { return items[at]; }
        Step& operator++() { ++at; return *this; }
        bool operator!=(End) const { return at < items.size(); }
      };

      const Items& items;
      Step begin() const { return {items, 0}; }
      End end() const { return {}; }
    };

    template <typename Items>
    PlyLiveWalk<Items> ply_live_walk(const Items& items) { return {items}; }
    """, ["<cstddef>"]);

  public const string CheckedWalk = "ply_checked_walk";

  private static HelperSpec CheckedWalkSpec => new("""
    // The elements of a list by their positions; a step throws once their number is another one than at the start.
    template <typename Items, typename Count>
    struct PlyCheckedWalk {
      struct End {};
      struct Step {
        const PlyCheckedWalk& walk;
        std::size_t at;
        decltype(auto) operator*() const { return walk.items[at]; }
        Step& operator++() {
          if (walk.count() != walk.before)
            throw std::logic_error("collection modified");
          ++at;
          return *this;
        }
        bool operator!=(End) const { return at < walk.items.size(); }
      };

      const Items& items;
      Count count;
      std::size_t before;
      Step begin() const { return {*this, 0}; }
      End end() const { return {}; }
    };

    template <typename Items>
    auto ply_checked_walk(const Items& items) {
      const auto count = [&items] { return items.size(); };
      return PlyCheckedWalk<Items, decltype(count)>{items, count, items.size()};
    }

    // The entries of a map or a set, which has a count of its own.
    template <typename Items>
    auto ply_checked_walk(const Items& entries, const std::size_t& size) {
      const auto count = [&size] { return size; };
      return PlyCheckedWalk<Items, decltype(count)>{entries, count, size};
    }
    """, ["<cstddef>", "<stdexcept>"]);

}
