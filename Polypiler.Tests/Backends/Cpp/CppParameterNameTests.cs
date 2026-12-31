using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Parameters whose names are one in snake_case have two in the declarations of the header, as in the definitions (#4217).</summary>
[TestFixture]
public sealed class CppParameterNameTests {

  private static string Header(IrModule module)
    => CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;

  [TestCase("f", "F", "std::int32_t f, std::int32_t f_2")]
  [TestCase("a", "b", "std::int32_t a, std::int32_t b")]
  [TestCase("keySize", "key_size", "std::int32_t key_size, std::int32_t key_size_2")]
  public void TwoParametersOfAFunction_HaveTwoNames(string one, string other, string text) {
    var (left, right) = (L(one, IrType.I32), L(other, IrType.I32));
    var function = Function("mix", IrType.I32, [left, right], new IrReturn(Bin(IrBinaryOp.Subtract, R(left), R(right))));
    Assert.That(Header(new("Names", [function])), Does.Contain($"std::int32_t mix({text});"));
  }

  [Test]
  public void AThirdName_IsOneNoOtherHas()
    => Assert.That(CppNaming.Parameters(["f", "F", "f_2", ""]), Is.EqualTo(new[] { "f", "f_2", "f_2_2", "p" }));

  [Test]
  public void AMethodAConstructorAndAForeignFunction_HaveTheNamesOfTheirDefinitions() {
    var header = Header(ImportCSharp("public class Pair { private int low; private int high; public Pair(int f, int F) { this.low = f; this.high = F; } public int Norm(int p, int P) { return this.low * p + this.high * P; } }"));
    var foreign = new IrForeignFunction("ply_pair", true, "native", IrType.I32, [new("x", IrType.I32, IrMarshal.Blittable), new("X", IrType.I32, IrMarshal.Blittable)]);
    var use = Function("use", IrType.I32, [], new IrReturn(new IrForeignCall("ply_pair", IrType.I32, [I(1), I(2)])));
    var files = string.Concat(CppEmitter.Emit(new("Names", [use]) { ForeignFunctions = [foreign] }, CppProfile.Cpp20).Select(file => file.Content));
    Assert.Multiple(() => {
      Assert.That(header, Does.Contain("Pair(std::int32_t f, std::int32_t f_2);").And.Contain("norm(std::int32_t p, std::int32_t p_2);"));
      Assert.That(files, Does.Contain("ply_pair(std::int32_t x, std::int32_t x_2);"));
    });
  }

}
