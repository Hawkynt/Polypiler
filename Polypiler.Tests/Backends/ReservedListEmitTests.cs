using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Backends.Msil;
using Polypiler.Tests.Backends.VisualBasic;

namespace Polypiler.Tests.Backends;

/// <summary>A list made with the room a loop fills (O0648, #4648), as each target that takes the room writes it and as it runs there.</summary>
[TestFixture]
public sealed class ReservedListEmitTests {

  private static readonly IrModule _module = Optimizer.Run(PrototypeFixture.Import("F.cs", "using System.Collections.Generic; " + PrototypeFixture.Wrap("""
    public static int[] Squares(int n) { var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(i * i); return l.ToArray(); }
    public static int[] Twice(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) { l.Add(a[i]); l.Add(i); } return l.ToArray(); }
    public static int[] Third(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i += 3) l.Add(a[i]); return l.ToArray(); }
    public static int[] Read(int[] a, uint n) { var l = new List<int>(); for (uint i = 0; i < n; i++) l.Add(a[i]); return l.ToArray(); }
    public static int[] Eight() { var l = new List<int>(); for (var i = 0; i < 8; i++) l.Add(i); return l.ToArray(); }
    """)), new OptimizerOptions { Target = RuleTarget.Neutral with { ListCapacities = true }, Verify = true }).Module;

  private static readonly int[] _given = [5, 6, 7, 8];

  private static IEnumerable<(string Function, object[] Arguments, int[] Result)> Calls => [
    ("Squares", [4], [0, 1, 4, 9]), ("Squares", [0], []), ("Squares", [-3], []),
    ("Twice", [_given], [5, 0, 6, 1, 7, 2, 8, 3]), ("Twice", [Array.Empty<int>()], []),
    ("Third", [_given], [5, 8]), ("Third", [Array.Empty<int>()], []),
    ("Read", [_given, 3u], [5, 6, 7]), ("Eight", [], [0, 1, 2, 3, 4, 5, 6, 7])
  ];

  [Test]
  public void CSharp_GivesTheConstructorTheRoom() {
    var text = CSharpEmitter.Emit(_module).Single().Content;
    foreach (var room in new[] { "(global::System.Math.Max(n, 0))", "(global::System.Math.Min(a.Length, 65536) * 2)", "((a.Length / 3) + 1)", "((int)global::System.Math.Min(n, 65536U))", "(8)" })
      Assert.That(text.Replace("65536u", "65536U", StringComparison.Ordinal), Does.Contain("new global::System.Collections.Generic.List<int>" + room));

    var compiled = GeneratedCSharp.Compile(text, checkOverflow: true);
    foreach (var (function, arguments, result) in Calls)
      Assert.That(compiled.Method(function).Invoke(null, arguments), Is.EqualTo(result), function);
  }

  [Test]
  public void VisualBasic_GivesTheConstructorTheRoom() {
    var source = VbNetFixtures.Translate(_module).Source!;
    Assert.That(source, Does.Contain("New System.Collections.Generic.List(Of Integer)(System.Math.Max(n, 0))"));
    var type = VbNetFixtures.Load(source).GetTypes().Single(candidate => candidate.GetMethod("Squares") is not null);
    foreach (var (function, arguments, result) in Calls)
      Assert.That(type.GetMethod(function)!.Invoke(null, arguments), Is.EqualTo(result), function);
  }

  [Test]
  public void Msil_CallsTheConstructorWithTheRoom() => MsilTestHarness.WithLoadedAssembly(_module, assembly => {
    var type = assembly.GetTypes().Single(candidate => candidate.GetMethod("Squares") is not null);
    foreach (var (function, arguments, result) in Calls)
      Assert.That(type.GetMethod(function)!.Invoke(null, arguments), Is.EqualTo(result), function);
  });

  [TestCase("n.max(0) as usize")]
  [TestCase("a.len().min(65536) * 2")]
  [TestCase("a.len() / 3 + 1")]
  [TestCase("n.min(65536) as usize")]
  [TestCase("8")]
  public void Rust_MakesAVectorWithTheRoom(string room)
    => Assert.That(RustCrates.ModuleText(RustCrates.Emit(_module)), Does.Contain($"Vec::with_capacity({room})"));

}
