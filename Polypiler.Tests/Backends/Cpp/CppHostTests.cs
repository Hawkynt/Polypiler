using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The writes, random numbers and the clocks of the host in C++ (#3244): their forms, and what a program sees that
/// reads its own clocks around the calls.
/// </summary>
[TestFixture]
public sealed class CppHostTests {

  private static readonly IrHostOp[] _written = [IrHostOp.WriteOutput, IrHostOp.WriteError, IrHostOp.Random, IrHostOp.SecureRandomBytes, IrHostOp.WallClock, IrHostOp.MonotonicClock, IrHostOp.Sleep];

  private static readonly IrLocal _n = L("n", IrType.I32), _t = L("t", IrType.I64);

  private static IrModule Statement(IrHost operation, params IrLocal[] parameters)
    => new("Host", [Function("f", IrType.Void, parameters, new IrExprStmt(operation), new IrReturn(null))]);

  private static IrFunction Asking(string name, IrHostOp op, params IrLocal[] parameters) {
    var operation = IrHost.Of(op, [.. parameters.Select(R)]);
    return operation.Type == IrType.Void
      ? Function(name, IrType.Void, parameters, new IrExprStmt(operation), new IrReturn(null))
      : Function(name, operation.Type, parameters, new IrReturn(operation));
  }

  private static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static int Count(string text, string part) => text.Split(part).Length - 1;

  [TestCase(IrHostOp.Random, "return ply_random();", "double ply_random() {", "#include <random>")]
  [TestCase(IrHostOp.WallClock, "return ply_wall_clock();", "std::int64_t ply_wall_clock() {", "#include <chrono>")]
  [TestCase(IrHostOp.MonotonicClock, "return ply_monotonic_clock();", "std::int64_t ply_monotonic_clock() {", "#include <chrono>")]
  public void Reads_AreAHelperWrittenOnce(IrHostOp op, string call, string helper, string include) {
    var module = new IrModule("Host", [Asking("first", op), Asking("second", op)]);
    foreach (var profile in AllProfiles) {
      var text = Source(module, profile);
      Assert.That((Count(text, call), Count(text, helper), Count(text, include)), Is.EqualTo((2, 1, 1)), profile.Name);
    }
  }

  [Test]
  public void SecureBytes_AreAVectorOfTheCount()
    => Assert.That(Source(new IrModule("Host", [Asking("fill", IrHostOp.SecureRandomBytes, _n)]), CppProfile.Default), Does.Contain("return ply_secure_bytes(n);").And.Contain("std::random_device source;"));

  [Test]
  public void Sleep_IsThatOfTheThread()
    => Assert.That(Source(Statement(IrHost.Of(IrHostOp.Sleep, R(_t)), _t), CppProfile.Default), Does.Contain("  std::this_thread::sleep_for(std::chrono::nanoseconds(t));\n").And.Contain("#include <chrono>").And.Contain("#include <thread>"));

  [TestCase(IrHostOp.WriteOutput, "  std::cout << s;\n")]
  [TestCase(IrHostOp.WriteError, "  std::cerr << s;\n")]
  public void Writes_AreThoseOfTheStreams(IrHostOp op, string statement) {
    var s = L("s", IrType.String);
    Assert.That(Source(Statement(IrHost.Of(op, R(s)), s), CppProfile.Default), Does.Contain(statement).And.Contain("#include <iostream>"));
  }

  /// <summary>A C++ string holds a byte for each character, so byte streams (#3977) are written as any others: C3 and 89 are one character of UTF-8 to the harness.</summary>
  [Test, Category("Slow")]
  public void ByteStreams_WriteAByteForACharacter() {
    var target = CppProfile.Default;
    var module = new IrModule("Host", [Function("say", IrType.Void, [], new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrStrConst("\u00C3\u0089"))), new IrReturn(null))]) { StandardStreams = IrTextEncoding.Latin1 };
    Assert.That(CompileAndRun(Legalize(module, target), target, "#include \"host.hpp\"\nint main() { host::say(); }\n").Trim(), Is.EqualTo("\u00C9"));
  }

  /// <summary>
  /// Byte streams of a module whose strings are UTF-16 (#3977), as no proof says that the unit is a byte: each unit is its byte,
  /// C3 and 89 one character of UTF-8 to the harness, and one above 255 throws before anything of its text is written.
  /// </summary>
  [Test, Category("Slow")]
  public void ByteStreams_OfWideTexts_WriteAByteForACharacter() {
    var target = CppProfile.Default;
    var unit = L("unit", IrType.U16);
    IrFunction Writes(string name, IrHostOp op) => Function(name, IrType.Void, [unit],
      new IrExprStmt(IrHost.Of(op, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("\u00C3"), new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [R(unit)])]))), new IrReturn(null));
    var module = new IrModule("Host", [Writes("say", IrHostOp.WriteOutput), Writes("warn", IrHostOp.WriteError)]) { StandardStreams = IrTextEncoding.Latin1 };
    var legal = Legalize(module, target);
    Assert.That(Source(legal, target), Does.Contain("std::cerr << ply_to_bytes(").And.Not.Contain("ply_to_utf8"));
    Assert.That(CompileAndRun(legal, target, """
      #include "host.hpp"
      #include <iostream>
      #include <stdexcept>
      int main() {
        host::say(0x89);
        try { host::say(0x100); } catch (const std::runtime_error& error) { std::cout << error.what(); }
      }
      """).Trim(), Is.EqualTo("\u00C9codec can't encode a character above 255"));
  }

  /// <summary>The error of a character above 255 is the <c>IoError</c> of the files, which a clause for another class in front of it leaves (#3977).</summary>
  [Test, Category("Slow")]
  public void ByteStreams_OfWideTexts_ThrowAnIoErrorTheModuleCatches() {
    var target = CppProfile.Default;
    var unit = L("unit", IrType.U16);
    var written = new IrBlock([new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [R(unit)]))), new IrReturn(I(0))]);
    var module = new IrModule("Host", [Function("say", IrType.I32, [unit], new IrTry(written, [
      new IrCatch(IrExceptionClass.ArgumentException, null, null, new IrBlock([new IrReturn(I(1))])),
      new IrCatch(IrExceptionClass.IoError, null, null, new IrBlock([new IrReturn(I(2))]))
    ], null))]) { StandardStreams = IrTextEncoding.Latin1 };
    var program = "#include \"host.hpp\"\n#include <iostream>\nint main() { const auto fine = host::say(0x41); const auto wide = host::say(0x100); std::cout << fine << wide; }\n";
    Assert.That(CompileAndRun(Legalize(module, target), target, program).Trim(), Is.EqualTo("A02"));
  }

  /// <summary>A constant that is only written is UTF-8 in a narrow string (#4078), but a byte stream refuses its units above 255 (#3977).</summary>
  [TestCase(IrTextEncoding.Utf8, "std::cout << std::string(\"\\342\\202\\254\");")]
  [TestCase(IrTextEncoding.Latin1, "std::cout << ply_to_bytes(")]
  public void AConstantAboveAByte_IsNotUtf8InAByteStream(IrTextEncoding streams, string expected) {
    var module = Statement(IrHost.Of(IrHostOp.WriteOutput, new IrStrConst("\u20AC"))) with { StandardStreams = streams };
    Assert.That(Source(module, CppProfile.Default), Does.Contain(expected));
  }

  [Test]
  public void DroppedValue_IsStillAsked()
    => Assert.That(Source(Statement(IrHost.Of(IrHostOp.Random)), CppProfile.Default), Does.Contain("  ply_random();\n"));

  /// <summary>What <c>crypto.getRandomValues(bytes);</c> leaves of its value.</summary>
  [Test]
  public void DroppedVariable_IsNoStatementWithoutAnEffect() {
    var module = new IrModule("Host", [Function("f", IrType.Void, [_n], new IrExprStmt(R(_n)), new IrReturn(null))]);
    Assert.That(Source(module, CppProfile.Default), Does.Contain("  static_cast<void>(n);\n").And.Not.Contain("  n;\n"));
  }

  [Test]
  public void TwoDrawsInOneCondition_StayTwo() {
    static IrBinary Draw() => Bin(IrBinaryOp.Less, IrHost.Of(IrHostOp.Random), F64(0.5));
    var module = new IrModule("Host", [Function("both", IrType.Bool, [], new IrReturn(Bin(IrBinaryOp.LogicalAnd, Draw(), Draw())))]);
    Assert.That(Count(Source(Legalize(module, CppProfile.Default), CppProfile.Default), "ply_random()"), Is.EqualTo(3), "the helper and two calls");
  }

  [Test]
  public void ModuleWithoutTheHost_HasNoneOfIt()
    => Assert.That(Source(new IrModule("Host", [Function("one", IrType.I32, [], new IrReturn(I(1)))]), CppProfile.Default), Does.Not.Contain("<random>").And.Not.Contain("<chrono>").And.Not.Contain("<thread>").And.Not.Contain("ply_"));

  [Test]
  public void EveryOperation_IsWrittenOrRefusedByName() {
    // A digest (#2993) takes a digest of the host as its operand, and HostDigestBackendTests holds its refusal.
    foreach (var op in Enum.GetValues<IrHostOp>().Where(op => op != IrHostOp.Open && !IrHostDigests.IsDigest(op) && !IrHostOperations.OperandsOf(op).Any(type => type == IrHostFiles.TextFileType))) {
      var operands = IrHostOperations.OperandsOf(op).Select(type => type.IsString ? (IrExpr)new IrStrConst("p") : C(type, 1));
      var problems = CppEmitter.Check(Statement(IrHost.Of(op, [.. operands])));
      if (_written.Contains(op))
        Assert.That(problems, Is.Empty, op.ToString());
      else {
        // A file opened as a stream is refused with the module's streams, which C++ has no form for yet.
        var named = IrHostOperations.TypeOf(op).IsStream ? "stream" : $"host operation '{IrHostOperations.Name(op)}'";
        Assert.That(problems.Select(problem => (problem.Code, problem.Message.Contains(named, StringComparison.Ordinal))), Is.EqualTo(new[] { (CppEmitter.UnsupportedConstructCode, true) }), op.ToString());
      }
    }
  }

  private static IrModule Program() => new("Host", [
    Asking("say", IrHostOp.WriteOutput, L("s", IrType.String)), Asking("warn", IrHostOp.WriteError, L("s", IrType.String)),
    Function("sayNothing", IrType.Void, [], new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrNull(IrType.String))), new IrReturn(null)),
    Asking("draw", IrHostOp.Random), Asking("fill", IrHostOp.SecureRandomBytes, _n), Asking("wall", IrHostOp.WallClock),
    Asking("steady", IrHostOp.MonotonicClock), Asking("rest", IrHostOp.Sleep, _t)
  ]);

  [Test, Category("Slow")]
  public void Program_SeesWhatItAskedFor([Values("cpp/cpp17", "cpp/cpp20", "cpp/cpp23")] string profile) {
    var target = CppProfile.Parse(profile);
    var output = CompileAndRun(Legalize(Program(), target), target, """
      #include "host.hpp"
      #include <chrono>
      #include <cstdint>
      #include <iostream>
      #include <limits>
      #include <sstream>
      #include <stdexcept>
      #include <string>

      static std::int64_t now() {
        return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
      }

      static const char* trap(std::int32_t count) {
        static std::string message;
        try {
          host::fill(count);
          return "none";
        } catch (const std::overflow_error& error) {
          message = error.what();
          return message.c_str();
        }
      }

      int main() {
        const double first = host::draw();
        bool inside = true, differ = false;
        double sum = 0;
        for (int i = 0; i < 10000; ++i) {
          const double x = host::draw();
          inside = inside && x >= 0 && x < 1;
          differ = differ || x != first;
          sum += x;
        }
        std::cout << inside << differ << (sum > 4500 && sum < 5500) << '\n';
        for (std::int32_t count : {0, 1, 3, 4, 5, 64})
          std::cout << host::fill(count).size() << ' ';
        std::cout << (host::fill(64) != host::fill(64)) << '\n';
        std::cout << trap(-1) << '|' << trap(std::numeric_limits<std::int32_t>::min()) << '\n';
        const std::int64_t before = now();
        const std::int64_t wall = host::wall();
        std::cout << (before <= wall && wall <= now()) << '\n';
        const std::int64_t start = host::steady();
        host::rest(std::numeric_limits<std::int64_t>::min());
        host::rest(-1);
        host::rest(0);
        host::rest(20000000);
        std::cout << (host::steady() - start >= 20000000) << '\n';
        std::ostringstream output, errors;
        std::streambuf* const out = std::cout.rdbuf(output.rdbuf());
        std::streambuf* const err = std::cerr.rdbuf(errors.rdbuf());
        host::say("");
        host::say("100 %d");
        host::say_nothing();
        host::warn(std::string("a\0b", 3));
        std::cout.rdbuf(out);
        std::cerr.rdbuf(err);
        std::cout << (output.str() == "100 %d") << (errors.str() == std::string("a\0b", 3)) << '\n';
      }
      """);
    Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo("111\n0 1 3 4 5 64 1\ninteger overflow|integer overflow\n1\n1\n11\n"));
  }

}
