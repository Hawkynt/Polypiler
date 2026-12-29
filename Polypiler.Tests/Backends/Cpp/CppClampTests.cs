using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Numbers within bounds and rounded to digits (#3871).</summary>
[TestFixture]
public sealed class CppClampTests {

  private static string Emitted(string member)
    => CppEmitter.Emit(Legalize(ImportCSharp("using System; public static class C { " + member + " }"), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("public static double F(double x) => Math.Clamp(x, 0.0, 255.0);", "std::clamp<double>(x, 0.0, 255.0)", TestName = "double")]
  [TestCase("public static float F(float x) => Math.Clamp(x, 0f, 1f);", "std::clamp<float>(x, ", TestName = "float")]
  [TestCase("public static int F(int x) => Math.Clamp(x, -1, 9);", "std::clamp<std::int32_t>(x, -1, 9)", TestName = "int")]
  [TestCase("public static double F(double x) => Math.Clamp(x, 2.0, 2.0);", "std::clamp<double>(x, 2.0, 2.0)", TestName = "equal bounds")]
  [TestCase("public static double F(double x, double y) => Math.Clamp(x, y, 2.0);", "ply_clamp<double>(x, y, 2.0)", TestName = "a low bound that is not known")]
  [TestCase("public static double F(double x, double y) => Math.Clamp(x, 1.0, y);", "ply_clamp<double>(x, 1.0, y)", TestName = "a high bound that is not known")]
  [TestCase("public static double F(double x) => Math.Clamp(x, 3.0, 2.0);", "ply_clamp<double>(x, 3.0, 2.0)", TestName = "a low bound above the high one")]
  [TestCase("public static int F(int x, int y) => Math.Clamp(x, 0, y);", "ply_clamp<std::int32_t>(x, 0, y)", TestName = "int, a bound that is not known")]
  [TestCase("public static double F(double x, int d) => Math.Round(x, d);", "ply_round_digits<0>(x, d)", TestName = "digits, to even")]
  [TestCase("public static double F(double x) => Math.Round(x, 2, MidpointRounding.AwayFromZero);", "ply_round_digits<1>(x, 2)", TestName = "digits, away from zero")]
  public void ANumber_IsClampedAndRounded(string member, string call) => Assert.That(Emitted(member), Does.Contain(call));

  private const string Program = """
    using System;
    public static class Bounds {
      public static double D(double x, double low, double high) { try { return Math.Clamp(x, low, high); } catch (ArgumentException) { return -99; } }
      public static float S(float x, float low, float high) { try { return Math.Clamp(x, low, high); } catch (ArgumentException) { return -99; } }
      public static int I(int x, int low, int high) { try { return Math.Clamp(x, low, high); } catch (ArgumentException) { return -99; } }
      public static byte B(int x) => (byte)Math.Clamp(x, 0, 255);
      public static double Unit(double x) => Math.Clamp(x, 0.0, 1.0);
      public static double E(double x, int d) { try { return Math.Round(x, d); } catch (ArgumentOutOfRangeException) { return -99; } }
      public static double A(double x, int d) => Math.Round(x, d, MidpointRounding.AwayFromZero);
      public static double Z(double x, int d) => Math.Round(x, d, MidpointRounding.ToZero);
      public static double N(double x, int d) => Math.Round(x, d, MidpointRounding.ToNegativeInfinity);
      public static double P(double x, int d) => Math.Round(x, d, MidpointRounding.ToPositiveInfinity);
      public static float F(float x, int d) { try { return MathF.Round(x, d); } catch (ArgumentOutOfRangeException) { return -99; } }
    }
    """;

  /// <summary>The expected numbers are what .NET 10 gives for the same calls.</summary>
  [Test, Category("Slow")]
  public void EveryCall_GivesTheNumberOfDotNet([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    Assert.That(CompileAndRun(Legalize(ImportCSharp(Program), profile), profile, """
      #include "bounds.hpp"
      #include <cmath>
      #include <iostream>

      void check(int call, double given, double expected) {
        if (std::isnan(expected) ? !std::isnan(given) : given != expected)
          std::cout << call << ": " << given << " for " << expected << '\n';
      }

      int main() {
        check(0, bounds::d(5.0, 1.0, 3.0), 3.0);
        check(1, bounds::s(5.0f, 1.0f, 3.0f), 3.0);
        check(2, bounds::i(5, 1, 3), 3.0);
        check(3, bounds::d(1.0, 1.0, 3.0), 1.0);
        check(4, bounds::s(1.0f, 1.0f, 3.0f), 1.0);
        check(5, bounds::i(1, 1, 3), 1.0);
        check(6, bounds::d(0.0, 1.0, 3.0), 1.0);
        check(7, bounds::s(0.0f, 1.0f, 3.0f), 1.0);
        check(8, bounds::i(0, 1, 3), 1.0);
        check(9, bounds::d(3.0, 1.0, 3.0), 3.0);
        check(10, bounds::s(3.0f, 1.0f, 3.0f), 3.0);
        check(11, bounds::i(3, 1, 3), 3.0);
        check(12, bounds::d(2.0, 2.0, 2.0), 2.0);
        check(13, bounds::s(2.0f, 2.0f, 2.0f), 2.0);
        check(14, bounds::i(2, 2, 2), 2.0);
        check(15, bounds::d(2.0, 3.0, 1.0), -99.0);
        check(16, bounds::s(2.0f, 3.0f, 1.0f), -99.0);
        check(17, bounds::i(2, 3, 1), -99.0);
        check(18, bounds::d(std::nan(""), 1.0, 2.0), std::nan(""));
        check(19, bounds::d(1.0, std::nan(""), 2.0), 1.0);
        check(20, bounds::d(9.0, 1.0, std::nan("")), 9.0);
        check(21, bounds::b(-1), 0.0);
        check(22, bounds::b(0), 0.0);
        check(23, bounds::b(255), 255.0);
        check(24, bounds::b(256), 255.0);
        check(25, bounds::unit(-0.5), 0.0);
        check(26, bounds::unit(0.25), 0.25);
        check(27, bounds::unit(1.5), 1.0);
        check(28, bounds::e(0.125, 2), 0.12);
        check(29, bounds::e(0.375, 2), 0.38);
        check(30, bounds::e(-0.125, 2), -0.12);
        check(31, bounds::e(2.5, 0), 2.0);
        check(32, bounds::e(1e15, 1), 1000000000000000.0);
        check(33, bounds::e(1e16, 3), 10000000000000000.0);
        check(34, bounds::e(1234.5678, 15), 1234.5678);
        check(35, bounds::a(0.125, 2), 0.13);
        check(36, bounds::a(0.375, 2), 0.38);
        check(37, bounds::a(-0.125, 2), -0.13);
        check(38, bounds::a(2.5, 0), 3.0);
        check(39, bounds::a(1e15, 1), 1000000000000000.0);
        check(40, bounds::a(1e16, 3), 10000000000000000.0);
        check(41, bounds::a(1234.5678, 15), 1234.5678);
        check(42, bounds::z(0.125, 2), 0.12);
        check(43, bounds::z(0.375, 2), 0.37);
        check(44, bounds::z(-0.125, 2), -0.12);
        check(45, bounds::z(2.5, 0), 2.0);
        check(46, bounds::z(1e15, 1), 1000000000000000.0);
        check(47, bounds::z(1e16, 3), 10000000000000000.0);
        check(48, bounds::z(1234.5678, 15), 1234.5678);
        check(49, bounds::n(0.125, 2), 0.12);
        check(50, bounds::n(0.375, 2), 0.37);
        check(51, bounds::n(-0.125, 2), -0.13);
        check(52, bounds::n(2.5, 0), 2.0);
        check(53, bounds::n(1e15, 1), 1000000000000000.0);
        check(54, bounds::n(1e16, 3), 10000000000000000.0);
        check(55, bounds::n(1234.5678, 15), 1234.5678);
        check(56, bounds::p(0.125, 2), 0.13);
        check(57, bounds::p(0.375, 2), 0.38);
        check(58, bounds::p(-0.125, 2), -0.12);
        check(59, bounds::p(2.5, 0), 3.0);
        check(60, bounds::p(1e15, 1), 1000000000000000.0);
        check(61, bounds::p(1e16, 3), 10000000000000000.0);
        check(62, bounds::p(1234.5678, 15), 1234.5678);
        check(63, bounds::e(1.5, -1), -99.0);
        check(64, bounds::e(1.5, 16), -99.0);
        check(65, bounds::f(0.125f, 2), 0.11999999731779099);
        check(66, bounds::f(0.375f, 2), 0.3799999952316284);
        check(67, bounds::f(1.5f, 6), 1.5);
        check(68, bounds::f(1.5f, 7), -99.0);
        check(69, bounds::f(1.5f, -1), -99.0);
        check(70, bounds::f(1e8f, 2), 100000000.0);
        std::cout << "done";
      }
      """), Is.EqualTo("done"));
  }

}
