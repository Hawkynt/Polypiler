using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The smaller and the larger of two integers in C++ (#3229): the type is named, since that of a 64-bit
/// literal is not the one of <c>std::int64_t</c> on every platform.
/// </summary>
[TestFixture]
public sealed class CppMinMaxTests {

  private static readonly (IrType Type, string Name)[] _types = [
    (IrType.I8, "std::int8_t"), (IrType.U8, "std::uint8_t"), (IrType.I16, "std::int16_t"), (IrType.U16, "std::uint16_t"),
    (IrType.I32, "std::int32_t"), (IrType.U32, "std::uint32_t"), (IrType.I64, "std::int64_t"), (IrType.U64, "std::uint64_t")
  ];

  /// <summary>Per type the smaller of a value and 5 and the larger of 5 and the value, so that the constant stands on either side.</summary>
  private static IrModule Module() {
    var functions = new List<IrFunction>();
    foreach (var (type, _) in _types) {
      var x = L("x", type);
      functions.Add(Function($"min_{type}", type, [x], new IrReturn(new IrIntrinsic(IrIntrinsicOp.Min, type, [R(x), C(type, 5)]))));
      functions.Add(Function($"max_{type}", type, [x], new IrReturn(new IrIntrinsic(IrIntrinsicOp.Max, type, [C(type, 5), R(x)]))));
    }

    return new("Limits", functions);
  }

  [Test]
  public void EveryIntegerType_IsNamed() {
    foreach (var profile in AllProfiles) {
      var text = CppEmitter.Emit(Module(), profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
      foreach (var (_, name) in _types)
        Assert.That(text, Does.Contain($"std::min<{name}>(x, ").And.Contain($"std::max<{name}>("), profile.Name);
    }
  }

  [Test, Category("Slow")]
  public void EveryIntegerType_CompilesAndClamps() => CompileAndRunAllStandards(Module(), $$"""
    #include "limits.hpp"
    #include <iostream>
    #include <limits>

    template <typename T, typename Min, typename Max>
    void row(Min smaller, Max larger) {
      const T least = std::numeric_limits<T>::min(), most = std::numeric_limits<T>::max();
      std::cout << (smaller(least) == least && smaller(4) == 4 && smaller(5) == 5 && smaller(6) == 5 && smaller(most) == 5
        && larger(least) == 5 && larger(4) == 5 && larger(5) == 5 && larger(6) == 6 && larger(most) == most);
    }

    int main() {
      {{string.Join("\n  ", _types.Select(entry => $"row<{entry.Name}>(limits::min_{entry.Type}, limits::max_{entry.Type});"))}}
    }
    """, output => Assert.That(output, Is.EqualTo("11111111")));

}
