using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// Region release (#3815): a procedure whose allocations all die with its call marks the top of every
/// pool, store and the table of sequences when it starts and sets them back before each exit, so its
/// temporary objects and lists no longer fill PowerBASIC's 64 KiB arrays call by call.
/// </summary>
[TestFixture]
public sealed class PowerBasicRegionTests {

  private const string Shapes = """
    public sealed class Table {
      public uint[] Entries = new uint[256];
      public List<int> Fed = new List<int>();
      public string Name = "";
      public Table(uint seed) { for (var i = 0; i < 256; ++i) this.Entries[i] = seed + (uint)i; }
      public void Feed(int value) { this.Fed.Add(value); }
      public int Result() => (int)this.Entries[this.Fed.Count];
    }
    public sealed class Item {
      public int Value;
      public Item(int value) { this.Value = value; }
    }
    public static class Demo {
      private static Table Shared = new Table(1);
      private static List<Item> Log = new List<Item>();
      public static void Remember() { var item = new Item(9); Demo.Log.Add(item); }
      public static int Instance(uint seed) { var t = new Table(seed); t.Feed(3); return t.Result(); }
      public static int Early(uint seed) { var t = new Table(seed); if (seed == 0) return 0; t.Feed(1); return t.Result(); }
      public static int Words() { var w = new List<string> { "a", "b" }; return w.Count; }
      public static List<int> Make() { var l = new List<int> { 1 }; return l; }
      public static int FeedShared() { Demo.Shared.Feed(1); return Demo.Shared.Result(); }
      public static int Pure(int x) => x * 2 + 1;
      public static int Caught(int i) { var l = new List<int> { 1 }; try { return l[i]; } catch (ArgumentOutOfRangeException) { return -1; } }
      public static int Switched(int n) { var l = new List<int> { n }; switch (n) { case 1: return 5; case 2: return 6; default: break; } return l.Count; }
      public static int Find(int n) { var l = new List<int> { n }; var i = 0; while (i < 10) { if (i == n) return i; i++; } return l.Count; }
      public static void Quit(int n) { var l = new List<int> { n }; if (n > 0) return; l.Add(1); }
      public static void Touch() { Demo.Make(); }
      public static int Rec(int n) { var l = new List<int> { n }; return n <= 0 ? l.Count : Demo.Rec(n - 1) + l.Count; }
    }
    """;

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Regions.cs", "using System;\nusing System.Collections.Generic;\nnamespace Regions;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static TargetEmission Emission(string source, PowerBasicProfile? profile = null, TargetPassOptions? passes = null) {
    var module = Imported(source);
    var problems = PowerBasicEmitter.Check(module, profile ?? PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return PowerBasicEmitter.Emit(module, profile ?? PowerBasicProfile.Default, passes ?? TargetPassOptions.Default);
  }

  private static string Emitted(string source) {
    var text = Emission(source).Files.Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    return text;
  }

  /// <summary>The names of the procedures of a text that take marks.</summary>
  private static string[] Marking(string text)
    => [.. Regex.Matches(text, @"^(?:FUNCTION|SUB) (\S+?)\(.*?^END (?:FUNCTION|SUB)$", RegexOptions.Multiline | RegexOptions.Singleline)
      .Where(match => match.Value.Contains("PlyMark", System.StringComparison.Ordinal)).Select(match => match.Groups[1].Value)];

  private static readonly string Text = Emitted(Shapes);

  /// <summary>The text of one procedure of <see cref="Text"/>, from its first line to its last.</summary>
  private static string Procedure(string name) {
    var match = Regex.Match(Text, $@"^FUNCTION {Regex.Escape(name)}\(.*?^END FUNCTION$", RegexOptions.Multiline | RegexOptions.Singleline);
    Assert.That(match.Success, Is.True, $"no FUNCTION {name} in\n{Text}");
    return match.Value;
  }

  [Test]
  public void ARegion_MarksTheTopsItReachesAfterItsDeclarations_AndSetsThemBackAtItsEnd() {
    var instance = Procedure("Instance&");
    Assert.That(instance, Does.Contain("PlyMarkTopTable AS LONG").And.Contain("PlyMarkELongTop AS LONG").And.Contain("PlyMarkSeqTop AS LONG"));
    Assert.That(instance, Does.Contain("  PlyMarkTopTable = PlyTopTable\n").And.Contain("  PlyMarkSeqTop = PlySeqTop\n"));
    var tail = instance[instance.IndexOf("  Instance& = TableResult&(tmp3)\n", System.StringComparison.Ordinal)..];
    Assert.That(tail.Split('\n')[1..^2], Is.EquivalentTo(new[] {
      "  CALL PlyFreeTable(PlyMarkTopTable)", "  PlyELongTop = PlyMarkELongTop", "  PlyEDwordTop = PlyMarkEDwordTop"
    }));
    // the pool of items and the store of strings are nothing Instance& or what it calls touches
    Assert.That(instance, Does.Not.Contain("PlyMarkTopItem").And.Not.Contain("PlyMarkEStrTop"));
    Assert.That(tail, Does.EndWith("  PlySeqTop = PlyMarkSeqTop\nEND FUNCTION"));
    Assert.That(instance.IndexOf("CALL PlyInit", System.StringComparison.Ordinal), Is.LessThan(instance.IndexOf("PlyMarkTopTable = PlyTopTable", System.StringComparison.Ordinal)));
  }

  [Test]
  public void ARegion_SetsTheTopsBack_BeforeAnEarlyExit() {
    var early = Procedure("Early&");
    var exit = early.IndexOf("EXIT FUNCTION", System.StringComparison.Ordinal);
    Assert.That(exit, Is.GreaterThan(0), early);
    Assert.That(early[..exit], Does.Contain("PlySeqTop = PlyMarkSeqTop"));
  }

  [TestCase("Make&")]
  [TestCase("FeedShared&")]
  [TestCase("Pure&")]
  public void AFunctionThatIsNoRegion_KeepsItsAllocations(string name)
    => Assert.That(Procedure(name), Does.Not.Contain("PlyMark"));

  [Test]
  public void AReleasedObject_IsZeroed_AndItsStringsEmptied() {
    Assert.That(Text, Does.Contain("SUB PlyFreeTable(BYVAL m AS LONG)\n  DO WHILE PlyTopTable > m\n    PlyObjTable(PlyTopTable).PlyTag = 0\n"));
    Assert.That(Text, Does.Contain("    PlyStrTableName_(PlyTopTable) = \"\"\n    PlyTopTable = PlyTopTable - 1\n  LOOP\nEND SUB"));
  }

  [Test]
  public void AReleasedString_IsEmptied()
    => Assert.That(Text, Does.Contain("SUB PlyLFreeStr(BYVAL m AS LONG)\n  DO WHILE PlyEStrTop > m\n    PlyEStrTop = PlyEStrTop - 1\n    PlyEStr(PlyEStrTop) = \"\"\n  LOOP\nEND SUB"));

  /// <summary>A new array takes its elements as the store has them, so what a region releases of a store that makes one is set to 0 again.</summary>
  [Test]
  public void AReleasedNumber_IsZeroed_WhereAnArrayOfTheStoreIsMadeByItsLength() {
    var text = Emitted("""
      public sealed class Buffer {
        public uint[] Data;
        public List<int> Fed = new List<int>();
        public Buffer(int n) { var data = new uint[n]; this.Data = data; }
      }
      public static class Demo {
        public static int Sum(uint v) { var b = new Buffer(4); b.Data[0] += v; b.Fed.Add(1); return (int)b.Data[0]; }
      }
      """);
    Assert.That(text, Does.Contain("SUB PlyLFreeDword(BYVAL m AS LONG)\n  DO WHILE PlyEDwordTop > m\n    PlyEDwordTop = PlyEDwordTop - 1\n    PlyEDword(PlyEDwordTop) = 0\n  LOOP\nEND SUB"));
    Assert.That(text, Does.Contain("  CALL PlyLFreeDword(PlyMarkEDwordTop)\n"));
    // the elements of a list are written before they are read
    Assert.That(text, Does.Contain("  PlyELongTop = PlyMarkELongTop\n").And.Not.Contain("PlyLFreeLong"));
  }

  [Test]
  public void AProcedureWithATry_SetsTheTopsBack_OnTheWayAnErrorLeavesIt() {
    var body = Procedure("CaughtBody&");
    var pass = body.IndexOf("PlyPending = -1", System.StringComparison.Ordinal);
    Assert.That(pass, Is.GreaterThan(0), body);
    Assert.That(body[pass..], Does.Contain("PlySeqTop = PlyMarkSeqTop\nEND FUNCTION"));
    Assert.That(body.IndexOf("PlyMarkSeqTop = PlySeqTop", System.StringComparison.Ordinal), Is.LessThan(body.IndexOf("ON ERROR GOTO", System.StringComparison.Ordinal)));
    Assert.That(Procedure("Caught&"), Does.Not.Contain("PlyMark"));
  }

  [Test]
  public void ARecursiveRegion_SetsTheTopsBack_AtEveryLevel()
    => Assert.That(Procedure("Rec&"), Does.Contain("PlyMarkSeqTop = PlySeqTop").And.EndWith("PlySeqTop = PlyMarkSeqTop\nEND FUNCTION"));

  [Test]
  public void TheOptReport_NamesEveryRegion_AndWhyEveryOtherAllocatingFunctionIsNone() {
    var lines = Emission(Shapes).Applications.Where(application => application.Id == "O0503").Select(application => application.ToString()).ToList();
    Assert.That(lines, Has.Some.StartsWith("O0503 region release: region: Instance released PlyTopTable"));
    Assert.That(lines, Has.Some.EqualTo("O0503 region release: region: Make kept: returns a reference"));
    Assert.That(lines, Has.Some.EqualTo("O0503 region release: region: Remember kept: grows a list older than the call"));
    Assert.That(lines, Has.Some.StartsWith("O0503 region release: region: FeedShared kept: "));
    Assert.That(lines, Has.None.Contains("region: Pure "));
  }

  [Test]
  public void BothDialects_HaveTheSameRegions() {
    var pb35 = Marking(Emission(Shapes, PowerBasicProfile.Pb35).Files.Single().Content.Replace("\r\n", "\n"));
    var pb36 = Marking(Emission(Shapes, PowerBasicProfile.Pb36).Files.Single().Content.Replace("\r\n", "\n"));
    Assert.That(pb35, Is.EquivalentTo(new[] { "Instance&", "Early&", "Words&", "CaughtBody&", "Rec&", "Switched&", "Find&", "Quit", "Touch" }));
    Assert.That(pb36, Is.EquivalentTo(pb35));
  }

  [Test]
  public void DisablingO0503_OrEveryOptimization_KeepsEveryAllocation() {
    foreach (var passes in new[] { new TargetPassOptions { Disabled = new HashSet<string> { "O0503" } }, TargetPassOptions.None }) {
      var emission = Emission(Shapes, null, passes);
      Assert.That(emission.Files.Single().Content, Does.Not.Contain("PlyMark").And.Not.Contain("PlyFree"));
      Assert.That(emission.Applications.Select(application => application.Id), Has.None.EqualTo("O0503"));
    }
  }

  [TestCase("FUNCTION", "Switched&")]
  [TestCase("FUNCTION", "Find&")]
  [TestCase("SUB", "Quit")]
  public void EveryEarlyExit_IsPrecededByTheRollback(string kind, string name) {
    var match = Regex.Match(Text, $@"^{kind} {Regex.Escape(name)}\(.*?^END {kind}$", RegexOptions.Multiline | RegexOptions.Singleline);
    Assert.That(match.Success, Is.True, Text);
    var exits = Regex.Matches(match.Value, $@"^\s*EXIT {kind}$", RegexOptions.Multiline);
    Assert.That(exits, Is.Not.Empty, match.Value);
    foreach (Match exit in exits)
      Assert.That(match.Value[..exit.Index].TrimEnd(), Does.EndWith("PlySeqTop = PlyMarkSeqTop"), match.Value);
    Assert.That(match.Value, Does.EndWith($"PlySeqTop = PlyMarkSeqTop\nEND {kind}"));
  }

  [Test]
  public void TheMarks_AreDeclaredOnALocalLineOfTheirOwn_BeforeTheProcedures()
    => Assert.That(Procedure("Instance&"), Does.StartWith("FUNCTION Instance&(BYVAL seed AS DWORD)\n  LOCAL PlyMarkTopTable AS LONG, ").And.Contain("\n  LOCAL t AS LONG"));

  [Test]
  public void ARegionThatOnlyAllocatesNativeArrays_HasNothingToMark() {
    var text = Emitted("public static class Demo { public static int Native(int n) { var a = new int[3]; a[0] = n; return a[0]; } }");
    Assert.That(text, Does.Not.Contain("PlyMark"));
  }

  [Test]
  public void ARegionThatOnlyAllocatesNativeArrays_HasNothingToMark_NextToOneThatUsesAList() {
    var text = Emitted("""
      using System.Collections.Generic;
      public static class Demo {
        public static int Native(int n) { var a = new int[3]; a[0] = n; return a[0]; }
        public static int Listed(int n) { var l = new List<int>(); l.Add(n); return l[0]; }
      }
      """);
    Assert.That(Marking(text), Is.EqualTo(new[] { "Listed&" }), text);
  }

  /// <summary>
  /// A function value (#3744) may keep what it is given, so who makes or calls one is no region, nor who calls that; the lambda's
  /// own procedure releases what dies with it.
  /// </summary>
  [Test]
  public void AFunctionThatCallsAFunctionValue_KeepsItsAllocations_AndTheLambdaReleasesItsOwn() {
    const string source = """
      public static class Demo {
        private static int Apply(Func<int, int> f, int n) => f(n);
        public static int Applied(int n) {
          var l = new List<int> { n };
          return Demo.Apply(x => { var t = new List<int> { x, n }; return t[0] * 10 + t.Count; }, n + 1) + l[0];
        }
        public static int Outer(int n) { var l = new List<int> { n }; return Demo.Applied(n) + l[0]; }
      }
      """;
    var emission = Emission(source);
    var marking = Marking(emission.Files.Single().Content.Replace("\r\n", "\n"));
    Assert.That(marking, Is.EqualTo(new[] { "AppliedFn1&" }), emission.Files.Single().Content);
    var report = emission.Applications.Where(application => application.Id == "O0503").Select(application => application.Detail).ToList();
    Assert.That(report, Has.Some.StartsWith("region: AppliedFn1 released "));
    Assert.That(report, Has.Some.StartsWith("region: Applied kept: ").And.Some.StartsWith("region: Outer kept: calls 'Applied'"));
  }

  [Test]
  public void AModuleWithoutARegion_IsWrittenAsBefore() {
    var text = Emitted("public static class Demo { public static int Pure(int x) => x * 2 + 1; }");
    Assert.That(text, Does.Not.Contain("PlyMark").And.Not.Contain("PlyFree"));
  }

}
