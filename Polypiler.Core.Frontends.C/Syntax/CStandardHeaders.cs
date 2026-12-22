using System;
using System.Collections.Generic;

namespace Polypiler.Core.Frontends.C.Syntax;

/// <summary>
/// The typedef names the standard headers of C17 declare (ISO/IEC 9899:2018 §7), which a source that
/// includes them reads as types without the frontend reading the headers. The keyword macros of the
/// headers - <c>bool</c>, <c>static_assert</c>, <c>alignas</c>, … - are the lexer's (<see cref="CLexer"/>).
/// </summary>
public static class CStandardHeaders {

  private static readonly string[] _stdint = [
    "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t",
    "int_least8_t", "int_least16_t", "int_least32_t", "int_least64_t", "uint_least8_t", "uint_least16_t", "uint_least32_t", "uint_least64_t",
    "int_fast8_t", "int_fast16_t", "int_fast32_t", "int_fast64_t", "uint_fast8_t", "uint_fast16_t", "uint_fast32_t", "uint_fast64_t",
    "intptr_t", "uintptr_t", "intmax_t", "uintmax_t"
  ];

  private static readonly string[] _atomics = [
    "atomic_flag", "memory_order", "atomic_bool", "atomic_char", "atomic_schar", "atomic_uchar", "atomic_short", "atomic_ushort", "atomic_int",
    "atomic_uint", "atomic_long", "atomic_ulong", "atomic_llong", "atomic_ullong", "atomic_char16_t", "atomic_char32_t", "atomic_wchar_t",
    "atomic_int_least8_t", "atomic_uint_least8_t", "atomic_int_least16_t", "atomic_uint_least16_t", "atomic_int_least32_t", "atomic_uint_least32_t",
    "atomic_int_least64_t", "atomic_uint_least64_t", "atomic_int_fast8_t", "atomic_uint_fast8_t", "atomic_int_fast16_t", "atomic_uint_fast16_t",
    "atomic_int_fast32_t", "atomic_uint_fast32_t", "atomic_int_fast64_t", "atomic_uint_fast64_t", "atomic_intptr_t", "atomic_uintptr_t",
    "atomic_size_t", "atomic_ptrdiff_t", "atomic_intmax_t", "atomic_uintmax_t"
  ];

  private static readonly Dictionary<string, string[]> _typedefs = new(StringComparer.Ordinal) {
    ["fenv.h"] = ["fenv_t", "fexcept_t"],
    ["inttypes.h"] = ["imaxdiv_t", .. _stdint],
    ["math.h"] = ["float_t", "double_t"],
    ["setjmp.h"] = ["jmp_buf"],
    ["signal.h"] = ["sig_atomic_t"],
    ["stdarg.h"] = ["va_list"],
    ["stdatomic.h"] = _atomics,
    ["stddef.h"] = ["ptrdiff_t", "size_t", "max_align_t", "wchar_t"],
    ["stdint.h"] = _stdint,
    ["stdio.h"] = ["size_t", "FILE", "fpos_t"],
    ["stdlib.h"] = ["size_t", "wchar_t", "div_t", "ldiv_t", "lldiv_t"],
    ["string.h"] = ["size_t"],
    ["tgmath.h"] = ["float_t", "double_t"],
    ["threads.h"] = ["cnd_t", "thrd_t", "tss_t", "mtx_t", "tss_dtor_t", "thrd_start_t", "once_flag"],
    ["time.h"] = ["size_t", "clock_t", "time_t"],
    ["uchar.h"] = ["mbstate_t", "size_t", "char16_t", "char32_t"],
    ["wchar.h"] = ["wchar_t", "size_t", "mbstate_t", "wint_t"],
    ["wctype.h"] = ["wint_t", "wctrans_t", "wctype_t"]
  };

  /// <summary>The headers of the standard library (ISO/IEC 9899:2018 §7.1.2 ¶2).</summary>
  private static readonly HashSet<string> _standard = new(StringComparer.Ordinal) {
    "assert.h", "complex.h", "ctype.h", "errno.h", "fenv.h", "float.h", "inttypes.h", "iso646.h", "limits.h", "locale.h",
    "math.h", "setjmp.h", "signal.h", "stdalign.h", "stdarg.h", "stdatomic.h", "stdbool.h", "stddef.h", "stdint.h", "stdio.h",
    "stdlib.h", "stdnoreturn.h", "string.h", "tgmath.h", "threads.h", "time.h", "uchar.h", "wchar.h", "wctype.h"
  };

  /// <summary>Whether a header is one of the standard library's.</summary>
  /// <param name="header">The header's name, as <c>&lt;&gt;</c> enclose it.</param>
  /// <returns>Whether ISO C17 names it.</returns>
  public static bool IsStandard(string header) => _standard.Contains(header);

  /// <summary>The typedef names a header declares; none for a header the table does not know.</summary>
  /// <param name="header">The header's name as <c>#include &lt;…&gt;</c> writes it.</param>
  /// <returns>The names.</returns>
  public static IReadOnlyList<string> TypedefsOf(string header) => _typedefs.TryGetValue(header, out var names) ? names : [];

}
