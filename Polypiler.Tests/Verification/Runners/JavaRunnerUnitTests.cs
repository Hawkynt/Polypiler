using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>
/// The Java runner (#713) without a toolchain: the trap table, the signatures a declaration gives, the
/// driver it generates, the JUnit reports it reads, and what it makes of the results of its plans - a
/// build, a rejection, a protocol error, a crash, a test run - which a scripted cross-language runner replays.
/// </summary>
[TestFixture]
public sealed class JavaRunnerUnitTests {

  private sealed class Scripted(params RunResult[] results) : ICrossLanguageRunner {

    private int _next;

    public List<RunPlan> Plans { get; } = [];

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Add(plan);
      return Task.FromResult(results[Math.Min(this._next++, results.Length - 1)]);
    }

  }

  private static RunResult Result(RunOutcome outcome, int exitCode, string stdout = "", string stderr = "", params Diagnostic[] diagnostics)
    => new(outcome, exitCode, Encoding.UTF8.GetBytes(stdout), Encoding.UTF8.GetBytes(stderr), TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, diagnostics);

  private static RunResult BuildFailed(string output)
    => Result(RunOutcome.BuildFailed, -1, "", "", Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "javac", 1) with { Cause = output });

  private static RunResult Built(params (string Name, string Text)[] files)
    => Result(RunOutcome.Completed, 0) with { Collected = files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Text), StringComparer.Ordinal) };

  private static readonly CallSignature _ints = new([new("a", ImageType.I32, ParameterMode.In), new("b", ImageType.I32, ParameterMode.In)], ImageType.I32);

  private const string Add = "package demo;\n\npublic final class M {\n  public static int add(int a, int b) { return a + b; }\n}\n";

  private static RunnerInput Input(string source, CallSignature? signature = null, string export = "M.add", string profile = "java/17")
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["M.java"] = Encoding.UTF8.GetBytes(source), ["notes.txt"] = new byte[] { 1 } }, export, signature ?? _ints, profile, TrustLevel.Trusted);

  private static JavaMethod Derive(string source, string export, int count) => JavaSignatures.Derive([source], export, count);

  private string _workspace = "";

  [SetUp]
  public void Create() => this._workspace = Directory.CreateTempSubdirectory("polypiler-java-unit-").FullName;

  [TearDown]
  public void Delete() => Directory.Delete(this._workspace, true);

  // ---- trap table ----

  [TestCase(new[] { "ArithmeticException" }, "/ by zero", TrapKind.DivideByZero)]
  [TestCase(new[] { "ArithmeticException" }, "integer overflow", TrapKind.Overflow)]
  [TestCase(new[] { "ArithmeticException" }, "long overflow", TrapKind.Overflow)]
  [TestCase(new[] { "ArithmeticException" }, null, TrapKind.Overflow)]
  [TestCase(new[] { "ArrayIndexOutOfBoundsException", "IndexOutOfBoundsException" }, "Index 3 out of bounds for length 3", TrapKind.Bounds)]
  [TestCase(new[] { "StringIndexOutOfBoundsException", "IndexOutOfBoundsException" }, "index 6", TrapKind.Bounds)]
  [TestCase(new[] { "IndexOutOfBoundsException" }, null, TrapKind.Bounds)]
  [TestCase(new[] { "NullPointerException" }, null, TrapKind.Null)]
  [TestCase(new[] { "NumberFormatException", "IllegalArgumentException" }, "x", TrapKind.InvalidArgument)]
  [TestCase(new[] { "NegativeArraySizeException" }, "-1", TrapKind.InvalidArgument)]
  public void TrapTable_ClassifiesTheJvmsExceptions(string[] hierarchy, string? message, TrapKind trap) {
    var (classified, name) = JavaTraps.Classify(hierarchy, message);
    Assert.That((classified.Kind, name), Is.EqualTo((trap, hierarchy[0])));
  }

  [Test]
  public void TrapTable_GivesEveryOtherExceptionItsName() {
    Assert.Multiple(() => {
      Assert.That(JavaTraps.Classify(["IllegalStateException", "RuntimeException"], "odd").Trap.ToString(), Is.EqualTo("other:IllegalStateException"));
      Assert.That(JavaTraps.Classify(["StackOverflowError"], null).Trap.ToString(), Is.EqualTo("other:StackOverflowError"));
      Assert.Throws<ArgumentException>(() => JavaTraps.Classify([], null));
      Assert.Throws<ArgumentNullException>(() => JavaTraps.Classify(null!, null));
    });
  }

  // ---- signatures ----

  [TestCase("byte", "i8")]
  [TestCase("short", "i16")]
  [TestCase("int", "i32")]
  [TestCase("long", "i64")]
  [TestCase("boolean", "bool")]
  [TestCase("char", "char16")]
  [TestCase("float", "f32")]
  [TestCase("double", "f64")]
  [TestCase("String", "utf16")]
  [TestCase("java.lang.String", "utf16")]
  [TestCase("byte[]", "bytes")]
  [TestCase("byte [ ]", "bytes")]
  [TestCase("short[]", "seq<i16>")]
  [TestCase("int[]", "seq<i32>")]
  [TestCase("int...", "seq<i32>")]
  [TestCase("long[]", "seq<i64>")]
  [TestCase("boolean[]", "seq<bool>")]
  [TestCase("char[]", "seq<char16>")]
  [TestCase("float[]", "seq<f32>")]
  [TestCase("double[]", "seq<f64>")]
  public void Signatures_MapTheJavaTypes(string java, string image) => Assert.That(JavaSignatures.ImageOf(java)!.ToString(), Is.EqualTo(image));

  [TestCase("Integer")]
  [TestCase("Object")]
  [TestCase("java.util.List<Integer>")]
  [TestCase("int[][]")]
  [TestCase("String[]")]
  [TestCase("byte[][]")]
  [TestCase("void")]
  public void Signatures_HaveNoImageOfOtherTypes(string java) => Assert.That(JavaSignatures.ImageOf(java), Is.Null);

  [Test]
  public void Derive_FindsTheStaticMethodOfTheClass() {
    var method = Derive(Add, "M.add", 2);
    Assert.Multiple(() => {
      Assert.That((method.Package, method.Class, method.Name), Is.EqualTo(("demo", "M", "add")));
      Assert.That(method.Signature.ToString(), Is.EqualTo(_ints.ToString()));
      Assert.That(Derive(Add, "add", 2).Class, Is.EqualTo("M"));
      Assert.That(Derive(Add, "demo.M.add", 2).Class, Is.EqualTo("M"));
      Assert.That(JavaSignatures.PackageOf(Add), Is.EqualTo("demo"));
      Assert.That(JavaSignatures.PackageOf("/* package no; */ class M { }"), Is.Null);
    });
  }

  [Test]
  public void Derive_ReadsPastCommentsStringsAndAnnotations() {
    const string source = """"
      // public static int add(int a) { }
      /* } { */
      final class M {
        private static final String BRACES = "}{\"";
        private static final char BRACE = '}';
        private static final String BLOCK = """
          } static int add(int a) {
          """;
        int instance(int a) { return a; }
        @SuppressWarnings("unused")
        static synchronized long add(final int a, @Deprecated int... rest) { return a; }
        static void run() {
          class Local { static int add(int a, int b) { return a; } }
        }
      }
      """";
    var method = Derive(source, "M.add", 2);
    Assert.Multiple(() => {
      Assert.That(method.Signature.ToString(), Is.EqualTo(new CallSignature([new("a", ImageType.I32, ParameterMode.In), new("rest", ImageType.Seq(ImageType.I32), ParameterMode.In)], ImageType.I64).ToString()));
      Assert.That(Derive(source, "M.run", 0).Result, Is.Null);
      Assert.Throws<JavaExportException>(() => Derive(source, "M.instance", 1));
    });
  }

  [Test]
  public void Derive_MakesRecordsAndEnumsOfTheUnit() {
    const string source = """
      package shapes;
      public final class Outer {
        public record Point(int x, long y, String label) { }
        public record Box(Point corner, Colour colour) { }
        public enum Colour { RED, GREEN }
        public static Box box(Point p, Colour c) { return new Box(p, c); }
        public static Point echo(Outer.Point p) { return p; }
      }
      """;
    var method = Derive(source, "Outer.box", 2);
    Assert.Multiple(() => {
      Assert.That(method.Parameters[0].Type.Name, Is.EqualTo("shapes.Outer.Point"));
      Assert.That(method.Parameters[0].Type.Image.ToString(), Is.EqualTo("record{x:i32,y:i64,label:utf16}"));
      Assert.That(method.Parameters[1].Type.Name, Is.EqualTo("shapes.Outer.Colour"));
      Assert.That(method.Parameters[1].Type.Image.ToString(), Is.EqualTo("enum<i32>"));
      Assert.That(method.Result!.Image.ToString(), Is.EqualTo("record{corner:record{x:i32,y:i64,label:utf16},colour:enum<i32>}"));
      Assert.That(method.Result.Components, Has.Count.EqualTo(2));
      Assert.That(method.Result.IsReference, Is.True);
      Assert.That(method.Parameters[0].Type.Components[0].IsReference, Is.False);
      Assert.That(Derive(source, "Outer.echo", 1).Parameters[0].Type.Name, Is.EqualTo("shapes.Outer.Point"));
    });
  }

  [Test]
  public void Derive_NamesTheProblemOfAnExport() {
    Assert.Multiple(() => {
      Assert.That(Problem(Add, "M.sub", 2), Is.EqualTo(JavaExportProblem.Missing));
      Assert.That(Problem(Add, "N.add", 2), Is.EqualTo(JavaExportProblem.Missing));
      Assert.That(Problem(Add, "M.add", 3), Is.EqualTo(JavaExportProblem.Missing));
      Assert.That(Problem("class M { static int f(int a) { return a; } static long f(long a) { return a; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.Ambiguous));
      Assert.That(Problem("class M { static int f(int a) { return a; } } class N { static int f(int a) { return a; } }", "f", 1), Is.EqualTo(JavaExportProblem.Ambiguous));
      Assert.That(Problem("class M { static int f(Integer a) { return a; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M { static Object f(int a) { return a; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M { record R(Object o) { } static R f(int a) { return null; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M { record R() { } static R f(int a) { return null; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M { interface I { } static I f(int a) { return null; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M { record R(int a) { } } class N { record R(int a) { } static R f(int a) { return null; } }", "N.f", 1), Is.Null, "the record of the owner wins over a namesake");
      Assert.That(Problem("class M { static int f(a) { return 1; } }", "M.f", 1), Is.EqualTo(JavaExportProblem.NoImage));
      Assert.That(Problem("class M", "M.f", 0), Is.EqualTo(JavaExportProblem.Missing));
    });

    static JavaExportProblem? Problem(string source, string export, int count) {
      try {
        Derive(source, export, count);
        return null;
      } catch (JavaExportException exception) {
        return exception.Problem;
      }
    }
  }

  [Test]
  public void Derive_PicksTheOverloadOfTheParameterCount() {
    const string source = "class M { static int f(int a) { return a; } static int f(int a, int b) { return a; } static String s(String t) { return t; } }";
    Assert.Multiple(() => {
      Assert.That(Derive(source, "M.f", 2).Parameters, Has.Count.EqualTo(2));
      Assert.That(Derive(source, "M.s", 1).Result!.Name, Is.EqualTo("String"));
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.Derive(null!, "M.f", 0));
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.Derive([], null!, 0));
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.ImageOf(null!));
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.PackageOf(null!));
    });
  }

  [Test]
  public void Agree_AllowsWhatJavaCannotSay() {
    var array = Derive("class M { static int[] f(int[] a, String s, long n) { return a; } }", "M.f", 3);
    CallSignature Signature(ImageType a, ParameterMode mode, ImageType s, ImageType n, ImageType? result)
      => new([new("a", a, mode), new("s", s, ParameterMode.In), new("n", n, ParameterMode.In)], result);
    var seq = ImageType.Seq(ImageType.I32);
    Assert.Multiple(() => {
      Assert.That(JavaSignatures.Agree(array.Signature, array), Is.True);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.InOut, ImageType.Utf16, ImageType.U64, ImageType.Opt(ImageType.Seq(ImageType.U32))), array), Is.True);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.In, ImageType.Opt(ImageType.Utf16), ImageType.I64, seq), array), Is.True);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.In, ImageType.Utf16, ImageType.U32, seq), array), Is.False);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.In, ImageType.Utf16, ImageType.Opt(ImageType.I64), seq), array), Is.False);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.Out, ImageType.Utf16, ImageType.I64, seq), array), Is.False);
      Assert.That(JavaSignatures.Agree(Signature(ImageType.Seq(ImageType.I64), ParameterMode.In, ImageType.Utf16, ImageType.I64, seq), array), Is.False);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.In, ImageType.Utf8, ImageType.I64, seq), array), Is.False);
      Assert.That(JavaSignatures.Agree(Signature(seq, ParameterMode.In, ImageType.Utf16, ImageType.I64, null), array), Is.False);
      Assert.That(JavaSignatures.Agree(new([new("a", seq, ParameterMode.In)], seq), array), Is.False);
      var scalar = Derive(Add, "M.add", 2);
      Assert.That(JavaSignatures.Agree(new([new("a", ImageType.I32, ParameterMode.InOut), new("b", ImageType.I32, ParameterMode.In)], ImageType.I32), scalar), Is.False);
      Assert.That(JavaSignatures.Agree(new([new("a", ImageType.I32, ParameterMode.In), new("b", ImageType.I32, ParameterMode.In)], null), scalar), Is.False);
      var none = Derive("class M { static void f() { } }", "M.f", 0);
      Assert.That(JavaSignatures.Agree(new([], ImageType.I32), none), Is.False);
      Assert.That(JavaSignatures.Agree(new([], null), none), Is.True);
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.Agree(null!, none));
      Assert.Throws<ArgumentNullException>(() => JavaSignatures.Agree(_ints, null!));
    });
  }

  [Test]
  public void Agree_ComparesRecordsFieldByField() {
    var method = Derive("class M { record P(int x, String s) { } static P f(P p) { return p; } }", "M.f", 1);
    ImageType Record(string first, ImageType type, ImageType s) => ImageType.Record(new ImageField(first, type), new ImageField("s", s));
    CallSignature Of(ImageType record) => new([new("p", record, ParameterMode.In)], record);
    Assert.Multiple(() => {
      Assert.That(JavaSignatures.Agree(Of(Record("x", ImageType.U32, ImageType.Opt(ImageType.Utf16))), method), Is.True);
      Assert.That(JavaSignatures.Agree(Of(Record("y", ImageType.I32, ImageType.Utf16)), method), Is.False);
      Assert.That(JavaSignatures.Agree(Of(ImageType.Record(new ImageField("x", ImageType.I32))), method), Is.False);
      Assert.That(JavaSignatures.Agree(Of(ImageType.I32), method), Is.False);
    });
  }

  // ---- driver ----

  [Test]
  public void Driver_ReadsAndWritesEveryJavaType() {
    const string source = """
      package p.q;
      class M {
        record R(int x, boolean b, char c, float f, double d, short s, byte y) { }
        enum E { A }
        static String go(byte a, short b, int c, long d, boolean e, char f, float g, double h, String i, byte[] j, long[] k,
          boolean[] m, char[] n, float[] o, double[] r, short[] s, int[] t, R u, E v) { return i; }
        static void run() { }
        static R make(E e) { return null; }
      }
      """;
    var method = Derive(source, "M.go", 19);
    var parameters = method.Signature.Parameters.Select(parameter => parameter.Name is "j" or "k" ? parameter with { Mode = ParameterMode.InOut } : parameter).ToList();
    parameters[2] = parameters[2] with { Type = ImageType.U32 };
    parameters[8] = parameters[8] with { Type = ImageType.Opt(ImageType.Utf16) };
    var driver = JavaDriverGenerator.Generate(method, new(parameters, ImageType.Opt(ImageType.Utf16)));
    Assert.Multiple(() => {
      Assert.That(driver, Does.StartWith("package p.q;\n\nimport java.io.ByteArrayOutputStream;\n"));
      Assert.That(driver, Does.Contain("    byte a0 = input.get();\n").And.Contain("    short a1 = input.getShort();\n").And.Contain("    int a2 = input.getInt();\n").And.Contain("    long a3 = input.getLong();\n"));
      Assert.That(driver, Does.Contain("    boolean a4 = (input.get() != 0);\n").And.Contain("    char a5 = input.getChar();\n").And.Contain("Float.intBitsToFloat(input.getInt())").And.Contain("Double.longBitsToDouble(input.getLong())"));
      Assert.That(driver, Does.Contain("    String a8 = (input.get() != 0 ? text(input) : null);\n").And.Contain("    byte[] a9 = bytes(input);\n").And.Contain("    long[] a10 = longs(input);\n"));
      Assert.That(driver, Does.Contain("booleans(input)").And.Contain("chars(input)").And.Contain("floats(input)").And.Contain("doubles(input)").And.Contain("shorts(input)").And.Contain("ints(input)"));
      Assert.That(driver, Does.Contain("    p.q.M.R a17 = new p.q.M.R(input.getInt(), (input.get() != 0), input.getChar(), Float.intBitsToFloat(input.getInt()), Double.longBitsToDouble(input.getLong()), input.getShort(), input.get());\n"));
      Assert.That(driver, Does.Contain("    p.q.M.E a18 = p.q.M.E.values()[ordinal(input, p.q.M.E.values().length)];\n"));
      Assert.That(driver, Does.Contain("    String result;\n    try {\n      result = M.go(a0, a1, a2"));
      Assert.That(driver, Does.Contain("      if (result == null) output.write(0); else { output.write(1); writeText(output, result); }\n"));
      Assert.That(driver, Does.Contain("      put(output, a9.length, 4); for (byte e : a9) { put(output, e, 1); }\n").And.Contain("      put(output, a10.length, 4); for (long e : a10) { put(output, e, 8); }\n"));
      Assert.That(driver, Does.Contain("    if (e instanceof ArithmeticException && \"/ by zero\".equals(e.getMessage())) return \"divide-by-zero\";\n"));
      Assert.That(driver, Does.Contain("    if (e instanceof NegativeArraySizeException) return \"invalid-argument\";\n").And.Contain("    return \"other:\" + e.getClass().getSimpleName();\n"));
      Assert.That(driver, Does.EndWith("  }\n\n}\n"));
    });

    var run = JavaDriverGenerator.Generate(Derive(source, "M.run", 0), new([], null));
    Assert.That(run, Does.Contain("    try {\n      M.run();\n").And.Not.Contain("result ="));
    var make = JavaDriverGenerator.Generate(Derive(source, "M.make", 1), Derive(source, "M.make", 1).Signature);
    Assert.That(make, Does.Contain("      put(output, result.x(), 4); output.write(result.b() ? 1 : 0); put(output, result.c(), 2); put(output, Float.floatToRawIntBits(result.f()), 4); put(output, Double.doubleToRawLongBits(result.d()), 8); put(output, result.s(), 2); put(output, result.y(), 1);\n"));
    var colour = JavaDriverGenerator.Generate(Derive("class M { enum E { A } static E f(E e) { return e; } }", "M.f", 1), Derive("class M { enum E { A } static E f(E e) { return e; } }", "M.f", 1).Signature);
    Assert.That(colour, Does.StartWith("import ").And.Contain("      put(output, result.ordinal(), 4);\n"));
  }

  [Test]
  public void Driver_WritesEveryArrayElementType() {
    const string source = "class M { static short[] a(short[] x) { return x; } static boolean[] b(boolean[] x) { return x; } static char[] c(char[] x) { return x; } static float[] d(float[] x) { return x; } static double[] e(double[] x) { return x; } }";
    Assert.Multiple(() => {
      Assert.That(Generate("M.a"), Does.Contain("for (short e : result) { put(output, e, 2); }"));
      Assert.That(Generate("M.b"), Does.Contain("for (boolean e : result) { output.write(e ? 1 : 0); }"));
      Assert.That(Generate("M.c"), Does.Contain("for (char e : result) { put(output, e, 2); }"));
      Assert.That(Generate("M.d"), Does.Contain("for (float e : result) { put(output, Float.floatToRawIntBits(e), 4); }"));
      Assert.That(Generate("M.e"), Does.Contain("for (double e : result) { put(output, Double.doubleToRawLongBits(e), 8); }"));
    });

    string Generate(string export) => JavaDriverGenerator.Generate(Derive(source, export, 1), Derive(source, export, 1).Signature);
  }

  [Test]
  public void Driver_RefusesASignatureThatDoesNotFit() {
    var method = Derive(Add, "M.add", 2);
    Assert.Multiple(() => {
      Assert.That(() => JavaDriverGenerator.Generate(method, new([new("a", ImageType.I64, ParameterMode.In), new("b", ImageType.I32, ParameterMode.In)], ImageType.I32)),
        Throws.ArgumentException.With.Message.Contains("does not fit the declaration of 'M.add'"));
      Assert.Throws<ArgumentNullException>(() => JavaDriverGenerator.Generate(null!, _ints));
      Assert.Throws<ArgumentNullException>(() => JavaDriverGenerator.Generate(method, null!));
      Assert.That(JavaDriverGenerator.MainClass(null), Is.EqualTo("PolypilerDriver"));
      Assert.That(JavaDriverGenerator.MainClass("a.b"), Is.EqualTo("a.b.PolypilerDriver"));
    });
  }

  // ---- runner ----

  [Test]
  public void Compile_BuildsTheUnitAndTheDriverAtTheProfilesLevel() {
    var runner = new Scripted(Built(("out/demo/M.class", "m"), ("out/demo/PolypilerDriver.class", "d")));
    var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["JAVA_HOME"] = "/jdk", ["JAVA_TOOL_OPTIONS"] = "-Dx", ["CLASSPATH"] = "/cp", ["_JAVA_OPTIONS"] = "-Dy" };
    var java = new JavaRunner(runner, this._workspace, null, environment);
    var built = java.Compile(Input(Add));
    var plan = runner.Plans.Single();
    Assert.Multiple(() => {
      Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed));
      Assert.That(plan.Build.Single().Toolchain, Is.EqualTo(JavaRunner.Jdk));
      Assert.That(plan.Build.Single().Arguments, Is.EqualTo(new[] { "--release", "17", "-XDrawDiagnostics", "-encoding", "UTF-8", "-Xlint:all", "-d", "out", "M.java", "PolypilerDriver.java" }));
      Assert.That(plan.Build.Single().Environment, Is.EqualTo(new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk" }));
      Assert.That(plan.Files.Keys, Does.Contain("PolypilerDriver.java").And.Contain("notes.txt"));
      Assert.That(Encoding.UTF8.GetString(plan.Files["PolypilerDriver.java"].Span), Does.StartWith("package demo;"));
      Assert.That(plan.Execute.Toolchain, Is.EqualTo(JavaRunner.Java));
      Assert.That(plan.Collect, Is.EqualTo(new[] { "out" }));
      Assert.That(File.ReadAllText(Path.Combine(built.Directory, "out", "demo", "M.class")), Is.EqualTo("m"));
      Assert.That(File.ReadAllLines(Path.Combine(built.Directory, "build.txt")), Is.EqualTo(new[] { "demo.PolypilerDriver", "demo.M", "M.add" }));
      Assert.That(java.Language, Is.EqualTo("java"));
      Assert.That(java.Toolchains, Is.EqualTo(new[] { "jdk", "junit" }));
      Assert.That(java.Options, Is.EqualTo(JavaBuildOptions.Default));
    });

    var defaultLevel = new Scripted(Built());
    new JavaRunner(defaultLevel, this._workspace).Compile(Input(Add, profile: "java"));
    Assert.That(defaultLevel.Plans.Single().Build.Single().Arguments.Take(2), Is.EqualTo(new[] { "--release", "21" }));
  }

  [Test]
  public void Compile_RefusesAnExportItCannotDrive() {
    var runner = new Scripted(Built());
    var java = new JavaRunner(runner, this._workspace);
    var missing = java.Compile(Input(Add, export: "M.sub"));
    var ambiguous = java.Compile(Input("class M { static int add(int a, int b) { return 1; } static int add(long a, int b) { return 2; } }"));
    var contradicts = java.Compile(Input(Add, new([new("a", ImageType.Utf16, ParameterMode.In), new("b", ImageType.I32, ParameterMode.In)], ImageType.I32)));
    Assert.Multiple(() => {
      Assert.That(runner.Plans, Is.Empty);
      Assert.That((missing.Outcome, missing.Diagnostics.Single().Code), Is.EqualTo((RunOutcome.BuildFailed, "PLY2095")));
      Assert.That(missing.Diagnostics.Single().Message, Does.Contain("no static method 'M.sub' with 2 parameters"));
      Assert.That(ambiguous.Diagnostics.Single().Code, Is.EqualTo("PLY2096"));
      Assert.That(contradicts.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
    });
  }

  [Test]
  public void Compile_ReportsJavacsErrors() {
    var output = "M.java:3:17: compiler.err.prob.found.req: (compiler.misc.possible.loss.of.precision: long, int)\nM.java:4:5: compiler.warn.x: y\n1 error\n";
    var rejected = new JavaRunner(new Scripted(BuildFailed(output)), this._workspace).Compile(Input(Add));
    var driver = new JavaRunner(new Scripted(BuildFailed("/w/PolypilerDriver.java:9:12: compiler.err.cant.resolve.location: kindname.class, M\n")), this._workspace).Compile(Input(Add));
    var raw = new JavaRunner(new Scripted(BuildFailed("error: invalid flag: --x\n")), this._workspace).Compile(Input(Add));
    var timedOut = new JavaRunner(new Scripted(Result(RunOutcome.TimedOut, -1)), this._workspace).Compile(Input(Add));
    Assert.Multiple(() => {
      Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY2091" }));
      Assert.That(rejected.Diagnostics[1].Message, Is.EqualTo("javac rejected the input: M.java:3:17: compiler.err.prob.found.req: (compiler.misc.possible.loss.of.precision: long, int)"));
      Assert.That(driver.Diagnostics[1].Code, Is.EqualTo("PLY2095"));
      Assert.That(driver.Diagnostics[1].Message, Does.Contain("PolypilerDriver.java:9:12: compiler.err.cant.resolve.location"));
      Assert.That(raw.Diagnostics[1].Message, Is.EqualTo("javac rejected the input: error: invalid flag: --x"));
      Assert.That((timedOut.Outcome, timedOut.Diagnostics), Is.EqualTo((RunOutcome.TimedOut, Array.Empty<Diagnostic>())));
    });
  }

  [Test]
  public void CompilerErrors_ReadTheRawDiagnostics() {
    var errors = JavaRunner.CompilerErrors("""
      PatternSwitch.java:8:14: compiler.err.feature.not.supported.in.source.plural: (compiler.misc.feature.pattern.switch), 17, 21
      C:\w\M.java:1:2: compiler.err.expected: ';'
      - compiler.err.release.bootclasspath.conflict
      compiler.err.error: x
      - compiler.note.unchecked.filename: M.java
      PatternSwitch.java:8:14: compiler.err.feature.not.supported.in.source.plural: (compiler.misc.feature.pattern.switch), 17, 21
      """);
    Assert.Multiple(() => {
      Assert.That(errors, Has.Count.EqualTo(4));
      Assert.That(errors[0], Is.EqualTo(new JavaCompilerError("PatternSwitch.java", 8, 14, "compiler.err.feature.not.supported.in.source.plural", "(compiler.misc.feature.pattern.switch), 17, 21")));
      Assert.That(errors[1].ToString(), Is.EqualTo("M.java:1:2: compiler.err.expected: ';'"));
      Assert.That(errors[2].ToString(), Is.EqualTo("compiler.err.release.bootclasspath.conflict: "));
      Assert.That((errors[3].File, errors[3].Line, errors[3].Key), Is.EqualTo(("", 0, "compiler.err.error")));
      Assert.Throws<ArgumentNullException>(() => JavaRunner.CompilerErrors(null!));
    });
  }

  [TestCase("java/17", 21, 17)]
  [TestCase("java21", 17, 21)]
  [TestCase("java/jvm", 17, 17)]
  [TestCase("", 21, 21)]
  [TestCase("java/99999999999", 21, 21)]
  public void ReleaseOf_IsTheTrailingNumber(string profile, int fallback, int release) => Assert.That(JavaRunner.ReleaseOf(profile, fallback), Is.EqualTo(release));

  [Test]
  public void Execute_RunsTheClassOfTheFirstFile() {
    var runner = new Scripted(Built(("out/demo/M.class", "m")), Result(RunOutcome.Completed, 0, "42\n"));
    var java = new JavaRunner(runner, this._workspace);
    var built = java.Compile(Input(Add));
    var result = java.Execute(built, ["x"]);
    Assert.Multiple(() => {
      Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("42\n"));
      Assert.That(runner.Plans[1].Execute.Arguments, Is.EqualTo(new[] { "-cp", "out", "demo.M", "x" }));
      Assert.That(runner.Plans[1].Files.Keys, Is.EqualTo(new[] { "out/demo/M.class" }));
      Assert.Throws<ArgumentNullException>(() => java.Execute(null!, []));
      Assert.Throws<ArgumentNullException>(() => java.Execute(built, null!));
    });
  }

  [Test]
  public void ExecuteFunction_ReadsTheDriversLines() {
    var runner = new Scripted(Built(("out/demo/M.class", "m")), Result(RunOutcome.Completed, 0, "05000000\n!divide-by-zero ArithmeticException\n"));
    var java = new JavaRunner(runner, this._workspace, JavaBuildOptions.Default with { DriverLimits = new RunLimits(TimeSpan.FromSeconds(7), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes) });
    var built = java.Compile(Input(Add));
    var outcomes = java.ExecuteFunction(built.Directory, "M.add", _ints, [new byte[8], new byte[8]]);
    Assert.Multiple(() => {
      Assert.That(Convert.ToHexStringLower(outcomes[0].Image!), Is.EqualTo("05000000"));
      Assert.That((outcomes[1].Trap!.Kind, outcomes[1].NativeTrapName), Is.EqualTo((TrapKind.DivideByZero, "ArithmeticException")));
      Assert.That(runner.Plans[1].Execute.Arguments, Is.EqualTo(new[] { "-XX:-OmitStackTraceInFastThrow", "-cp", "out", "demo.PolypilerDriver", "inputs.hex" }));
      Assert.That(runner.Plans[1].Limits.WallTime, Is.EqualTo(TimeSpan.FromSeconds(7)));
      Assert.That(Encoding.UTF8.GetString(runner.Plans[1].Files["inputs.hex"].Span), Is.EqualTo("0000000000000000\n0000000000000000\n"));
    });
  }

  [TestCase(2, "PLY2095", "could not read an input image of 'M.add'")]
  [TestCase(3, "PLY2092", "exit code 3: boom")]
  public void ExecuteFunction_ReportsADriverThatEndsOutsideACall(int exitCode, string code, string message) {
    var runner = new Scripted(Built(("out/demo/M.class", "m")), Result(RunOutcome.Completed, exitCode, "", "boom\n"));
    var java = new JavaRunner(runner, this._workspace);
    var built = java.Compile(Input(Add));
    var error = Assert.Throws<LanguageRunnerException>(() => java.ExecuteFunction(built.Directory, "M.add", _ints, [new byte[8]]))!;
    Assert.That(error.Diagnostics.Last().Code, Is.EqualTo(code));
    Assert.That(error.Diagnostics.Last().Message, Does.Contain(message));
  }

  [Test]
  public void ExecuteFunction_ReportsWhatIsNotTheProtocol() {
    var runner = new Scripted(Built(), Result(RunOutcome.Completed, 0, "hello\n05000000\n"), Result(RunOutcome.TimedOut, -1, "", "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 5000L)));
    var java = new JavaRunner(runner, this._workspace);
    var built = java.Compile(Input(Add));
    var stray = Assert.Throws<LanguageRunnerException>(() => java.ExecuteFunction(built.Directory, "M.add", _ints, [new byte[8]]))!;
    var other = Assert.Throws<LanguageRunnerException>(() => java.ExecuteFunction(built.Directory, "M.sub", _ints, [new byte[8]]))!;
    var timedOut = Assert.Throws<LanguageRunnerException>(() => java.ExecuteFunction(built.Directory, "M.add", _ints, [new byte[8]]))!;
    Assert.Multiple(() => {
      Assert.That(stray.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
      Assert.That(stray.Diagnostics.Single().Message, Does.StartWith("the driver output does not follow the protocol"));
      Assert.That(other.Diagnostics.Single().Message, Is.EqualTo("the build drives 'M.add', not 'M.sub'"));
      Assert.That(timedOut.Diagnostics.Single().Code, Is.EqualTo("PLY0031"));
    });
  }

  /// <summary>A run ended at its time limit is that, whatever part of an answer it had written (#2878).</summary>
  [TestCase("")]
  [TestCase("0500")]
  [TestCase("05000000\n")]
  public void ARunThatTimesOut_IsNoProtocolError(string output) {
    var runner = new Scripted(Built(), Result(RunOutcome.TimedOut, -1, output, "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 5000L)));
    var java = new JavaRunner(runner, this._workspace);
    var built = java.Compile(Input(Add));
    var error = Assert.Throws<LanguageRunnerException>(() => java.ExecuteFunction(built.Directory, "M.add", _ints, [new byte[8]]))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0031" }));
  }

  [Test]
  public void Explain_NamesTheExpectedAndActualValues() {
    var vectors = VectorFile.Parse("""
      {"schema":1,"fixture":"f","provenance":{"kind":"published","source":"s","detail":"d","generatedBy":"hand"},
       "export":"M.add","signature":{"parameters":[{"name":"a","type":"i32"},{"name":"b","type":"i32"}],"result":"i32"},
       "vectors":[{"name":"ok","input":{"hex":"0000000000000000"},"expected":{"hex":"00000000"}},
                  {"name":"wrong","input":{"hex":"0000000000000000"},"expected":{"hex":"9903e611"}},
                  {"name":"trap","input":{"hex":"0000000000000000"},"expectedTrap":"divide-by-zero"}]}
      """, "f.vectors.json");
    var runner = new Scripted(Built(), Result(RunOutcome.Completed, 0, "00000000\n9803e611\n00000000\n"));
    var report = new JavaRunner(runner, this._workspace).RunVectors(Input(Add), vectors);
    var diagnostics = JavaRunner.Explain(report, vectors);
    Assert.Multiple(() => {
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", "PLY2094", "PLY0051", "PLY2094" }));
      Assert.That(diagnostics[1].Message, Is.EqualTo("call wrong: expected 300286873, actual 300286872"));
      Assert.That(diagnostics[3].Message, Is.EqualTo("call trap: expected !divide-by-zero, actual 0"));
      Assert.Throws<ArgumentNullException>(() => JavaRunner.Explain(null!, vectors));
      Assert.Throws<ArgumentNullException>(() => JavaRunner.Explain(report, null!));
    });
  }

  [Test]
  public void Explain_DescribesTrapsVoidAndMalformedImages() {
    var vectors = VectorFile.Parse("""
      {"schema":1,"fixture":"f","provenance":{"kind":"published","source":"s","detail":"d","generatedBy":"hand"},
       "export":"M.run","signature":{"parameters":[{"name":"a","type":"seq<i32>","mode":"inout"}],"result":"bool"},
       "vectors":[{"name":"one","input":{"hex":"0100000001000000"},"expected":{"hex":"010100000002000000"}},
                  {"name":"two","input":{"hex":"00000000"},"expected":{"hex":"0000000000"}}]}
      """, "f.vectors.json");
    var report = new ComparisonReport(2, 0, [
      new("one", false, 0, "010100000002000000", "!bounds", null),
      new("two", false, 0, "0000000000", "ff", null)
    ]);
    var diagnostics = JavaRunner.Explain(report, vectors);
    Assert.Multiple(() => {
      Assert.That(diagnostics[1].Message, Is.EqualTo("call one: expected result=true, a=[2], actual !bounds"));
      Assert.That(diagnostics[3].Message, Is.EqualTo("call two: expected result=false, a=[], actual ff"));
    });
    var noSignature = VectorFile.Parse("""
      {"schema":1,"fixture":"f","provenance":{"kind":"published","source":"s","detail":"d","generatedBy":"hand"},
       "vectors":[{"name":"x","input":{"hex":"00"},"expected":{"hex":"00"}}]}
      """, "f.vectors.json");
    Assert.Throws<ImageException>(() => JavaRunner.Explain(report, noSignature));
  }

  [Test]
  public void RunHelper_StartsAJarOrASourceFile() {
    var jar = Path.Combine(this._workspace, "BoundTree.jar");
    var source = Path.Combine(this._workspace, "BoundTree.java");
    File.WriteAllText(jar, "jar");
    File.WriteAllText(source, "class BoundTree { }");
    var runner = new Scripted(Result(RunOutcome.Completed, 0, "{}"));
    var java = new JavaRunner(runner, this._workspace);
    java.RunHelper(jar, ["a.java"], Encoding.UTF8.GetBytes("in"));
    java.RunHelper(source, [], ReadOnlyMemory<byte>.Empty);
    Assert.Multiple(() => {
      Assert.That(runner.Plans[0].Execute.Arguments, Is.EqualTo(new[] { "-jar", "BoundTree.jar", "a.java" }));
      Assert.That(runner.Plans[1].Execute.Arguments, Is.EqualTo(new[] { "BoundTree.java" }));
      Assert.That(Encoding.UTF8.GetString(runner.Plans[0].Execute.Stdin.Span), Is.EqualTo("in"));
      Assert.Throws<ArgumentNullException>(() => java.RunHelper(null!, [], default));
      Assert.Throws<ArgumentNullException>(() => java.RunHelper(jar, null!, default));
    });
  }

  [Test]
  public void Constructor_RefusesNull() {
    Assert.Throws<ArgumentNullException>(() => new JavaRunner(null!, this._workspace));
    Assert.Throws<ArgumentNullException>(() => new JavaRunner(new Scripted(Built()), null!));
    Assert.Throws<ArgumentNullException>(() => new JavaRunner(new Scripted(Built()), this._workspace).Compile(null!));
    Assert.Throws<ArgumentNullException>(() => JavaRunner.ReleaseOf(null!, 21));
  }

  // ---- tests ----

  private string Project(string? pom = null) {
    var project = Path.Combine(this._workspace, "project");
    Directory.CreateDirectory(Path.Combine(project, "src", "main", "java", "demo"));
    Directory.CreateDirectory(Path.Combine(project, "src", "test", "java", "demo"));
    Directory.CreateDirectory(Path.Combine(project, "out"));
    File.WriteAllText(Path.Combine(project, "src", "main", "java", "demo", "Calc.java"), "package demo; class Calc { }");
    File.WriteAllText(Path.Combine(project, "src", "test", "java", "demo", "CalcTest.java"), "package demo; class CalcTest { }");
    File.WriteAllText(Path.Combine(project, "out", "stale.class"), "x");
    if (pom is not null)
      File.WriteAllText(Path.Combine(project, "pom.xml"), pom);

    return project;
  }

  private const string Report = """
    <?xml version="1.0" encoding="UTF-8"?>
    <testsuite name="JUnit Jupiter" tests="4">
    <testcase name="adds()" classname="demo.CalcTest"><system-out><![CDATA[
    unique-id: [engine:junit-jupiter]/[class:demo.CalcTest]/[method:adds()]
    display-name: JUnit Jupiter > CalcTest > adds small numbers
    ]]></system-out></testcase>
    <testcase name="fails()" classname="demo.CalcTest"><failure message="expected: &lt;4&gt; but was: &lt;5&gt;" type="AssertionFailedError">trace</failure><system-out><![CDATA[
    display-name: JUnit Jupiter > CalcTest > fails on purpose
    ]]></system-out></testcase>
    <testcase name="errs()" classname="demo.CalcTest"><error type="IllegalStateException">  boom  </error></testcase>
    <testcase name="later()" classname="demo.CalcTest"><skipped/></testcase>
    </testsuite>
    """;

  [Test]
  public void RunTests_CompilesTheProjectAndReadsTheReports() {
    var jar = Path.Combine(this._workspace, "junit.jar");
    File.WriteAllText(jar, "jar");
    var runner = new Scripted(Result(RunOutcome.Completed, 1) with {
      Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["reports/TEST-junit-jupiter.xml"] = Encoding.UTF8.GetBytes(Report), ["reports/notes.txt"] = new byte[] { 1 } }
    });
    var java = new JavaRunner(runner, this._workspace, JavaBuildOptions.Default with { Release = 17, JUnitJar = jar });
    var report = java.RunTests(this.Project("<project><dependencies><dependency><groupId>org.junit.jupiter</groupId><artifactId>junit-jupiter</artifactId></dependency></dependencies></project>"));
    var plan = runner.Plans.Single();
    var separator = Path.PathSeparator;
    Assert.Multiple(() => {
      Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((4, 1, 2, 1)));
      Assert.That(report.Failures, Is.EqualTo(new[] { new TestFailure("fails on purpose", "expected: <4> but was: <5>"), new TestFailure("errs()", "boom") }));
      Assert.That(plan.Files.Keys, Does.Contain("junit.jar").And.Contain("pom.xml").And.Not.Contain("out/stale.class"));
      Assert.That(plan.Build[0].Arguments, Is.EqualTo(new[] { "--release", "17", "-XDrawDiagnostics", "-encoding", "UTF-8", "-d", "out/main", "src/main/java/demo/Calc.java" }));
      Assert.That(plan.Build[1].Arguments, Is.EqualTo(new[] { "--release", "17", "-XDrawDiagnostics", "-encoding", "UTF-8", "-cp", $"out/main{separator}junit.jar", "-d", "out/test", "src/test/java/demo/CalcTest.java" }));
      Assert.That(plan.Execute.Toolchain, Is.EqualTo(JavaRunner.JUnit));
      Assert.That(plan.Execute.Arguments, Is.EqualTo(new[] { "execute", "--class-path", $"out/main{separator}out/test", "--scan-class-path", "--reports-dir", "reports", "--disable-banner", "--details=none" }));
      Assert.That(plan.Collect, Is.EqualTo(new[] { "reports" }));
    });
  }

  [Test]
  public void RunTests_WithoutSourcesOrJar_BuildsNothing() {
    var project = Path.Combine(this._workspace, "empty");
    Directory.CreateDirectory(project);
    File.WriteAllText(Path.Combine(project, "README"), "x");
    var runner = new Scripted(Result(RunOutcome.Completed, 0) with {
      Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["reports/TEST-junit-jupiter.xml"] = Encoding.UTF8.GetBytes("<testsuite/>") }
    });
    var report = new JavaRunner(runner, this._workspace).RunTests(project);
    Assert.Multiple(() => {
      Assert.That(report.Total, Is.Zero);
      Assert.That(runner.Plans.Single().Build, Is.Empty);
      Assert.That(runner.Plans.Single().Files.Keys, Is.EqualTo(new[] { "README" }));
    });
  }

  [Test]
  public void RunTests_ReportsWhatKeepsTheTestsFromRunning() {
    var foreign = Assert.Throws<LanguageRunnerException>(() => new JavaRunner(new Scripted(Built()), this._workspace).RunTests(this.Project(
      "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><dependencies><dependency><groupId>com.google.guava</groupId><artifactId>guava</artifactId></dependency></dependencies></project>")))!;
    Directory.Delete(Path.Combine(this._workspace, "project"), true);
    var project = this.Project();
    var rejected = Assert.Throws<LanguageRunnerException>(() => new JavaRunner(new Scripted(BuildFailed("src/test/java/demo/CalcTest.java:3:8: compiler.err.doesnt.exist: org.junit.jupiter.api\n")), this._workspace).RunTests(project))!;
    var raw = Assert.Throws<LanguageRunnerException>(() => new JavaRunner(new Scripted(BuildFailed("javac: out of memory\n")), this._workspace).RunTests(project))!;
    var noReport = Assert.Throws<LanguageRunnerException>(() => new JavaRunner(new Scripted(Result(RunOutcome.Completed, 2, "out", "err")), this._workspace).RunTests(project))!;
    var refused = Assert.Throws<LanguageRunnerException>(() => new JavaRunner(new Scripted(Result(RunOutcome.Refused, -1, "", "", Diagnostic.Create(RunnerDiagnostics.IsolationUnavailable, null))), this._workspace).RunTests(project))!;
    Assert.Multiple(() => {
      Assert.That(foreign.Diagnostics.Single().Code, Is.EqualTo("PLY2096"));
      Assert.That(foreign.Diagnostics.Single().Message, Is.EqualTo("the project needs com.google.guava:guava, which is not junit"));
      Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY2091" }));
      Assert.That(rejected.Diagnostics[1].Message, Does.Contain("compiler.err.doesnt.exist"));
      Assert.That(raw.Diagnostics[1].Message, Is.EqualTo("javac rejected the input: javac: out of memory"));
      Assert.That(noReport.Diagnostics.Single().Code, Is.EqualTo("PLY2092"));
      Assert.That(noReport.Diagnostics.Single().Message, Is.EqualTo("the Java driver died with exit code 2: err\nout"));
      Assert.That(refused.Message, Does.StartWith("the Java test run ended with Refused"));
      Assert.Throws<ArgumentException>(() => new JavaRunner(new Scripted(Built()), this._workspace).RunTests(" "));
    });
  }

  [Test]
  public void ForeignDependencies_AreEveryDependencyButJUnits() {
    const string pom = """
      <project>
        <dependencies>
          <dependency><groupId>org.junit.jupiter</groupId><artifactId>junit-jupiter</artifactId></dependency>
          <dependency><groupId>org.junit</groupId><artifactId>junit-bom</artifactId></dependency>
          <dependency><groupId>org.opentest4j</groupId><artifactId>opentest4j</artifactId></dependency>
          <dependency><groupId>org.apiguardian</groupId><artifactId>apiguardian-api</artifactId></dependency>
          <dependency><groupId>org.junitx</groupId><artifactId>x</artifactId></dependency>
          <dependency><artifactId>nameless</artifactId></dependency>
        </dependencies>
      </project>
      """;
    Assert.Multiple(() => {
      Assert.That(JavaRunner.ForeignDependencies(pom), Is.EqualTo(new[] { "org.junitx:x", ":nameless" }));
      Assert.That(() => JavaRunner.ForeignDependencies("<project>"), Throws.TypeOf<FormatException>());
      Assert.Throws<ArgumentNullException>(() => JavaRunner.ForeignDependencies(null!));
    });
  }

  [Test]
  public void JUnitReports_AreReadAcrossFiles() {
    var report = JUnitReportParser.Parse([Report, "<testsuite><testcase name=\"other()\"/></testsuite>"]);
    Assert.Multiple(() => {
      Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((5, 2, 2, 1)));
      Assert.That(JUnitReportParser.Parse([]).Total, Is.Zero);
      Assert.That(JUnitReportParser.Parse(["<testsuite><testcase><failure>  stack  </failure><system-out>display-name: lone</system-out></testcase></testsuite>"]).Failures.Single(),
        Is.EqualTo(new TestFailure("lone", "stack")));
      Assert.That(JUnitReportParser.Parse(["<testsuite><testcase><error message=\"m\"/></testcase></testsuite>"]).Failures.Single(), Is.EqualTo(new TestFailure("", "m")));
      Assert.That(() => JUnitReportParser.Parse(["<testsuite>"]), Throws.TypeOf<FormatException>());
      Assert.Throws<ArgumentNullException>(() => JUnitReportParser.Parse(null!));
    });
  }

}
