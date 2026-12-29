namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The move of a range of a list to the end of another where <c>insert</c> and <c>erase</c> alone would not do: both are
/// one list, or the range is not inside (#3610). And the blocks taken from the front of a list, which is shortened once (#3749).
/// </summary>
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

  public const string ListFront = "PlyFront";

  private static HelperSpec ListFrontSpec => new("""
    // The front of a list that is taken block by block: read from an offset and erased once, however its scope is left.
    template <typename T>
    class PlyFront {
    public:
      explicit PlyFront(std::vector<T>& list) : list_(list) {}
      PlyFront(const PlyFront&) = delete;
      PlyFront& operator=(const PlyFront&) = delete;
      ~PlyFront() { list_.erase(list_.begin(), list_.begin() + static_cast<std::ptrdiff_t>(taken_)); }

      std::size_t size() const { return list_.size() - taken_; }
      bool empty() const { return size() == 0; }

      std::vector<T> take(std::int32_t count) {
        const std::size_t length = count > 0 ? std::min(static_cast<std::size_t>(count), size()) : 0;
        const auto first = list_.begin() + static_cast<std::ptrdiff_t>(taken_);
        std::vector<T> block(first, first + static_cast<std::ptrdiff_t>(length));
        taken_ += length;
        return block;
      }

    private:
      std::vector<T>& list_;
      std::size_t taken_ = 0;
    };
    """, ["<algorithm>", "<cstddef>", "<cstdint>", "<vector>"]);

}
