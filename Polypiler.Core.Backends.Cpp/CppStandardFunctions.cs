using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The names of the function templates of the C++ standard library (#5030). A call that names one of them bare, with an
/// argument of a type of <c>std</c>, finds both it and the function of the module (C++ [basic.lookup.argdep]). Where that
/// one needs a conversion of the argument, the template wins.
/// </summary>
internal static class CppStandardFunctions {

  private static readonly HashSet<string> _names = new(StringComparer.Ordinal) {
    "accumulate", "adjacent_difference", "adjacent_find", "advance", "align", "all_of", "any_of", "apply", "as_const", "back_inserter", "begin",
    "binary_search", "bind", "bind_front", "bit_cast", "bit_ceil", "bit_floor", "bit_width", "byteswap", "cbegin", "cend", "clamp", "copy",
    "copy_backward", "copy_if", "copy_n", "count", "count_if", "countl_one", "countl_zero", "countr_one", "countr_zero", "crbegin", "crend", "data",
    "destroy", "destroy_at", "destroy_n", "distance", "empty", "end", "equal", "equal_range", "exchange", "exclusive_scan", "fill", "fill_n", "find",
    "find_end", "find_first_of", "find_if", "find_if_not", "for_each", "for_each_n", "forward", "forward_as_tuple", "front_inserter", "gcd",
    "generate", "generate_n", "get", "getline", "has_single_bit", "inclusive_scan", "includes", "inner_product", "inplace_merge", "inserter",
    "invoke", "iota", "is_heap", "is_heap_until", "is_partitioned", "is_permutation", "is_sorted", "is_sorted_until", "iter_swap", "launder", "lcm",
    "lerp", "lexicographical_compare", "lexicographical_compare_three_way", "lower_bound", "make_heap", "make_pair", "make_tuple", "max",
    "max_element", "merge", "midpoint", "min", "min_element", "minmax", "minmax_element", "mismatch", "move", "move_backward", "move_if_noexcept",
    "next", "next_permutation", "none_of", "not_fn", "nth_element", "partial_sort", "partial_sort_copy", "partial_sum", "partition", "partition_copy",
    "partition_point", "pop_heap", "popcount", "prev", "prev_permutation", "push_heap", "rbegin", "reduce", "ref", "remove", "remove_copy",
    "remove_copy_if", "remove_if", "rend", "replace", "replace_copy", "replace_copy_if", "replace_if", "reverse", "reverse_copy", "rotate",
    "rotate_copy", "rotl", "rotr", "sample", "search", "search_n", "set_difference", "set_intersection", "set_symmetric_difference", "set_union",
    "shift_left", "shift_right", "shuffle", "size", "sort", "sort_heap", "ssize", "stable_partition", "stable_sort", "swap", "swap_ranges", "tie",
    "to_address", "to_array", "to_string", "transform", "transform_exclusive_scan", "transform_inclusive_scan", "transform_reduce", "tuple_cat",
    "uninitialized_copy", "uninitialized_copy_n", "uninitialized_fill", "uninitialized_fill_n", "uninitialized_move", "unique", "unique_copy",
    "upper_bound", "visit"
  };

  /// <summary>Whether a name is one of a function template of the standard library.</summary>
  /// <param name="name">The C++ name of a function of the module.</param>
  public static bool Has(string name) => _names.Contains(name);

}
