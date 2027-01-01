namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The append of a range to a list where <c>insert</c> alone would not do: the range is in the list itself, or not in the source (#3435);
/// and the write to an element that appends at the length (#4833).
/// </summary>
internal static partial class CppHelpers {

  public const string Append = "ply_append";

  public const string AppendAll = "ply_append_all";

  public const string Put = "ply_put";

  // What is rare stands in a function of its own, so that g++ inlines the rest: with the append in it, it does not. Where the index
  // is a constant it would put the append back; a compiler that does not know the attribute ignores it.
  private static HelperSpec PutSpec => new("""
    template <typename C>
    [[gnu::noinline]] void ply_put_end(C& list, std::int32_t index, typename C::value_type value) {
      if (index < 0 || static_cast<std::size_t>(index) != list.size())
        ply_throw_index();
      list.push_back(std::move(value));
    }
    template <typename C>
    inline void ply_put(C& list, std::int32_t index, typename C::value_type value) {
      if (static_cast<std::size_t>(index) < list.size())
        list[static_cast<std::size_t>(index)] = std::move(value);
      else
        ply_put_end(list, index, std::move(value));
    }
    """, ["<cstddef>", "<cstdint>", "<utility>"]);

  private static HelperSpec AppendSpec => new("""
    template <typename T>
    void ply_append(std::vector<T>& list, const std::vector<T>& source, std::int32_t from, std::int32_t end) {
      if (&list != &source && 0 <= from && from <= end && static_cast<std::size_t>(end) <= source.size()) {
        list.insert(list.end(), source.begin() + from, source.begin() + end);
        return;
      }
      for (std::int32_t i = from; i < end; ++i)
        list.push_back(ply_at(source, i));
    }
    """, ["<cstddef>", "<cstdint>", "<vector>"]);

  private static HelperSpec AppendAllSpec => new("""
    template <typename T>
    void ply_append_all(std::vector<T>& list, const std::vector<T>& source) {
      if (&list != &source) {
        list.insert(list.end(), source.begin(), source.end());
        return;
      }
      for (std::size_t i = 0; i < source.size(); ++i)
        list.push_back(source[i]);
    }
    """, ["<cstddef>", "<vector>"]);

}
