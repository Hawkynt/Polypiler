using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Closed unions and the records of shapes in Go (#1601): a union of numbers and truth values is a
/// struct of its tag and one field per member, any other union an interface with an unexported method
/// that gives the tag and one struct per member, whose type assertion panics on another member; a
/// shape, and any class of fields alone, is a struct held through a pointer, so that two variables
/// share one record. The shared <see cref="UnionCases"/> and <see cref="ShapeCases"/> and the cases of
/// <see cref="ScalarModule"/> are built and run by the pinned <c>go</c> for every listed profile and
/// compared with the interpreter.
/// </summary>
[TestFixture]
public sealed class UnionAndShapeTests {

  /// <summary><c>union&lt;f64, i32&gt;</c>, whose members are both scalars: member 0 the double, member 1 the integer.</summary>
  private static readonly IrType DoubleOrNumber = IrType.Union(IrType.F64, IrType.I32);

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrConst D(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static string Emit(IrModule module, string? profile = null) => GoIr.Emit(module, profile);

  /// <summary>
  /// The cases of the tagged struct: <c>Pick(which)</c> makes 2.5, 3 or a NaN; the tag, the checked
  /// payload, <c>==</c> and <c>!=</c> of two picks; a payload read straight from a union made in place,
  /// of a struct and of an interface; a local assigned a union of another member.
  /// </summary>
  private static IrModule ScalarModule() {
    var which = new IrLocal("which", IrType.I32);
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    IrExpr Is(IrLocal local, int value) => new IrBinary(IrBinaryOp.Equal, new IrLocalRef(local), I(value));
    IrCall Pick(IrLocal local) => new("Pick", DoubleOrNumber, [new IrLocalRef(local)]);
    var pick = new IrFunction("Pick", false, DoubleOrNumber, [which], [], new IrBlock([
      new IrIf(Is(which, 0), new IrBlock([new IrReturn(new IrUnionOf(DoubleOrNumber, 0, D(2.5)))]), null),
      new IrIf(Is(which, 1), new IrBlock([new IrReturn(new IrUnionOf(DoubleOrNumber, 1, I(3)))]), null),
      new IrReturn(new IrUnionOf(DoubleOrNumber, 0, D(double.NaN)))
    ]));
    var u = new IrLocal("u", UnionCases.NumberOrText);
    var reassigned = new IrFunction("Reassigned", true, IrType.String, [which], [u], new IrBlock([
      new IrDeclare(u, new IrUnionOf(UnionCases.NumberOrText, 0, I(1))),
      new IrIf(Is(which, 1), new IrBlock([new IrAssign(u, new IrUnionOf(UnionCases.NumberOrText, 1, new IrStrConst("x")))]), null),
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrUnionTagOf(new IrLocalRef(u)), I(1)), new IrBlock([new IrReturn(new IrUnionValue(new IrLocalRef(u), 1) { IsTested = true })]), null),
      new IrReturn(new IrStrConst("n"))
    ]));
    IrFunction Public(string name, IrType returns, IrLocal[] parameters, IrExpr value) => new(name, true, returns, parameters, [], new IrBlock([new IrReturn(value)]));
    return new IrModule("Scalars", [
      pick,
      Public("ScalarTag", IrType.I32, [which], new IrUnionTagOf(Pick(which))),
      Public("ScalarNumber", IrType.I32, [which], new IrUnionValue(Pick(which), 1)),
      Public("ScalarDouble", IrType.F64, [which], new IrUnionValue(Pick(which), 0)),
      Public("ScalarSame", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Pick(a), Pick(b))),
      Public("ScalarDiffers", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.NotEqual, Pick(a), Pick(b))),
      Public("DirectNumber", IrType.I32, [], new IrUnionValue(new IrUnionOf(DoubleOrNumber, 1, I(5)), 1)),
      Public("DirectWrong", IrType.String, [], new IrUnionValue(new IrUnionOf(UnionCases.NumberOrText, 0, I(7)), 1)),
      Public("DirectTag", IrType.I32, [], new IrUnionTagOf(new IrUnionOf(UnionCases.NumberOrText, 1, new IrStrConst("t")))),
      reassigned
    ]);
  }

  /// <summary>Every call of <see cref="ScalarModule"/>.</summary>
  private static IReadOnlyList<(string Function, int[] Arguments)> ScalarCalls() {
    var calls = new List<(string, int[])>();
    foreach (var function in new[] { "ScalarTag", "ScalarNumber", "ScalarDouble" })
      calls.AddRange(Enumerable.Range(0, 3).Select(which => (function, new[] { which })));

    foreach (var function in new[] { "ScalarSame", "ScalarDiffers" })
      calls.AddRange([(function, [0, 0]), (function, [1, 1]), (function, [2, 2]), (function, [0, 1])]);

    calls.AddRange([("DirectNumber", []), ("DirectWrong", []), ("DirectTag", []), ("Reassigned", [0]), ("Reassigned", [1])]);
    return calls;
  }

  [Test]
  public void AUnionWithAString_IsAnInterfaceWithATypePerMember() {
    var text = Emit(UnionCases.Module());
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("type Int32OrString interface {\n\tint32OrStringTag() int32\n}"));
      Assert.That(text, Does.Contain("type Int32OrStringInt32 struct {\n\tValue int32\n}"));
      Assert.That(text, Does.Contain("func (Int32OrStringString) int32OrStringTag() int32 {\n\treturn 1\n}"));
      Assert.That(text, Does.Contain("return Int32OrStringString{Value: \"a\"}"), "a value of a member");
      Assert.That(text, Does.Contain("make_(which).int32OrStringTag()"), "the tag");
      Assert.That(text, Does.Contain("make_(which).(Int32OrStringString).Value"), "an untested payload, a type assertion");
      Assert.That(text, Does.Contain("u.(Int32OrStringString).Value"), "a tested payload");
      Assert.That(text, Does.Contain("type BoolOrFloat64OrInt32OrString interface"), "four members");
      Assert.That(text, Does.Contain("make_(a) == make_(b)").And.Contain("make_(a) != make_(b)"), "Go's == of interfaces");
      Assert.That(text, Does.Contain("type BoxOrPointOrOptionalInt32OrString interface"), "every kind of member");
      Assert.That(text, Does.Contain("Value *Box").And.Contain("Value *int32").And.Contain("Value Point"));
    });
  }

  [Test]
  public void AUnionOfScalars_IsAStructOfTheTagAndAFieldPerMember() {
    var text = Emit(ScalarModule());
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("type Float64OrInt32 struct {\n\tTag    uint8\n\tValue0 float64\n\tValue1 int32\n}"));
      Assert.That(text, Does.Contain("return Float64OrInt32{Tag: 1, Value1: 3}"));
      Assert.That(text, Does.Contain("int32(pick(which).Tag)"));
      Assert.That(text, Does.Contain("pick(which).As1()"), "an untested payload, the checked accessor");
      Assert.That(text, Does.Contain("func (u Float64OrInt32) As1() int32 {\n\tif u.Tag != 1 {\n\t\tpanic(\"invalid cast\")\n\t}\n\treturn u.Value1\n}"));
      Assert.That(text, Does.Contain("pick(a) == pick(b)").And.Contain("pick(a) != pick(b)"));
      Assert.That(text, Does.Contain("Int32OrString(Int32OrStringInt32{Value: 7}).(Int32OrStringString).Value"), "a union made in place is converted before the assertion");
      Assert.That(text, Does.Contain("var u Int32OrString = Int32OrStringInt32{Value: 1}"), "a local holds every member");
    });
  }

  [Test]
  public void AnOptionalMemberOfAValue_IsComparedByAGeneratedFunction() {
    var text = Emit(UnionCases.Module());
    Assert.That(text, Does.Contain("plyEqualOptionalInt32OrString(maybe(a), maybe(b))"));
    Assert.That(text, Does.Contain("x, y := a.(OptionalInt32OrStringOptionalInt32).Value, b.(OptionalInt32OrStringOptionalInt32).Value"));
    Assert.That(text, Does.Contain("return x == nil && y == nil || x != nil && y != nil && *x == *y"));
    Assert.That(text, Does.Contain("boxed(a) == boxed(b)"), "an object member is compared by its identity");
  }

  [Test]
  public void AShape_IsAStructHeldThroughAPointer() {
    var text = Emit(ShapeCases.Module());
    Assert.That(text, Does.Match(@"type \w+ struct \{\n\tX +int32\n\tY +int32\n\}"));
    Assert.That(text, Does.Match(@"&\w+\{\}"));
    Assert.That(text, Does.Match(@"\*\w+"));
  }

  [Test]
  public void AClassOfFieldsWithAConstructor_RunsTheConstructorOnTheNewObject() {
    var text = Emit(UnionCases.Module());
    Assert.That(text, Does.Contain("type Box struct {\n\tValue int32\n}"));
    Assert.That(text, Does.Contain("func boxCtor(this *Box) {\n\tthis.Value = 4\n}"));
    Assert.That(text, Does.Contain("t := &Box{}\n\t\tboxCtor(t)"));
  }

  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var union = IrType.Union(IrType.Struct(UnionCases.Point), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) { Types = [UnionCases.Point] };
    Assert.That(GoIr.Problems(module), Has.Some.Contains(GoEmitter.Inexpressible).And.Some.Contains($"== of {union}"));
  }

  [Test]
  public void ComparingAUnionWithAnOptionalSlice_IsRefused() {
    var union = IrType.Union(IrType.Optional(IrType.Array(IrType.I32)), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(a), new IrLocalRef(b)))]))]);
    Assert.That(GoIr.Problems(module), Has.Some.Contains($"== of {union}"));
  }

  [Test]
  public void AnOptionalNumber_IsAPointer() {
    var flag = new IrLocal("flag", IrType.Bool);
    var optional = IrType.Optional(IrType.I32);
    var value = new IrConditional(new IrLocalRef(flag), new IrSome(I(3)), new IrNone(optional));
    var body = GoIr.Body(IrType.I32, [flag], new IrCoalesce(value, I(-1)));
    Assert.That(body, Does.Contain("*int32").And.Contain("&[]int32{3}[0]"));
  }

  /// <summary>Test design 1–4 and 6: every kind of member - scalar, string, struct, object, optional - against the interpreter, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheUnionCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = UnionCases.Module();
    var calls = UnionCases.Calls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments));
    foreach (var profile in InstalledProfiles())
      Assert.That(Run(module, profile, calls.Select(call => (call.Function, call.Arguments.Select(argument => argument.ToString(System.Globalization.CultureInfo.InvariantCulture))))), Is.EqualTo(expected), profile);
  }

  /// <summary>The tagged struct of scalars, a NaN that equals nothing, the checked accessor and unions made in place, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheScalarCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = ScalarModule();
    var calls = ScalarCalls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    Assert.That(expected, Has.Some.EqualTo("trap").And.Some.EqualTo("NaN"), "the cases reach the trap and the NaN");
    foreach (var profile in InstalledProfiles())
      Assert.That(Run(module, profile, calls.Select(call => (call.Function, call.Arguments.Select(argument => argument.ToString(System.Globalization.CultureInfo.InvariantCulture))))), Is.EqualTo(expected), profile);
  }

  /// <summary>The union of a BigInt and a Number (#3015), and a list of them of which one element is the Number 0, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = BigNumberUnionCases.Module();
    var calls = BigNumberUnionCases.Calls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments));
    foreach (var profile in InstalledProfiles())
      Assert.That(Run(module, profile, calls.Select(call => (call.Function, call.Arguments.Select(argument => argument.ToString(System.Globalization.CultureInfo.InvariantCulture))))), Is.EqualTo(expected), profile);
  }

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("Slow")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = FreshUnionCases.Module();
    var calls = FreshUnionCases.Calls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments));
    foreach (var profile in InstalledProfiles())
      Assert.That(Run(module, profile, calls.Select(call => (call.Function, call.Arguments.Select(argument => argument.ToString(System.Globalization.CultureInfo.InvariantCulture))))), Is.EqualTo(expected), profile);
  }

  /// <summary>Test design 5: a record written through an alias is read through the original, as the IR shares it.</summary>
  [Test, Category("Slow")]
  public void TheShapes_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var calls = ShapeCases.Calls();
    var expected = calls.Select(ShapeCases.Expected);
    foreach (var profile in InstalledProfiles())
      Assert.That(Run(ShapeCases.Module(), profile, calls.Select(call => (call.Function, (IEnumerable<string>)[call.Argument is bool flag ? (flag ? "true" : "false") : Convert.ToString(call.Argument, System.Globalization.CultureInfo.InvariantCulture)!]))), Is.EqualTo(expected), profile);
  }

  /// <summary>
  /// The profiles the installed <c>go</c> builds: a module's <c>go</c> line newer than the toolchain is
  /// refused under <c>GOTOOLCHAIN=local</c>, so a profile past it is left to a host with a newer Go.
  /// Inconclusive where no Go is installed.
  /// </summary>
  private static IEnumerable<string> InstalledProfiles() {
    var installed = InstalledGo();
    if (installed is null)
      Assert.Inconclusive("no Go is installed");

    var profiles = GoProfile.Names.Where(profile => Version.Parse(GoProfile.Parse(profile).Version) <= installed).ToList();
    if (profiles.Count == 0)
      Assert.Inconclusive($"go {installed} is older than every profile");

    return profiles;
  }

  private static Version? InstalledGo() {
    try {
      var (exit, output) = Execute("go", Directory.GetCurrentDirectory(), "version");
      var match = System.Text.RegularExpressions.Regex.Match(output, @"\bgo(\d+)\.(\d+)");
      return exit == 0 && match.Success ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : null;
    } catch (System.ComponentModel.Win32Exception) {
      return null;
    }
  }

  private const string Driver = """
    func show(v any) string {
    	switch x := v.(type) {
    	case bool:
    		if x {
    			return "true"
    		}
    		return "false"
    	case float64:
    		return strconv.FormatFloat(x, 'g', -1, 64)
    	case int32:
    		return strconv.FormatInt(int64(x), 10)
    	case string:
    		return x
    	}
    	panic(fmt.Sprintf("a result of the type %T", v))
    }

    func run(f func() any) {
    	defer func() {
    		if r := recover(); r != nil {
    			if _, ok := r.(*runtime.TypeAssertionError); ok || r == "invalid cast" {
    				fmt.Println("trap")
    				return
    			}
    			panic(r)
    		}
    	}()
    	fmt.Println(show(f()))
    }
    """;

  /// <summary>
  /// Translates a module for a profile as <c>translate</c> does, checks the package with <c>gofmt -l</c>
  /// and <c>go vet</c>, runs every call through a driver of its own and returns one line per call:
  /// the result, or <c>trap</c> for the invalid cast of a type assertion or of the checked accessor.
  /// </summary>
  private static IReadOnlyList<string> Run(IrModule module, string profile, IEnumerable<(string Function, IEnumerable<string> Arguments)> calls) {
    var translation = GoFixtures.Translate(module, GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty, profile);
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-go-unions-" + Guid.NewGuid().ToString("N"));
    var package = Path.Combine(directory, "gen");
    Directory.CreateDirectory(package);
    try {
      foreach (var file in translation.Files!.Where(file => file.Path.EndsWith(".go", StringComparison.Ordinal)))
        File.WriteAllText(Path.Combine(package, file.Path), file.Content);

      var version = GoProfile.Parse(profile).Version;
      File.WriteAllText(Path.Combine(directory, "go.mod"), $"module polytest\n\ngo {version}\n");
      var main = new StringBuilder("package main\n\nimport (\n\t\"fmt\"\n\t\"runtime\"\n\t\"strconv\"\n\n\tgen \"polytest/gen\"\n)\n\nfunc main() {\n");
      foreach (var (function, arguments) in calls)
        main.Append($"\trun(func() any {{ return gen.{translation.Names![function]}({string.Join(", ", arguments)}) }})\n");

      main.Append("}\n\n").Append(Driver).Append('\n');
      File.WriteAllText(Path.Combine(directory, "main.go"), main.ToString());
      var formatted = Execute("gofmt", directory, "-l", "gen");
      Assert.That(formatted, Is.EqualTo((0, "")), "gofmt -l lists the generated files");
      Assert.That(Execute("go", directory, "vet", "./gen"), Is.EqualTo((0, "")), "go vet");
      var (exit, output) = Execute("go", directory, "run", ".");
      Assert.That(exit, Is.Zero, output);
      return output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static (int ExitCode, string Output) Execute(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = directory };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    start.Environment["GOTOOLCHAIN"] = "local";
    start.Environment["GOPROXY"] = "off";
    start.Environment["GOFLAGS"] = "-mod=mod";
    start.Environment["CGO_ENABLED"] = "0";
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.Result + errors.Result);
  }

}
