using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Jvm;

/// <summary>The value of a static array is the one its class initializer gives it, or the class is refused (#2982).</summary>
[TestFixture]
public sealed class JvmStaticArrayTests {

  private const string Unread = "the value of the static array 'T.A' cannot be read from the static initializer of the class";

  private static byte[] Class(string members) => JvmTestHarness.CompileClass("T", $"public class T {{ {members} }}");

  private static void AssertRefused(string members, string message) {
    var result = JvmFrontend.Import("T.class", Class(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(d => (d.Code, d.Message)), Is.EqualTo(new[] { (JvmFrontend.UnsupportedOpcodeCode, message) }));
  }

  [TestCase("static int[] A = make(); static int[] make() { return new int[] { 5, 6, 7 }; }", 567)]
  [TestCase("static int[] A = make(3); static int[] make(int n) { int[] r = new int[n]; for (int i = 0; i < n; i++) r[i] = i + 1; return r; }", 123)]
  [TestCase("static int[] A = make(4000000000L, 1L); static int[] make(long a, long b) { return new int[] { (int)(a / 1000000000L), (int)b }; }", 41)]
  [TestCase("static int[] A = make(1f, 2.5f); static int[] make(float a, float b) { return new int[] { (int)a, (int)(b * 2f) }; }", 15)]
  [TestCase("static int[] A = make(1.0, 3.5); static int[] make(double a, double b) { return new int[] { (int)a, (int)(b * 2.0) }; }", 17)]
  [TestCase("static int[] A = make(true, false); static int[] make(boolean a, boolean b) { return new int[] { a ? 3 : 4, b ? 3 : 4 }; }", 34)]
  [TestCase("static int[] A = make(\"abc\"); static int[] make(String s) { return new int[] { s.length(), 2 }; }", 32)]
  [TestCase("static int[] A = make((byte)7, 'a', (short)-300, 100000); static int[] make(byte a, char b, short c, int d) { return new int[] { a, b - 90, c + 302, d / 50000 }; }", 7722)]
  public void ArrayMadeByAMethodWithConstantArguments_HasItsElements(string members, int expected) {
    var module = JvmTestHarness.ImportAndVerify("T.class", Class(members + " public static int f() { int s = 0; for (int i = 0; i < A.length; i++) s = s * 10 + A[i]; return s; }"));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
    Assert.That(module.Globals.Single().Initializer, Is.TypeOf<IrCall>());

    // The global's initializer makes the array: the class initializer does not call the method a second time.
    var initializer = module.Functions.Single(function => function.Name == module.Initializer);
    Assert.That(IrTree.Nodes(initializer.Body).OfType<IrCall>(), Is.Empty);
    Assert.That(IrTree.Nodes(initializer.Body), Is.Empty);
  }

  [Test]
  public void ArrayMadeByAMethodOfAnotherClass_HasItsElements() {
    var jar = JvmTestHarness.PackJar(JvmTestHarness.CompileClasses(
      ("Helper.java", "public class Helper { static int[] make(int n) { return new int[] { n, n + 1 }; } }"),
      ("Main.java", "public class Main { static int[] A = Helper.make(3); public static int f() { return A[0] * 10 + A[1]; } }")));
    Assert.That(IrInterpreter.Call(JvmTestHarness.ImportAndVerify("app.jar", jar), "f", []), Is.EqualTo(34));
  }

  [TestCase("static int N = 3; static { if (N > 2) N = 9; } static int[] A = make();", TestName = "Read_BehindABranch")]
  [TestCase("static int N; static { for (int i = 0; i < 3; i++) N += i; } static int[] A = make();", TestName = "Read_BehindALoop")]
  [TestCase("static int N; static { try { N = 6 / N; } catch (ArithmeticException e) { N = 4; } } static int[] A = make();", TestName = "Read_BehindATry")]
  [TestCase("static int N = 3; static int[] A = make(); static { if (N > 2) N = 9; try { N = 6 / N; } catch (ArithmeticException e) { N = 4; } }", TestName = "Read_InFrontOfABranchAndATry")]
  public void ArraySetOnceBesideABranch_IsRead(string members) {
    var module = JvmTestHarness.ImportAndVerify("T.class", Class(members + " static int[] make() { return new int[] { 5 }; } public static int f() { return A[0]; }"));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(5));
  }

  [TestCase("static { if (N > 2) A = new int[] { 1 }; }", TestName = "Refused_Listed_InABranch")]
  [TestCase("static { if (N > 2) A = a(); }", TestName = "Refused_Made_InABranch")]
  [TestCase("static { A = N > 2 ? a() : b(); }", TestName = "Refused_JumpToTheStore")]
  [TestCase("static { do { A = a(); N--; } while (N > 0); }", TestName = "Refused_InALoop")]
  [TestCase("static { switch (N) { case 1: N = 2; break; case 3: A = a(); break; default: N = 7; } }", TestName = "Refused_InASwitch")]
  [TestCase("static { switch (N) { case 1: N = 2; break; case 3000: A = a(); break; default: N = 7; } }", TestName = "Refused_InASparseSwitch")]
  [TestCase("static { try { A = a(); N = 1 / N; } catch (ArithmeticException e) { N = 5; } }", TestName = "Refused_InATry")]
  [TestCase("static { try { N = 1 / N; } catch (ArithmeticException e) { A = a(); } }", TestName = "Refused_InAHandler")]
  [TestCase("static { A = a(); N = A[0]; A = b(); }", TestName = "Refused_SetTwice")]
  [TestCase("static { int[] t = new int[2]; t[1] = N; A = t; }", TestName = "Refused_ComputedInALocal")]
  [TestCase("static { A = new int[] { 1, N, 3 }; }", TestName = "Refused_ElementThatIsNoConstant")]
  [TestCase("static { A = new int[N]; }", TestName = "Refused_LengthThatIsNoConstant")]
  [TestCase("static { int k = N; A = c(k); }", TestName = "Refused_ArgumentThatIsNoConstant")]
  [TestCase("static { String s = N > 1 ? \"x\" : \"y\"; A = d(s); }", TestName = "Refused_ArgumentThatIsALocalText")]
  [TestCase("static int[] B; static { B = A = a(); }", TestName = "Refused_OneArrayInTwoFields")]
  public void ArraySetInAnotherWay_IsRefused(string members) => AssertRefused(
    $"static int N = 3; static int[] A; {members} static int[] a() {{ return new int[] {{ 1 }}; }} static int[] b() {{ return new int[] {{ 2 }}; }} static int[] c(int n) {{ return new int[] {{ n }}; }} static int[] d(String s) {{ return new int[] {{ s.length() }}; }} public static int f() {{ return A.length; }}",
    Unread);

  [TestCase("return new int[] { N };", TestName = "Refused_MakerReadsAField")]
  [TestCase("N = 4; return new int[] { 1 };", TestName = "Refused_MakerWritesAField")]
  [TestCase("return new int[] { other() };", TestName = "Refused_MakerCallsAReader")]
  public void ArrayMadeWithAnotherEffect_IsRefused(string body) => AssertRefused(
    $"static int N = 3; static int[] A = make(); static int[] make() {{ {body} }} static int other() {{ return N; }} public static int f() {{ return A[0]; }}",
    "the static array 'T.A' is made by 'make', which has effects beyond its result");

  [Test]
  public void ArraySetByAnotherClass_IsRefused() {
    var jar = JvmTestHarness.PackJar(JvmTestHarness.CompileClasses(
      ("Data.java", "public class Data { static int[] A; public static int f() { return A[0]; } }"),
      ("Main.java", "public class Main { static { Data.A = new int[] { 4 }; } public static int g() { return Data.A[0]; } }")));
    var result = JvmFrontend.Import("app.jar", jar);
    Assert.That(result.Diagnostics.Select(d => d.Message), Is.EqualTo(new[] { Unread.Replace("T.A", "Data.A") }));
  }

  // javac stores every element; other compilers leave out the zeros, so these initializers are written by hand.
  [TestCase(3, new[] { 0, 2 }, ExpectedResult = new object[] { 7, 0, 7 })]
  [TestCase(2, new[] { 0, 1 }, ExpectedResult = new object[] { 7, 7 })]
  [TestCase(2, new int[0], ExpectedResult = new object[] { 0, 0 })]
  [TestCase(0, new int[0], ExpectedResult = new object[0])]
  public object[] ArrayFilledInPart_KeepsTheElementsAndTheZeros(int length, int[] stored) {
    var builder = new JvmTestHarness.SyntheticClassBuilder();
    var self = builder.AddClass("T");
    builder.SetClasses(self, builder.AddClass("java/lang/Object"));
    var field = builder.AddRef(9, self, builder.AddNameAndType("A", "[I"));
    byte Iconst(int value) => (byte)(3 + value);
    byte[] listing = [Iconst(length), 0xBC, 10, .. stored.SelectMany(at => new byte[] { 0x59, Iconst(at), 0x10, 7, 0x4F }), 0xB3, (byte)(field >> 8), (byte)field, 0xB1];
    var code = builder.AddUtf8("Code");
    builder.AddField(0x0009, builder.AddUtf8("A"), builder.AddUtf8("[I"));
    builder.AddMethod(0x0008, builder.AddUtf8("<clinit>"), builder.AddUtf8("()V"), (code, JvmTestHarness.SyntheticClassBuilder.BuildCodeAttribute(4, 0, listing)));
    builder.AddMethod(0x0009, builder.AddUtf8("at"), builder.AddUtf8("(I)I"), (code, JvmTestHarness.SyntheticClassBuilder.BuildCodeAttribute(2, 1, [0xB2, (byte)(field >> 8), (byte)field, 0x1A, 0x2E, 0xAC])));
    builder.AddMethod(0x0009, builder.AddUtf8("count"), builder.AddUtf8("()I"), (code, JvmTestHarness.SyntheticClassBuilder.BuildCodeAttribute(1, 0, [0xB2, (byte)(field >> 8), (byte)field, 0xBE, 0xAC])));
    var module = JvmTestHarness.ImportAndVerify("T.class", builder.Build());
    Assert.That(IrInterpreter.Call(module, "count", []), Is.EqualTo(length));
    return [.. Enumerable.Range(0, length).Select(at => IrInterpreter.Call(module, "at", [at])!)];
  }

}
