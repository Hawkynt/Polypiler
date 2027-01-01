using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The type tests (#4580): each looks at the object, counts no reference and gives what the interpreter does.</summary>
[TestFixture]
public sealed class CppTypeTestTests {

  private const string Source = """
    using System;
    public static class Tests {
      private interface IRound { int Bend(); }
      private interface IFlat { int Side(); }
      private class Shape {
        public int Kind() => (this is Oval ? 1 : 0) + (this is Shape ? 2 : 0) + (this is IRound ? 4 : 0) + (this is Square ? 8 : 0);
      }
      private class Oval : Shape, IRound {
        public int Bend() => 3;
        public int Mine() => (this is Shape ? 1 : 0) + (this is IRound ? 2 : 0) + (this is Oval ? 4 : 0) + (this is Circle ? 8 : 0) + (this is IFlat ? 16 : 0);
      }
      private sealed class Circle : Oval { public Shape Next; public Circle() { this.Next = new Square(); } }
      private sealed class Square : Shape, IFlat { public int Side() => 4; }
      private static Shape Last;
      private static int Made;
      private static Shape Make(int i) { ++Made; if (i == 0) return new Shape(); if (i == 1) return new Oval(); if (i == 2) return new Circle(); if (i == 3) return new Square(); return null; }
      public static int OfVariable(int i) { var s = Make(i); return (s is Oval ? 1 : 0) + (s is Circle ? 2 : 0) + (s is Square ? 4 : 0) + (s is IRound ? 8 : 0) + (s is IFlat ? 16 : 0) + (s is Shape ? 32 : 0); }
      public static int OfCall(int i) { Made = 0; return (Make(i) is Oval ? 10 : 0) + Made; }
      public static int OfGlobal(int i) { Last = Make(i); return Last is Square ? 1 : 0; }
      public static int OfField(int i) { var c = new Circle(); if (i > 1) c.Next = Make(i); return c.Next is Square ? 1 : 0; }
      public static int OfChoice(int i) => (i > 1 ? Make(i) : Make(i + 1)) is Circle ? 1 : 0;
      public static int OfInterface(int i) { IRound r = Make(i) as IRound; return (r is Circle ? 1 : 0) + (r is IFlat ? 2 : 0) + (r is Shape ? 4 : 0); }
      public static int OfThis(int i) { var s = Make(i); if (s == null) return -1; var o = s as Oval; return s.Kind() + (o != null ? 100 * o.Mine() : 0); }
      public static int OfLambda(int i) { var s = Make(i); Func<int> f = () => s is Oval ? 1 : 0; return f(); }
      public static int OfException(int i) { try { if (i > 1) throw new ArgumentException("i"); throw new InvalidOperationException("n"); } catch (Exception e) { return e is ArgumentException ? 1 : 0; } }
    }
    """;

  /// <summary>Test design 1 to 5: every operand and target, every class of object and a missing one.</summary>
  [Test, Category("Slow")]
  public void ATypeTest_LooksAtTheObject([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(Source), profile);
    var calls = new StringBuilder();
    var expected = new StringBuilder();
    foreach (var (function, name) in new[] { ("OfVariable", "of_variable"), ("OfCall", "of_call"), ("OfGlobal", "of_global"), ("OfField", "of_field"), ("OfChoice", "of_choice"), ("OfInterface", "of_interface"), ("OfThis", "of_this"), ("OfLambda", "of_lambda"), ("OfException", "of_exception") })
      for (var kind = 0; kind <= 4; ++kind) {
        calls.Append(CultureInfo.InvariantCulture, $"  std::cout << tests::{name}({kind}) << ' ';\n");
        expected.Append(CultureInfo.InvariantCulture, $"{Eval(module, function, kind)} ");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "tests.hpp"
      #include <iostream>

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    var source = CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(output, Is.EqualTo(expected.ToString()));
      Assert.That(source, Does.Contain("(dynamic_cast<Oval*>(s.get()) != nullptr)"));
      Assert.That(source, Does.Contain("(dynamic_cast<Circle*>(this) != nullptr)"));
      Assert.That(source, Does.Not.Contain("dynamic_pointer_cast<Square>").And.Not.Contain("dynamic_cast<Shape*>(this)"));
    });
  }

}
