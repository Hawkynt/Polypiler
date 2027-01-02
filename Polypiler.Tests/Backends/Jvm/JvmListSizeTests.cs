using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Lists a counted loop fills, made with their size (O0648, #4941), run by <c>java -Xverify:all</c> and compared with the
/// same source compiled by Roslyn.
/// </summary>
[TestFixture]
public sealed class JvmListSizeTests {

  private const string Programs = """
    using System.Collections.Generic;
    public static class Lists {
      public static int Squares(int n) { var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(i * i); return l.Count == 0 ? -1 : l[l.Count - 1] + l.Count; }
      public static int Texts(int n) { var l = new List<string>(); for (var i = 0; i < n; i++) l.Add(i % 2 == 0 ? "a" : "bb"); var s = 0; foreach (var x in l) s = s * 3 + x.Length; return s; }
      public static int Counted(int n) { var l = new List<string>(); for (var i = 0; i < n; i++) l.Add("abc"); var s = l.Count; foreach (var x in l) { s += x.Length; if (s > 20) { l[0] = "d"; break; } } return s + l.Count; }
      static List<byte> Filled(uint n) { var a = new byte[] { 5, 6, 7 }; var l = new List<byte>(); for (uint i = 0; i < n; i++) l.Add(a[i]); return l; }
      public static int Given(uint n) { try { return Filled(n).Count; } catch (System.Exception) { return -1; } }
      public static int Two(int n) { var a = new int[n & 15]; var l = new List<long>(); for (var i = 0; i < a.Length; i++) { l.Add(i); l.Add(a[i] + 1); } var s = 0L; foreach (var x in l) s = s * 2 + x; return (int)s; }
      public static int Third(int n) { var a = new int[n & 15]; var l = new List<int>(); for (var i = 0; i < a.Length; i += 3) l.Add(i); l.Add(7); l.Add(8); return l.Count * 10 + l[l.Count - 1]; }
    }
    """;

  private static IrModule CSharp(string source) {
    var imported = CSharpFrontend.Import("Lists.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Lists" };
  }

  private static IrModule Legalized(IrModule module, TargetPassOptions? passes = null) {
    var legalized = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    return legalized;
  }

  /// <summary>The number of operands of every new list of a module.</summary>
  private static int[] Sizes(IrModule module)
    => [.. module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCollection>().Where(made => made.Op == IrCollectionOp.ListNew).Select(made => made.Arguments.Count)];

  /// <summary>What java prints for the values, a line each.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile, IEnumerable<string> values) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var lines = string.Concat(values.Select(value => $"    System.out.println({value});\n"));
    return RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  public static void main(String[] args) throws Exception {{\n{lines}  }}\n}}\n").Split('\n');
  }

  private static string Constructors(string list) => $"Class.forName(\"{list}\").getConstructors().length";

  /// <summary>Test design 1, 3 and 9: no passes, few and many, a number below zero, and a loop that throws.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void Programs_GiveTheValuesOfDotNet(string profile) {
    var module = Legalized(CSharp(Programs));
    Assert.That(Sizes(module), Is.EqualTo(new[] { 1, 1, 1, 1, 1, 1 }));
    var source = GeneratedCSharp.CompileSource(Programs);
    string[] functions = ["Squares", "Texts", "Counted", "Two", "Third"];
    var calls = (from function in functions from n in new[] { -3, 0, 1, 3, 4, 5, 8, 9, 15, 100 } select (function, (object)n)).Concat([("Given", 0u), ("Given", 3u), ("Given", 4u), ("Given", 2_000_000_000u)]).ToArray();
    Assert.That(Java(module, JvmProfile.Parse(profile), calls.Select(call => string.Create(CultureInfo.InvariantCulture, $"Lists.{call.Item1}({call.Item2})"))),
      Is.EqualTo(calls.Select(call => Convert.ToString(source.Method(call.Item1).Invoke(null, [call.Item2]), CultureInfo.InvariantCulture)).ToArray()));
  }

  /// <summary>Test design 2 and 4: a list of every element type holds more than its room, from no room on.</summary>
  [Test]
  public void AList_GrowsOverItsRoom() {
    IrType[] elements = [IrType.Bool, IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64, IrType.String];
    int[] rooms = [0, 1, 11, 12];
    var functions = new List<IrFunction>();
    foreach (var (at, element) in elements.Index())
      foreach (var room in rooms) {
        var list = L("list", IrType.List(element));
        IrExpr value = element == IrType.String ? new IrStrConst("x") : C(element, 1);
        functions.Add(Function($"F{at}R{room}", IrType.I32, [], [
          new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [I(room)])),
          .. Enumerable.Range(0, 12).Select(_ => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), value]))),
          new IrReturn(Bin(IrBinaryOp.Add, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]), new IrCollection(IrCollectionOp.ListIndexOfStrict, IrType.I32, [R(list), value])))
        ]));
      }

    var module = new IrModule("Lists", functions);
    Assert.That(Java(module, null, functions.Select(function => $"Lists.{function.Name}()")), Is.All.EqualTo("12"));
  }

  /// <summary>Test design 1 and 5: a list class has the second constructor only where a list is made with its size.</summary>
  [TestCase("var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(i);", "Lists$IntList", 2)]
  [TestCase("var l = new List<int>(); for (var i = 0; i < n; i++) if (i % 3 == 0) l.Add(i);", "Lists$IntList", 1)]
  [TestCase("var l = new List<string>(); for (var i = 0; i < n; i++) l.Add(\"a\"); foreach (var x in l) { l[0] = x; break; }", "Lists$CountedList", 2)]
  [TestCase("var l = new List<string>(); for (var i = 0; i < n; i++) if (i % 3 == 0) l.Add(\"a\"); foreach (var x in l) { l[0] = x; break; }", "Lists$CountedList", 1)]
  public void TheConstructor_IsThereWhereItIsCalled(string body, string list, int constructors) {
    var module = Legalized(CSharp($"using System.Collections.Generic; public static class Lists {{ public static int Run(int n) {{ {body} return l.Count; }} }}"));
    Assert.That(Sizes(module), Is.EqualTo(new[] { constructors - 1 }));
    Assert.That(Java(module, null, [Constructors(list), "Lists.Run(100)"]), Is.EqualTo(new[] { constructors.ToString(CultureInfo.InvariantCulture), body.Contains("% 3", StringComparison.Ordinal) ? "34" : "100" }));
  }

  /// <summary>Test design 6: no size without the passes, or without this one.</summary>
  [Test]
  public void SwitchedOff_NoListHasASize() {
    Assert.That(Sizes(Legalized(CSharp(Programs), TargetPassOptions.None)), Is.All.Zero);
    Assert.That(Sizes(Legalized(CSharp(Programs), new() { Disabled = new HashSet<string> { "O0648" } })), Is.All.Zero);
    Assert.That(Sizes(Legalized(CSharp(Programs), new() { Disabled = new HashSet<string> { "O0030" } })), Is.All.EqualTo(1));
  }

  /// <summary>Test design 7 and 8: the counter of JavaScript is an integer when the size is looked for, and a second legalization changes nothing.</summary>
  [Test]
  public void AScript_GivesItsListsASize() {
    var imported = JavaScriptFrontend.Import("Lists.mjs", "export function f(n) { n = n | 0; const a = []; for (let i = 0; i < n; ++i) a.push(i * 7 & 255); let s = 0; for (let i = 0; i < a.length; ++i) s = s * 31 + a[i] | 0; return s; }");
    var module = Legalized(imported.Module! with { Name = "Lists" });
    Assert.That(Sizes(module), Is.EqualTo(new[] { 1 }));
    Assert.That(Sizes(Legalized(module)), Is.EqualTo(new[] { 1 }));
    Assert.That(Java(module, null, ["(int)Lists.f(1)", "(int)Lists.f(2)", "(int)Lists.f(100)"]), Is.EqualTo(new[] { "0", "7", "1887714398" }));
  }

}
