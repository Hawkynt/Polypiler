using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// Function values without closures (#3744): every place that makes one has a tag, a lambda becomes a
/// procedure that takes its captures in front of its parameters, a closure is a record of a pool that
/// holds the tag and the captures, and a call goes through one procedure per shape of signature, a
/// <c>SELECT CASE</c> on the tag.
/// </summary>
[TestFixture]
public sealed class PowerBasicFunctionValueTests {

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Functions.cs", "using System;\nnamespace Functions;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Emitted(string source) {
    var module = Imported(source);
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("Functions", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    return text;
  }

  private static string Problems(string source) => string.Join("\n", PowerBasicEmitter.Check(Imported(source), PowerBasicProfile.Default).Select(problem => problem.ToString()));

  private const string Absorber = """
    public sealed class Absorber {
      private readonly Action<int> _block;
      public Absorber(Action<int> block) { this._block = block; }
      public void Feed(int value) { this._block(value); }
    }
    public sealed class Summer {
      private int _sum;
      private readonly Absorber _absorber;
      public Summer() { this._absorber = new Absorber(value => this.Add(value)); }
      private void Add(int value) { this._sum += value; }
      public void Feed(int value) { this._absorber.Feed(value); }
      public int Sum() => this._sum;
    }
    public static class Demo {
      public static int Run(int a, int b) {
        var summer = new Summer();
        summer.Feed(a);
        summer.Feed(b);
        return summer.Sum();
      }
    }
    """;

  [Test]
  public void ALambdaOfAField_IsLiftedWithItsCapture_AndCalledThroughTheTag() {
    var text = Emitted(Absorber);
    Assert.That(text, Does.Contain("TYPE PlyRecClosure\n  PlyTag AS INTEGER\n  captured1 AS LONG\nEND TYPE"));
    Assert.That(text, Does.Contain("SUB SummerCtorFn1(BYVAL this_ AS LONG, BYVAL value AS LONG)\n  CALL SummerAdd(this_, value)"));
    Assert.That(text, Does.Contain("SUB PlyCall1(BYVAL fn AS LONG, BYVAL a1 AS LONG)\n  SELECT CASE PlyTagClosure%(fn)\n    CASE 1\n"));
    Assert.That(text, Does.Contain("CASE ELSE\n      ERROR 91"));
    Assert.That(text, Does.Contain("= PlyNewClosure&(1)"));
    Assert.That(text, Does.Contain("CALL PlyCall1("));
  }

  private const string Values = """
    public static class Demo {
      private static int Twice(int x) => 2 * x;
      private static int Apply(Func<int, int> f, int x) => f(x);
      public static int Run(int a, int b) {
        Func<int, int> add = x => x + a;
        Func<int, int> twice = Twice;
        Func<int, int>? none = null;
        return Apply(add, b) + Apply(twice, b) + (none == null ? 100 : 0);
      }
    }
    """;

  [Test]
  public void ALambda_AFunctionAndNull_AreValuesOfOneShape() {
    var text = Emitted(Values);
    Assert.That(text, Does.Contain("FUNCTION PlyCall1&(BYVAL fn AS LONG, BYVAL a1 AS LONG)"));
    Assert.That(text, Does.Contain("CASE 1\n      PlyCall1& = "));
    Assert.That(text, Does.Contain("CASE 2\n      PlyCall1& = Twice&(a1)"));
    Assert.That(text, Does.Not.Contain("captured2"));
  }

  [Test]
  public void ABoundMethod_AStringCapture_AndALambdaThatMakesOne_Translate() {
    var text = Emitted("""
      public abstract class Shape { public abstract int Area(int k); }
      public sealed class Square : Shape {
        private readonly int _side;
        public Square(int side) { this._side = side; }
        public override int Area(int k) => k * this._side;
      }
      public static class Demo {
        public static int Bound(int side, int k) { Shape shape = new Square(side); Func<int, int> area = shape.Area; return area(k); }
        public static string Text(string prefix, string name) { Func<string, string> label = text => prefix + text; return label(name); }
        public static int Nested(int a, int b) { Func<int, Func<int, int>> adder = x => y => x + y + a; return adder(b)(1); }
      }
      """);
    Assert.That(text, Does.Contain("PlyVArea&(PlyObjClosure(fn)."));
    Assert.That(text, Does.Match(@"PlyStrClosure\w*\(fn\)"));
    Assert.That(text, Does.Contain("FUNCTION PlyCall2$(BYVAL fn AS LONG, BYVAL a1 AS STRING)"));
  }

  [Test]
  public void ACaptureThatIsAssigned_IsRefused_ByName() {
    var problems = Problems("""
      public static class Demo {
        public static int Run(int a) {
          var n = a;
          Func<int> read = () => n;
          n = n + 1;
          return read();
        }
      }
      """);
    Assert.That(problems, Does.Contain("captures the variable 'n', which is assigned"));
  }

  [Test]
  public void ACaptureThatIsAnArray_IsRefused_ByName() {
    var problems = Problems("""
      public static class Demo {
        public static int Run(int[] a) {
          Func<int> first = () => a[0];
          return first();
        }
      }
      """);
    Assert.That(problems, Does.Contain("captures the variable 'a', which is an array"));
  }

  private const string Handed = """
    public sealed class Holder {
      private readonly int[] _held = new int[2];
      private readonly Action<int[]> _block;
      public Holder(Action<int[]> block) { this._block = block; }
      public int Feed(int value) { this._held[1] = value; this._block(this._held); return this._held[0]; }
    }
    public static class Demo {
      private static int[] Made(int k) => new[] { k, k + 1 };
      private static Func<int, int[]> _make = Made;
      public static int Run(int k) { var holder = new Holder(block => { block[0] = block[1] + 1; }); return holder.Feed(k); }
      public static int Second(int k) { var a = _make(k); return a[1]; }
    }
    """;

  /// <summary>#3781: an array through a function value is a handle, the caller's parameter a LONG, and so is the lambda's.</summary>
  [Test]
  public void AFunctionValueTakingAnArray_PassesItsHandle() {
    var text = Emitted(Handed);
    Assert.That(text, Does.Contain("SUB PlyCall2(BYVAL fn AS LONG, BYVAL a1 AS LONG)"));
    Assert.That(text, Does.Contain("SUB RunFn1(BYVAL block AS LONG)"), "the lambda's array is a handle too");
    Assert.That(text, Does.Contain("CALL PlyCall2(PlyObjHolder(this_).block, PlyObjHolder(this_).held)"), "the field's handle is passed as it is");
  }

  /// <summary>#3781: a function value returning an array returns the handle, whose suffix is a LONG's.</summary>
  [Test]
  public void AFunctionValueReturningAnArray_ReturnsItsHandle() {
    var text = Emitted(Handed);
    Assert.That(text, Does.Contain("FUNCTION PlyCall1&(BYVAL fn AS LONG, BYVAL a1 AS LONG)"));
    Assert.That(text, Does.Contain("PlyCall1& = Made&(a1)"));
    Assert.That(text, Does.Contain("FUNCTION Second&(BYVAL k AS LONG)\n  LOCAL a AS LONG\n"), "the array it returns lands in a handle");
  }

  /// <summary>An interface that classes of two hierarchies implement has no pool: a method bound through it is refused by name, whichever call comes first.</summary>
  [Test]
  public void AMethodBoundThroughAnInterfaceOfTwoHierarchies_IsRefused_ByName() {
    var problems = Problems("""
      public interface IArea { int Area(int k); }
      public sealed class Square : IArea { public int Area(int k) => k * k; }
      public sealed class Line : IArea { public int Area(int k) => 0; }
      public static class Demo {
        private static int Use(IArea shape) { Func<int, int> area = shape.Area; return area(2); }
        public static int Run() => Use(new Square()) + Use(new Line());
      }
      """);
    Assert.That(problems, Does.Contain("the interface 'IArea' is implemented by classes of 2 hierarchies"));
    Assert.That(problems, Does.Contain("the method 'Area' of a"));
  }

  /// <summary>A PowerBASIC caller can neither make a function value nor call one: a public signature that holds one is refused, a private one is not.</summary>
  [TestCase("public static int Apply(Func<int, int> f, int x) => f(x);", "Apply")]
  [TestCase("public static Func<int, int> Give() => x => x + 1;", "Give")]
  public void AFunctionValueInAPublicSignature_IsRefused_ByName(string member, string name) {
    Assert.That(Problems("public static class Demo { " + member + " }"), Does.Contain($"PLY1250: the public function '{name}' takes or returns a function value"));
    Assert.That(Problems("public static class Demo { " + member.Replace("public static", "private static") + " public static int Run() => 1; }"), Does.Not.Contain("takes or returns"));
  }

  /// <summary>#3781: the array a function value returns is read as the handle it is, with no variable between.</summary>
  [TestCase("return _make(k)[1];", "tmp = PlyCall1&(make, k)\n  Run_& = PlyELong(PlyAt&(tmp, 1, 9))", TestName = "AnArrayAFunctionValueReturns_IsAHandle_Element")]
  [TestCase("return _make(k).Length;", "PlyLen&(PlyCall1&(", TestName = "AnArrayAFunctionValueReturns_IsAHandle_Length")]
  [TestCase("_make(k)[1] = 5; return 0;", "tmp = PlyCall1&(make, k)\n  PlyELong(PlyAt&(tmp, 1, 9)) = 5", TestName = "AnArrayAFunctionValueReturns_IsAHandle_Store")]
  [TestCase("var a = k > 1 ? _make(k) : new int[2]; return a[0];", " = PlyLNewLong&(2)", TestName = "AnArrayAFunctionValueReturns_IsAHandle_Choice")]
  public void AnArrayAFunctionValueReturns_IsAHandle(string body, string expected) {
    var text = Emitted($$"""
      public static class Demo {
        private static int[] Made(int k) => new[] { k, k + 1 };
        private static Func<int, int[]> _make = Made;
        public static int Run(int k) { {{body}} }
      }
      """);
    Assert.That(text, Does.Contain(expected));
    Assert.That(text, Does.Not.Contain("UBOUND(PlyCall"));
  }

  /// <summary>
  /// #3781: a call may grow the array that holds the elements, whose address PowerBASIC takes before it evaluates a
  /// subscript or the value stored, so a call in an array, an index or a value runs before the statement.
  /// </summary>
  [TestCase("return Made(k)[1];", "tmp = DemoMade&(k)\n  DemoRun_& = PlyELong(PlyAt&(tmp, 1, 9))", TestName = "ACallThatMayGrowTheStore_RunsFirst_Array")]
  [TestCase("return _kept[Size(k)];", "tmp = DemoSize&(k)\n  DemoRun_& = PlyELong(PlyAt&(kept, tmp, 9))", TestName = "ACallThatMayGrowTheStore_RunsFirst_Index")]
  [TestCase("_kept[0] = Size(k); return 0;", "tmp = DemoSize&(k)\n  PlyELong(PlyAt&(kept, 0, 9)) = tmp", TestName = "ACallThatMayGrowTheStore_RunsFirst_Value")]
  public void ACallThatMayGrowTheStore_RunsFirst(string body, string expected) {
    var text = Emitted($$"""
      public sealed class Demo {
        private readonly int[] _held = new int[3];
        private int[] Held() => this._held;
        private static int[] Made(int k) { var demo = new Demo(); demo._held[0] = k; return demo.Held(); }
        private static int Size(int k) { var made = Made(k); return made[0]; }
        public static int Run(int k) { var _kept = Made(3); {{body}} }
      }
      """);
    Assert.That(text, Does.Contain(expected));
  }

  /// <summary>#3781: an array a function value returns and nothing reads lands in a LONG, whatever its elements are.</summary>
  [Test]
  public void AnArrayAFunctionValueReturns_Dropped_LandsInALong() {
    var text = Emitted("""
      public static class Demo {
        private static string[] Made(int k) => new[] { "a", "b" };
        public static int Run(int k) { Func<int, string[]> make = Made; make(k); return k; }
      }
      """);
    Assert.That(text, Does.Match(@"(?m)^\s+discard = PlyCall1&\("));
    Assert.That(text, Does.Contain("discard AS LONG"));
  }

  /// <summary>#3781: a global is a native array, so a handle of it is a copy: refused where the callee or the module writes elements.</summary>
  [TestCase("Action<int[]> f = Fill; f(_kept); return _kept[0];", TestName = "AWrittenGlobalThroughAFunctionValue_IsRefused_CalleeWrites")]
  [TestCase("Action<int[]> f = Fill; f(new int[1]); Fill(_kept); return _kept[0];", TestName = "AWrittenGlobalThroughAFunctionValue_IsRefused_PlainCallOfTheSameFunction")]
  [TestCase("Func<int[], int> f = a => { _kept[0] = 5; return a[0]; }; return f(_kept);", TestName = "AWrittenGlobalThroughAFunctionValue_IsRefused_ModuleWrites")]
  [TestCase("Func<int[], int[]> f = a => a; return f(_kept) == null ? 1 : f(_kept)[0]++;", TestName = "AWrittenGlobalThroughAFunctionValue_IsRefused_WrittenThroughTheResult")]
  public void AWrittenGlobalThroughAFunctionValue_IsRefused(string body) {
    var problems = Problems($$"""
      public static class Demo {
        private static readonly int[] _kept = new int[3];
        private static void Fill(int[] a) { a[0] = a[0] + 7; }
        public static int Run(int k) { {{body}} }
      }
      """);
    Assert.That(problems, Does.Contain("a global array the IR shares"));
  }

  /// <summary>#3781: a table nothing writes may be copied into a handle, which no program can tell from the table.</summary>
  [Test]
  public void ATableThroughAFunctionValueThatReadsIt_IsCopied() {
    var text = Emitted("""
      public static class Demo {
        private static readonly int[] _table = { 1, 2, 3 };
        public static int Run(int k) { Func<int[], int> second = a => a[1]; return second(_table) + _table[k]; }
      }
      """);
    Assert.That(text, Does.Match(@"PlyCall1&\(\w+, PlyLOfLong&\(table\w*\(\)\)\)"));
  }

}
