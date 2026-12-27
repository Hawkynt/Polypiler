namespace Polypiler.Core.Backends.Cpp;

/// <summary>The move of a range of a list to the end of another where <c>insert</c> and <c>erase</c> alone would not do: both are one list, or the range is not inside (#3610).</summary>
internal static partial class CppHelpers {

  public const string ListTake = "ply_list_take";

  // The iterators are made anew for erase: g++ 16 warns at -O1 of a move outside the list where both calls share them.
  private static HelperSpec ListTakeSpec => new("""
    template <typename T>
    void ply_list_take(std::vector<T>& into, std::vector<T>& list, std::int32_t index, std::int32_t count) {
      if (count <= 0)
        return;
      if (&into != &list && index >= 0 && static_cast<std::size_t>(index) + static_cast<std::size_t>(count) <= list.size()) {
        into.insert(into.end(), list.begin() + index, list.begin() + index + count);
        list.erase(list.begin() + index, list.begin() + index + count);
        return;
      }
      for (; count > 0; --count) {
        into.push_back(ply_at(list, index));
        ply_list_remove_at(list, index);
      }
    }
    """, ["<cstddef>", "<cstdint>", "<vector>"]);

}
