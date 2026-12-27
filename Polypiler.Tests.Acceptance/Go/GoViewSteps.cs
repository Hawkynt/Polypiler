using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-views.feature</c> (#2950): the fixtures of the views and
/// a method per element type and pair of types, vetted, built and run by the pinned go, and compared with
/// what the C# compiler's build and node give and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: views")]
public sealed class GoViewSteps {

  /// <summary>The calls of the JavaScript fixtures with the value node gives and the bytes it leaves.</summary>
  private static readonly Dictionary<string, (PrototypeCall Call, string Value)[]> Scripts = new() {
    ["views.mjs"] = [
      (new("word", [SpanFixtures.D]), "84148994 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("tail", [SpanFixtures.D]), "54 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("lengths", [SpanFixtures.D]), "[3,0,4,11] | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("sliceVsSub", [SpanFixtures.D]), "[0,99] | [99,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("copied", [SpanFixtures.D, 0]), "105 | [0,1,2,3,7,7,7,7,7,7,7,7,7,7,14,15]"),
      (new("copied", [SpanFixtures.D, 2]), "113 | [2,3,4,5,7,7,7,7,7,7,7,7,7,7,14,15]"),
      (new("copied", [SpanFixtures.D, -3]), "105 | [0,1,2,3,7,7,7,7,7,7,7,7,7,7,14,15]"),
      (new("copied", [SpanFixtures.D, 12]), "153 | [12,13,14,15,7,7,7,7,7,7,7,7,7,7,14,15]"),
      (new("copied", [SpanFixtures.D, 14]), "133 | [14,15,2,3,7,7,7,7,7,7,7,7,7,7,14,15]"),
      (new("copied", [SpanFixtures.D, 16]), "105 | [0,1,2,3,7,7,7,7,7,7,7,7,7,7,14,15]")
    ],
    ["window.mjs"] = [
      (new("windowSum", [SpanFixtures.D, 4, 4]), "22 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("windowSum", [SpanFixtures.D, 14, 5]), "29 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("shared", [SpanFixtures.D]), "193080 | [0,1,2,3,80,100,6,7,8,9,10,11,12,13,14,15]"),
      (new("narrowed", [SpanFixtures.D, 1, 3]), "2011 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("narrowed", [SpanFixtures.D, 3, 1]), "0 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("narrowed", [SpanFixtures.D, -3, 9]), "3018 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]"),
      (new("loops", [SpanFixtures.D]), "57 | [0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15]")
    ]
  };

  /// <summary>The element types: the name in C#, the size, and the part of the name <c>BinaryPrimitives</c> uses for one of more than a byte.</summary>
  private static readonly (string Name, int Size, string? Access)[] Elements = [
    ("sbyte", 1, null), ("byte", 1, null), ("short", 2, "Int16"), ("ushort", 2, "UInt16"), ("int", 4, "Int32"),
    ("uint", 4, "UInt32"), ("long", 8, "Int64"), ("ulong", 8, "UInt64"), ("float", 4, "Single"), ("double", 8, "Double")
  ];

  /// <summary>17 bytes whose patterns are negative, positive and, as floating-point numbers, finite, a NaN and an infinity.</summary>
  private static byte[] Raw => [0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0x02, 0x83, 0x44, 0x00, 0x00, 0x80, 0x7F, 0x00, 0x00, 0xF0, 0xFF, 0x5A];

  /// <summary>A class with the operations on every element type, which the C# compiler builds as well.</summary>
  private static string Source() {
    var text = new StringBuilder("using System;\nusing System.Buffers.Binary;\nusing System.Runtime.InteropServices;\npublic static class Views {\n");
    foreach (var (type, _, access) in Elements) {
      text.Append($$"""
          public static {{type}}[] Fill_{{type}}({{type}} x, int start, int n) { var a = new {{type}}[5]; Span<{{type}}> v = a; v.Fill(x); v.Slice(start, n).Clear(); v.Slice(4).Fill(x); return a; }
          public static bool TryCopy_{{type}}({{type}}[] a, {{type}}[] b) { return a.AsSpan().TryCopyTo(b); }
          public static {{type}}[] Copy_{{type}}({{type}}[] a, int from, int to) { a.AsSpan(from).CopyTo(a.AsSpan(to)); return a.AsSpan(from).ToArray(); }
          public static bool Equal_{{type}}({{type}}[] a, {{type}}[] b) { return a.AsSpan().SequenceEqual(b); }

        """);
      foreach (var (other, _, _) in Elements.Where(entry => entry.Name != type))
        text.Append($$"""
            public static {{other}}[] Cast_{{type}}_{{other}}({{type}}[] a) { ReadOnlySpan<{{other}}> v = MemoryMarshal.Cast<{{type}}, {{other}}>(a.AsSpan()); return v.ToArray(); }

          """);

      if (access is not null)
        foreach (var order in new[] { "LittleEndian", "BigEndian" })
          text.Append($$"""
              public static {{type}} Load_{{type}}_{{order}}(byte[] d, int i) { ReadOnlySpan<byte> v = d; return BinaryPrimitives.Read{{access}}{{order}}(v.Slice(i)); }
              public static void Store_{{type}}_{{order}}(byte[] d, int i, {{type}} x) { Span<byte> v = d; BinaryPrimitives.Write{{access}}{{order}}(v.Slice(i), x); }

            """);
    }

    return text.Append("}\n").ToString();
  }

  private static IEnumerable<PrototypeCall> SourceCalls(Func<string, Type> elementOf) {
    foreach (var (type, size, access) in Elements) {
      var element = elementOf(type);
      object Value(double number) => Convert.ChangeType(number, element, System.Globalization.CultureInfo.InvariantCulture);
      Array Of(params double[] numbers) {
        var array = Array.CreateInstance(element, numbers.Length);
        for (var index = 0; index < numbers.Length; ++index)
          array.SetValue(Value(numbers[index]), index);

        return array;
      }

      yield return new("Fill_" + type, [Value(7), 1, 2]);
      yield return new("Fill_" + type, [Value(7), 1, 4]);
      yield return new("Fill_" + type, [Value(7), 1, 5]);
      yield return new("TryCopy_" + type, [Of(1, 2), Of(3, 4, 5)]);
      yield return new("TryCopy_" + type, [Of(1, 2), Of(3, 4)]);
      yield return new("TryCopy_" + type, [Of(1, 2), Of(3)]);
      yield return new("Copy_" + type, [Of(1, 2, 3, 4), 2, 1]);
      yield return new("Copy_" + type, [Of(1, 2, 3, 4), 1, 1]);
      yield return new("Copy_" + type, [Of(1, 2, 3, 4), 1, 2]);
      yield return new("Copy_" + type, [Of(1, 2, 3, 4), 4, 0]);
      yield return new("Equal_" + type, [Of(1, 2), Of(1, 2)]);
      yield return new("Equal_" + type, [Of(1, 2), Of(1, 3)]);
      yield return new("Equal_" + type, [Of(1, 2), Of(1)]);
      yield return new("Equal_" + type, [Of(), Of()]);
      foreach (var count in new[] { 16 / size, 16 / size - 1, 1, 0 }) {
        var array = Array.CreateInstance(element, count);
        Buffer.BlockCopy(Raw, 0, array, 0, count * size);
        foreach (var (other, _, _) in Elements.Where(entry => entry.Name != type))
          yield return new($"Cast_{type}_{other}", [array]);
      }

      if (access is not null)
        foreach (var order in new[] { "LittleEndian", "BigEndian" })
          foreach (var at in new[] { 0, 4, 17 - size, 18 - size, 17, 18, -1 }) {
            yield return new($"Load_{type}_{order}", [Raw, at]);
            yield return new($"Store_{type}_{order}", [Raw, at, Value(100)]);
          }
    }
  }

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];

  [Given("^the C# fixture \"(.*)\"$")]
  public void TheFixture(string file) {
    this._module = SpanFixtures.Imported(file);
    var (type, calls) = file switch {
      "Spans" => (file, SpanFixtures.Calls()),
      "MemoryHolder" => (SpanFixtures.Holder, SpanFixtures.HolderCalls()),
      _ => (file, [new("Compute", [SpanFixtures.Wikipedia, 5, 9]), new("Compute", [SpanFixtures.Wikipedia, 5, 16]), new("Compute", [SpanFixtures.Wikipedia, 20, 0])])
    };
    this._cases = [.. calls.Select(call => (call, SpanFixtures.DotNet(type, call)))];
  }

  [Given("^the C# methods of the views of every element type$")]
  public void TheMethods() {
    var source = Source();
    this._module = PrototypeFixture.Import("Views.cs", source);
    var compiled = GeneratedCSharp.CompileSource(source);
    this._cases = [.. SourceCalls(type => compiled.Method("Fill_" + type).GetParameters()[0].ParameterType)
      .Select(call => (call, SpanFixtures.Outcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the JavaScript fixture \"(.*)\"$")]
  public void TheScript(string file) {
    var imported = JavaScriptFrontend.Import(file, File.ReadAllText(SpanFixtures.PathOf(file)));
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._cases = [.. Scripts[file]];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^a function that reads a volatile view$")]
  public void AVolatileView() {
    var view = new IrLocal("v", IrType.Span(IrType.I32).Volatile());
    this._module = new("M", [new("f", true, IrType.I32, [view], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrLocalRef(view), new IrConst(IrType.I32, 0)))]))]);
  }

  [When("^it is translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void Gives() => this.Runs(this._cases);

  [Then("^F of 16 bytes and (\\d+) gives (\\d+)$")]
  public void Gives(int n, string value) => this.Runs([(new("F", [SpanFixtures.D, n]), $"{value} | {PrototypeFixture.Show(SpanFixtures.D)}")]);

  [Then("^F of 16 bytes and (\\d+) traps with an argument out of range$")]
  public void Traps(int n) => this.Runs([(new("F", [SpanFixtures.D, n]), PrototypeFixture.Trap(IrTrap.ArgumentOutOfRange))]);

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

  private void Runs(IReadOnlyList<(PrototypeCall Call, string Value)> cases) {
    Assert.That(cases, Is.Not.Empty);
    var calls = cases.Select(entry => entry.Call).ToList();
    string[] values = [.. cases.Select(entry => $"{entry.Call}: {entry.Value}")];
    Assert.That(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}"), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(values), "go");
  }

}
