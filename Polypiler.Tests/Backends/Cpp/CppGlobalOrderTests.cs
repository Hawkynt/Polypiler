using System;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Internal;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The order of a C++ file whose globals are made by its functions (#3048): the declarations stand in front of the globals.</summary>
[TestFixture]
public sealed class CppGlobalOrderTests {

  private static IrModule Module(IrFunction[] functions, params IrGlobal[] globals) => new("Order", functions) { Globals = globals };

  private static IrFunction Twice(string name, bool isPublic) {
    var x = L("x", IrType.I32);
    return Function(name, isPublic, IrType.I32, [x], new IrReturn(Bin(IrBinaryOp.Add, R(x), R(x))));
  }

  private static IrFunction Reading(string name, IrGlobal global) => Function(name, IrType.I32, [], new IrReturn(new IrGlobalRef(global)));

  private static IrCall Call(string name, IrExpr argument) => new(name, IrType.I32, [argument]);

  private static string Source(IrModule module) => CppEmitter.Emit(module, CppProfile.Default).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [Test]
  public void Declarations_StandInFrontOfTheGlobals() {
    var made = new IrGlobal("made", IrType.I32, Call("twice", I(4)));
    var text = Source(Module([Twice("twice", false), Reading("read", made)], made));
    int[] places = [
      text.IndexOf("static std::int32_t twice(std::int32_t);", StringComparison.Ordinal), text.IndexOf("namespace {\n\nstd::int32_t ply_g_made = twice(4);\n\n} // namespace\n", StringComparison.Ordinal),
      text.IndexOf("static std::int32_t twice(std::int32_t x) {", StringComparison.Ordinal)
    ];
    Assert.That(places, Is.Ordered.And.All.Not.Negative, text);
  }

  [Test]
  public void FileWithoutGlobalsAndHelpers_HasNoEmptyNamespace()
    => Assert.That(Source(Module([Twice("twice", false), Twice("both", true)])), Does.Not.Contain("namespace {"));

  [Test, Category("Slow")]
  public void Globals_AreMadeByPrivateAndPublicFunctions() {
    var hidden = new IrGlobal("hidden", IrType.I32, Bin(IrBinaryOp.Add, Call("twice", Call("twice", I(5))), I(1)));
    var open = new IrGlobal("open", IrType.I32, Call("shown", I(8)));
    var module = Module([Twice("twice", false), Twice("shown", true), Reading("first", hidden), Reading("second", open)], hidden, open);
    CompileAndRunAllStandards(module, "#include \"order.hpp\"\n#include <iostream>\nint main() { std::cout << order::first() << ' ' << order::second(); }\n", output => Assert.That(output, Is.EqualTo("21 16")));
  }

  /// <summary>What a function throws while the file loads ends the program, as it ends a module of the source.</summary>
  [Test, Category("Slow")]
  public void FunctionThatThrowsWhileTheFileLoads_EndsTheProgram() {
    var x = L("x", IrType.I32);
    var made = new IrGlobal("made", IrType.I32, Call("parts", I(0)));
    var parts = Function("parts", false, IrType.I32, [x], new IrReturn(Bin(IrBinaryOp.Divide, I(1), R(x))));
    // A failure inside Assert.Throws counts against the test unless its context is its own.
    using var isolated = new TestExecutionContext.IsolatedContext();
    var failure = Assert.Throws<AssertionException>(() => CompileAndRun(Module([parts, Reading("read", made)], made), CppProfile.Default, "#include \"order.hpp\"\nint main() { return order::read() * 0; }\n"));
    Assert.That(failure!.Message, Does.Contain("Native binary failed"));
  }

}
