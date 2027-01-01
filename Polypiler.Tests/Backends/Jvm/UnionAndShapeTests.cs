using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Closed unions and the records of shapes on the JVM (#1602): from class file 61 a union is a sealed
/// interface whose permitted subclasses are one record per member, before it an abstract class with
/// one final subclass per member; the tag is <c>tag()</c>, the payload <c>value()</c> after a
/// <c>checkcast</c> that throws <c>ClassCastException</c> for another member; a shape is a final class.
/// The shared <see cref="UnionCases"/> and <see cref="ShapeCases"/> and the cases of a union of scalars
/// are compiled against by <c>javac</c>, run by <c>java -Xverify:all</c> for every profile and compared
/// with the interpreter.
/// </summary>
[TestFixture]
public sealed class UnionAndShapeTests {

  private static readonly JvmProfile[] Profiles = [JvmProfile.Java8, JvmProfile.Java17, JvmProfile.Java21];

  /// <summary><c>union&lt;f64, i32&gt;</c>: member 0 the double, member 1 the integer.</summary>
  private static readonly IrType DoubleOrNumber = IrType.Union(IrType.F64, IrType.I32);

  private static IReadOnlyList<GeneratedFile> Classes(IrModule module, JvmProfile profile)
    => JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile), profile with { PackageFormat = JvmPackageFormat.Class });

  private static byte[] ClassBytes(IReadOnlyList<GeneratedFile> files, string path) => files.Single(file => file.Path == path).GetBytes();

  private static bool Mentions(byte[] bytes, string text) => Encoding.ASCII.GetString(bytes).Contains(text, StringComparison.Ordinal);

  /// <summary>
  /// <c>Pick(which)</c> makes 2.5, 3 or a NaN; its tag, its checked integer, <c>==</c> and <c>!=</c> of
  /// two picks, a NaN equal to nothing; a payload read from a union made in place, of another member.
  /// </summary>
  private static IrModule ScalarModule() {
    var which = new IrLocal("which", IrType.I32);
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    IrConst I(int value) => new(IrType.I32, value);
    IrConst D(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));
    IrExpr Is(int value) => new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), I(value));
    IrCall Pick(IrLocal local) => new("Pick", DoubleOrNumber, [new IrLocalRef(local)]);
    IrFunction Public(string name, IrType returns, IrLocal[] parameters, IrExpr value) => new(name, true, returns, parameters, [], new IrBlock([new IrReturn(value)]));
    return new IrModule("Scalars", [
      new IrFunction("Pick", false, DoubleOrNumber, [which], [], new IrBlock([
        new IrIf(Is(0), new IrBlock([new IrReturn(new IrUnionOf(DoubleOrNumber, 0, D(2.5)))]), null),
        new IrIf(Is(1), new IrBlock([new IrReturn(new IrUnionOf(DoubleOrNumber, 1, I(3)))]), null),
        new IrReturn(new IrUnionOf(DoubleOrNumber, 0, D(double.NaN)))
      ])),
      Public("ScalarTag", IrType.I32, [which], new IrUnionTagOf(Pick(which))),
      Public("ScalarNumber", IrType.I32, [which], new IrUnionValue(Pick(which), 1)),
      Public("ScalarSame", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Pick(a), Pick(b))),
      Public("ScalarDiffers", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.NotEqual, Pick(a), Pick(b))),
      Public("DirectWrong", IrType.String, [], new IrUnionValue(new IrUnionOf(UnionCases.NumberOrText, 0, I(7)), 1))
    ]);
  }

  private static IReadOnlyList<(string Function, int[] Arguments)> ScalarCalls() {
    var calls = new List<(string, int[])>();
    foreach (var function in new[] { "ScalarTag", "ScalarNumber" })
      calls.AddRange(Enumerable.Range(0, 3).Select(which => (function, new[] { which })));

    foreach (var function in new[] { "ScalarSame", "ScalarDiffers" })
      calls.AddRange([(function, [0, 0]), (function, [1, 1]), (function, [2, 2]), (function, [0, 1])]);

    calls.Add(("DirectWrong", []));
    return calls;
  }

  [Test]
  public void From61_AUnionIsASealedInterfaceOfRecords() {
    var files = Classes(UnionCases.Module(), JvmProfile.Java17);
    var union = ClassBytes(files, "Unions$Int32OrString.class");
    var member = ClassBytes(files, "Unions$Int32OrString$String.class");
    Assert.Multiple(() => {
      Assert.That(Mentions(union, "PermittedSubclasses") && Mentions(union, "Unions$Int32OrString$Int32"), "the interface is sealed");
      Assert.That(Mentions(member, "java/lang/Record") && Mentions(member, "Record"), "the member is a record");
      Assert.That(files.Select(file => file.Path), Does.Contain("Unions$BooleanOrDoubleOrInt32OrString$Double.class"), "four members");
      Assert.That(files.Select(file => file.Path), Does.Contain("Unions$BoxOrPointOrOptionalInt32OrString$OptionalInt32.class"), "every kind of member");
    });
  }

  [Test]
  public void Before61_AUnionIsAnAbstractClassOfFinalSubclasses() {
    var files = Classes(UnionCases.Module(), JvmProfile.Java8);
    var union = ClassBytes(files, "Unions$Int32OrString.class");
    var member = ClassBytes(files, "Unions$Int32OrString$String.class");
    Assert.That(Mentions(union, "PermittedSubclasses"), Is.False);
    Assert.That(Mentions(member, "java/lang/Record"), Is.False);
    Assert.That(Mentions(member, "Unions$Int32OrString"), Is.True, "the member extends the union's class");
  }

  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var union = IrType.Union(IrType.Struct(UnionCases.Point), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) { Types = [UnionCases.Point] };
    Assert.That(JvmEmitter.Check(module).Select(problem => problem.ToString()), Has.Some.Contains(JvmEmitter.UnsupportedConstructCode).And.Some.Contains($"== of {union}"));
  }

  [Test]
  public void ComparingAUnionWithAnOptionalDouble_IsRefused() {
    var union = IrType.Union(IrType.Optional(IrType.F64), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(a), new IrLocalRef(b)))]))]);
    Assert.That(JvmEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains($"== of {union}"));
  }

  [Test]
  public void AUnionWithoutComparison_IsAccepted() {
    var module = UnionCases.Module();
    Assert.That(JvmEmitter.Check(module, JvmProfile.Java8), Is.Empty);
    Assert.That(JvmEmitter.Check(ScalarModule()), Is.Empty);
  }

  [TestCaseSource(nameof(ComparableMembers))]
  public void AnOptionalMember_IsComparedUnlessItIsAFloat(IrType held, bool refused) {
    var union = IrType.Union(IrType.Optional(held), IrType.I32);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))])), UnionCases.BoxConstructor()]) { Types = [UnionCases.Box] };
    var messages = JvmEmitter.Check(module).Select(problem => problem.Message);
    Assert.That(messages, refused ? Has.Some.Contains($"== of {union}") : Is.Empty);
  }

  private static IEnumerable<TestCaseData> ComparableMembers() {
    yield return new TestCaseData(IrType.String, false).SetName("AnOptionalString_IsCompared");
    yield return new TestCaseData(IrType.Object(UnionCases.Box), false).SetName("AnOptionalObject_IsCompared");
    yield return new TestCaseData(IrType.I64, false).SetName("AnOptionalLong_IsCompared");
    yield return new TestCaseData(IrType.F32, true).SetName("AnOptionalSingle_IsRefused");
    yield return new TestCaseData(IrType.Array(IrType.I32), true).SetName("AnOptionalArray_IsRefused");
  }

  [TestCaseSource(nameof(MemberNames))]
  public void AMember_IsAClassNamedByWhatItIs(IrType member, string name) {
    var union = IrType.Union(member, IrType.String);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [new IrLocal("a", union)], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))]) { Types = [UnionCases.Point] };
    Assert.That(Classes(module, JvmProfile.Java17).Select(file => file.Path), Has.Some.EndsWith("$" + name + ".class"));
  }

  private static IEnumerable<TestCaseData> MemberNames() {
    (IrType, string)[] names = [
      (IrType.Bool, "Boolean"), (IrType.I8, "Int8"), (IrType.U8, "UInt8"), (IrType.I16, "Int16"), (IrType.U16, "UInt16"), (IrType.I32, "Int32"),
      (IrType.U32, "UInt32"), (IrType.I64, "Int64"), (IrType.U64, "UInt64"), (IrType.F32, "Single"), (IrType.F64, "Double"),
      (IrType.Optional(IrType.I32), "OptionalInt32"), (IrType.Optional(IrType.Array(IrType.I32)), "OptionalArrayOfInt32"), (IrType.Struct(UnionCases.Point), "Point")
    ];
    return names.Select(entry => new TestCaseData(entry.Item1, entry.Item2).SetName($"AMember_IsAClassNamedByWhatItIs({entry.Item2})"));
  }

  [Test]
  public void TwoUnionsOfOneName_AreNumbered() {
    var named = new IrStructType("Int32", [new IrField("X", IrType.I32, false)]);
    var (first, second) = (IrType.Union(IrType.I32, IrType.String), IrType.Union(IrType.Struct(named), IrType.String));
    var module = new IrModule("M", [
      new IrFunction("F", true, IrType.I32, [new IrLocal("a", first)], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))])),
      new IrFunction("G", true, IrType.I32, [new IrLocal("b", second)], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))
    ]) { Types = [named] };
    Assert.That(Classes(module, JvmProfile.Java17).Select(file => file.Path), Does.Contain("M$Int32OrString.class").And.Contain("M$Int32OrString2.class"));
  }

  /// <summary>
  /// <c>union&lt;f32, i64&gt;</c> compared by <c>fcmpl</c> and <c>lcmp</c>, a NaN equal to nothing, its
  /// long read back; and the <c>u8</c> payload of <c>union&lt;u8, str&gt;</c>, read back unsigned.
  /// </summary>
  private static IrModule WideModule() {
    var singleOrLong = IrType.Union(IrType.F32, IrType.I64);
    var byteOrText = IrType.Union(IrType.U8, IrType.String);
    int Of(IrType union, IrType member) => union.UnionType!.Members.ToList().IndexOf(member);
    var which = new IrLocal("which", IrType.I32);
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    IrExpr Is(int value) => new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), new IrConst(IrType.I32, value));
    IrExpr Single(double value) => new IrUnionOf(singleOrLong, Of(singleOrLong, IrType.F32), new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, value)));
    IrCall Wide(IrLocal local) => new("Wide", singleOrLong, [new IrLocalRef(local)]);
    IrFunction Public(string name, IrType returns, IrLocal[] parameters, IrExpr value) => new(name, true, returns, parameters, [], new IrBlock([new IrReturn(value)]));
    return new IrModule("Wides", [
      new IrFunction("Wide", false, singleOrLong, [which], [], new IrBlock([
        new IrIf(Is(0), new IrBlock([new IrReturn(Single(1.5))]), null),
        new IrIf(Is(1), new IrBlock([new IrReturn(new IrUnionOf(singleOrLong, Of(singleOrLong, IrType.I64), new IrConst(IrType.I64, 5_000_000_000L)))]), null),
        new IrReturn(Single(double.NaN))
      ])),
      Public("WideSame", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Wide(a), Wide(b))),
      Public("WideDiffers", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.NotEqual, Wide(a), Wide(b))),
      Public("WideLong", IrType.I64, [which], new IrUnionValue(Wide(which), Of(singleOrLong, IrType.I64))),
      Public("ByteValue", IrType.I32, [], new IrConvert(IrType.I32, new IrUnionValue(new IrUnionOf(byteOrText, Of(byteOrText, IrType.U8), new IrConst(IrType.U8, 200)), Of(byteOrText, IrType.U8)), IrConversion.Wrap))
    ]);
  }

  private static IReadOnlyList<(string Function, int[] Arguments)> WideCalls() {
    var calls = new List<(string, int[])>();
    foreach (var function in new[] { "WideSame", "WideDiffers" })
      calls.AddRange([(function, [0, 0]), (function, [1, 1]), (function, [2, 2]), (function, [0, 1])]);

    calls.AddRange([("WideLong", [1]), ("WideLong", [0]), ("ByteValue", [])]);
    return calls;
  }

  [Test]
  public void ComparingAUnionWithABigInt_IsRefused()
    => Assert.That(JvmEmitter.Check(BigNumberUnionCases.Module()).Select(problem => problem.Message), Has.Some.Contains($"== of {BigNumberUnionCases.BigOrNumber}"));

  /// <summary>The cases of the union of a BigInt and a Number but its comparisons, which are refused, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var all = BigNumberUnionCases.Module();
    var module = all with { Functions = [.. all.Functions.Where(function => function.Name is not ("BigSame" or "BigDiffers"))] };
    var calls = BigNumberUnionCases.Calls().Where(call => call.Function is not ("BigSame" or "BigDiffers")).ToList();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    foreach (var profile in Profiles)
      Assert.That(Run(module, "BigUnions", profile, calls, "System.out.println(true);").Skip(1), Is.EqualTo(expected), profile.Name);
  }

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("Slow")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = FreshUnionCases.Module();
    var calls = FreshUnionCases.Calls().ToList();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    foreach (var profile in Profiles)
      Assert.That(Run(module, "FreshUnions", profile, calls, "System.out.println(true);").Skip(1), Is.EqualTo(expected), profile.Name);
  }

  [Test]
  public void AUnionOfAFloatAndALong_IsAccepted() => Assert.That(JvmEmitter.Check(WideModule()), Is.Empty);

  /// <summary>A float, a long and an unsigned byte as members, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheWideCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = WideModule();
    var calls = WideCalls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    Assert.That(expected, Does.Contain("trap").And.Contain("200").And.Contain("5000000000"));
    foreach (var profile in Profiles)
      Assert.That(Run(module, "Wides", profile, calls, "System.out.println(true);").Skip(1), Is.EqualTo(expected), profile.Name);
  }

  /// <summary>Test design 1–4 and 6: every kind of member against the interpreter, and the classes sealed and records from 61, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheUnionCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = UnionCases.Module();
    var calls = UnionCases.Calls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    foreach (var profile in Profiles) {
      var reflection = profile.MajorVersion >= JvmEmitter.SealedRecordsVersion
        ? "System.out.println(Unions$Int32OrString.class.isSealed() && Unions$Int32OrString$String.class.isRecord());"
        : "System.out.println(java.lang.reflect.Modifier.isAbstract(Unions$Int32OrString.class.getModifiers()) && java.lang.reflect.Modifier.isFinal(Unions$Int32OrString$String.class.getModifiers()));";
      var lines = Run(module, "Unions", profile, calls, reflection);
      Assert.That(lines[0], Is.EqualTo("true"), profile.Name);
      Assert.That(lines.Skip(1), Is.EqualTo(expected), profile.Name);
    }
  }

  /// <summary>The scalars, a NaN that equals nothing and a payload of another member of a union made in place, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheScalarCases_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = ScalarModule();
    var calls = ScalarCalls();
    var expected = calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments)).ToList();
    Assert.That(expected, Has.Some.EqualTo("trap"));
    foreach (var profile in Profiles)
      Assert.That(Run(module, "Scalars", profile, calls, "System.out.println(true);").Skip(1), Is.EqualTo(expected), profile.Name);
  }

  /// <summary>Test design 5: a record written through an alias is read through the original, and the record is a final class, on every profile.</summary>
  [Test, Category("Slow")]
  public void TheShapes_ComputeWhatTheInterpreterComputes_OnEveryProfile() {
    var module = ShapeCases.Module();
    var shape = module.Types.OfType<IrClassType>().First(type => type.IsShape).Name;
    var calls = ShapeCases.Calls();
    var expected = calls.Select(ShapeCases.Expected);
    var driver = string.Concat(calls.Select(call => $"    run(() -> Shapes.{call.Function}({(call.Argument is bool flag ? (flag ? "true" : "false") : Convert.ToString(call.Argument, CultureInfo.InvariantCulture))}));\n"));
    foreach (var profile in Profiles) {
      var lines = RunHarness(Classes(module, profile), Harness($"System.out.println(java.lang.reflect.Modifier.isFinal({shape}.class.getModifiers()));", driver)).Split('\n');
      Assert.That(lines[0], Is.EqualTo("true"), "the shape is a final class");
      Assert.That(lines.Skip(1), Is.EqualTo(expected), profile.Name);
    }
  }

  private static string[] Run(IrModule module, string owner, JvmProfile profile, IEnumerable<(string Function, int[] Arguments)> calls, string first) {
    var driver = string.Concat(calls.Select(call => $"    run(() -> {owner}.{call.Function}({string.Join(", ", call.Arguments)}));\n"));
    return RunHarness(Classes(module, profile), Harness(first, driver)).Split('\n');
  }

  /// <summary>The harness: a first line of its own, then each call as the runners print it, <c>trap</c> for a <c>ClassCastException</c>.</summary>
  private static string Harness(string first, string calls) => $$"""
    public class Harness {
      interface Call { Object get(); }

      static String show(Object value) {
        if (value instanceof Double) {
          double d = (Double) value;
          if (d == Math.rint(d) && !Double.isInfinite(d)) return Long.toString((long) d);
        }
        return String.valueOf(value);
      }

      static void run(Call call) {
        try {
          System.out.println(show(call.get()));
        } catch (ClassCastException e) {
          System.out.println("trap");
        }
      }

      public static void main(String[] args) {
        {{first}}
    {{calls}}  }
    }
    """;

}
