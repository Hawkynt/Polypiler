using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.Cpp;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// What every backend does with a volatile view (#146): C# and C++ write volatile accesses their compilers
/// keep; every backend without a form of one refuses each volatile type by name rather than write plain
/// accesses its compiler or runtime may merge, hoist or drop. Go, Kotlin and Visual Basic have no view at
/// all and refuse the type already.
/// </summary>
[TestFixture]
public sealed class VolatileBackendTests {

  private const string Source = """
    int poll(volatile int* status) { int n = 0; while ((*status & 1) == 0) { n++; } return n; }
    void send(volatile unsigned char* reg) { *reg = 4; *reg = 4; (*reg)++; }
    int peek(const volatile int* status, int i) { return status[i]; }
    """;

  private static IrModule Module() => CppFrontend.Import("regs.cpp", Source).Module!;

  private static IEnumerable<TestCaseData> Refusals() {
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JavaScriptEmitter.Check(module, JavaScriptProfile.Default)),
      "PLY1152: 'volatile access through volatile span<i32>' cannot be expressed in JavaScript profile 'es2022'").SetName("Backend_JavaScriptRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PythonEmitter.Check(module, PythonProfile.Default)),
      $"PLY1850: type 'volatile span<i32>' has no Python representation in profile '{PythonProfile.Default.Name}'").SetName("Backend_PythonRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default)),
      "PLY1550: 'volatile access through volatile span<i32>' cannot be expressed in Rust profile 'rust2024' (in function poll)").SetName("Backend_RustRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PerlEmitter.Check(module)),
      "PLY1750: type 'volatile span<i32>' has no Perl representation in profile 'perl/5'").SetName("Backend_PerlRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)BatchEmitter.Check,
      "PLY2850: 'volatile access through volatile span<i32> in poll' cannot be emitted for the cmd Batch profile").SetName("Backend_BatchRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)DosBatchEmitter.Check,
      "PLY2851: 'volatile access through volatile span<i32> in poll' cannot be emitted for the dos622 Batch profile").SetName("Backend_DosBatchRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module)),
      "PLY3051: type 'volatile span<i32>' is not supported by the MSIL backend").SetName("Backend_MsilRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module)),
      "PLY3151: type 'volatile span<i32>' in function 'poll' is not supported by the JVM backend").SetName("Backend_JvmRefuses");
    yield return new TestCaseData((System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VBScriptEmitter.Check(module)),
      "PLY2651: type 'volatile span<i32>' has no VBScript representation in profile 'vbscript/5.8'").SetName("Backend_VBScriptRefuses");
  }

  /// <summary>Each backend without a volatile access refuses each volatile type of each function, by name.</summary>
  [TestCaseSource(nameof(Refusals))]
  public void ABackendWithoutAVolatileAccess_RefusesEveryVolatileType(System.Func<IrModule, IReadOnlyList<Diagnostic>> check, string first) {
    var problems = check(Module());
    Assert.That(problems, Has.Count.EqualTo(3));
    Assert.That($"{problems[0].Code}: {problems[0].Message}", Is.EqualTo(first));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("volatile span<u8>").And.Some.Contains("volatile readonly span<i32>"));
  }

  [Test]
  public void TheVolatileTypes_AreEachOncePerFunction() {
    Assert.That(IrVolatileTypes.Of(Module()).Select(use => $"{use.Function}: {use.Type}"),
      Is.EqualTo(new[] { "poll: volatile span<i32>", "send: volatile span<u8>", "peek: volatile readonly span<i32>" }));
    Assert.That(IrVolatileTypes.Of(CppFrontend.Import("plain.cpp", "int f(int* p) { return *p; }").Module!), Is.Empty);
    Assert.That(() => IrVolatileTypes.Of(null!), Throws.ArgumentNullException);
  }

  /// <summary>C++ writes a span of volatile elements, which g++ and clang keep access for access, in every standard.</summary>
  [Test, Category("ExternalInterop")]
  public void Cpp_WritesASpanOfVolatileElements() {
    var module = Module();
    foreach (var profile in CppTestHarness.AllProfiles) {
      var legalized = CppTestHarness.Legalize(module, profile);
      Assert.That(CppEmitter.Check(legalized, profile), Is.Empty, profile.Name);
      var text = string.Concat(CppEmitter.Emit(legalized, profile).Select(file => file.Content));
      Assert.That(text, Does.Contain("volatile std::int32_t>").And.Contain("volatile std::uint8_t>").And.Contain("const volatile std::int32_t>"), profile.Name);
    }

    const string driver = """
      #include "regs.hpp"
      #include <array>
      #include <cassert>
      #include <cstdint>
      int main() {
        std::array<std::int32_t, 2> status{1, 7};
        std::array<std::uint8_t, 1> reg{0};
        assert(regs::poll({status.data(), status.size()}) == 0);
        assert(regs::peek({status.data(), status.size()}, 1) == 7);
        regs::send({reg.data(), reg.size()});
        assert(reg[0] == 5);
        return 0;
      }
      """;
    CppTestHarness.CompileAndRunAllStandards(module, driver);
  }

}
