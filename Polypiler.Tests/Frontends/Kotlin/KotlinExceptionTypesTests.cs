using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Every Kotlin exception the frontend throws or catches is one fixed .NET type (#2600), in the
/// interpreter and in the C# the backend writes, compiled and run: the table of
/// <c>docs/architecture/KOTLIN-FRONTEND.md</c>, "Exceptions as .NET types". The Kotlin class of each
/// case is the one the pinned <c>kotlinc</c> throws (<c>System.arraycopy</c> and <c>copyInto</c> an
/// <c>ArrayIndexOutOfBoundsException</c>, <c>substring</c> a <c>StringIndexOutOfBoundsException</c>,
/// both <c>IndexOutOfBoundsException</c>s).
/// </summary>
[TestFixture]
public sealed class KotlinExceptionTypesTests {

  /// <summary>One module of every case, so that the C# is compiled once.</summary>
  private const string Source = """
    fun thrown(a: Int): Int = when (a) {
      0 -> throw IndexOutOfBoundsException("x")
      1 -> throw ArrayIndexOutOfBoundsException("x")
      2 -> throw IllegalArgumentException("x")
      3 -> throw IllegalStateException("x")
      4 -> throw ArithmeticException("x")
      5 -> throw NullPointerException("x")
      6 -> throw NumberFormatException("x")
      7 -> throw UnsupportedOperationException("x")
      8 -> throw NoSuchElementException("x")
      9 -> throw ClassCastException("x")
      10 -> throw RuntimeException("x")
      11 -> throw Exception("x")
      12 -> throw Throwable("x")
      else -> a
    }
    fun catchIndex(a: Int): Int = try { thrown(a) } catch (e: IndexOutOfBoundsException) { -1 }
    fun catchArgument(a: Int): Int = try { thrown(a) } catch (e: IllegalArgumentException) { -1 }
    fun catchState(a: Int): Int = try { thrown(a) } catch (e: IllegalStateException) { -1 }
    fun catchArithmetic(a: Int): Int = try { thrown(a) } catch (e: ArithmeticException) { -1 }
    fun catchNull(a: Int): Int = try { thrown(a) } catch (e: NullPointerException) { -1 }
    fun catchFormat(a: Int): Int = try { thrown(a) } catch (e: NumberFormatException) { -1 }
    fun catchUnsupported(a: Int): Int = try { thrown(a) } catch (e: UnsupportedOperationException) { -1 }
    fun catchElement(a: Int): Int = try { thrown(a) } catch (e: NoSuchElementException) { -1 }
    fun catchCast(a: Int): Int = try { thrown(a) } catch (e: ClassCastException) { -1 }
    fun catchRuntime(a: Int): Int = try { thrown(a) } catch (e: RuntimeException) { -1 }
    fun catchException(a: Int): Int = try { thrown(a) } catch (e: Exception) { -1 }
    fun catchThrowable(a: Int): Int = try { thrown(a) } catch (e: Throwable) { -1 }
    fun arraycopy(from: Int, length: Int): Int {
      val s = intArrayOf(1, 2, 3, 4)
      val t = IntArray(4)
      System.arraycopy(s, from, t, 0, length)
      return t[0] * 1000 + t[1] * 100 + t[2] * 10 + t[3]
    }
    fun copyInto(from: Int, to: Int): Int {
      val s = intArrayOf(1, 2, 3, 4)
      val t = IntArray(2)
      s.copyInto(t, 0, from, to)
      return t[0] * 10 + t[1]
    }
    fun cut(from: Int): Int = "abc".substring(from).length
    fun cutRange(from: Int, to: Int): Int = "abc".substring(from, to).length
    fun caughtCopy(from: Int): Int = try { arraycopy(from, 2) } catch (e: IndexOutOfBoundsException) { -1 }
    fun missedCopy(from: Int): Int = try { arraycopy(from, 2) } catch (e: IllegalArgumentException) { -1 }
    fun caughtCut(from: Int): Int = try { cut(from) } catch (e: IndexOutOfBoundsException) { -1 }
    fun missedCut(from: Int): Int = try { cut(from) } catch (e: IllegalArgumentException) { -1 }
    fun divided(a: Int): Int = try { 10 / a } catch (e: ArithmeticException) { -1 }
    fun missedDivision(a: Int): Int = try { 10 / a } catch (e: IllegalStateException) { -1 }
    interface S
    class Q(val s: Int) : S
    class R(val w: Int) : S
    enum class E { A }
    fun listed(a: Int): Int = listOf(1, 2)[a]
    fun stored(a: Int): Int { val l = mutableListOf(1, 2)
      l[a] = 3
      return l[0] + l[1] }
    fun removed(a: Int): Int = mutableListOf(1, 2).removeAt(a)
    fun indexed(a: Int): Int = intArrayOf(1, 2)[a]
    fun unit(a: Int): Int = "abc"[a].code
    fun required(a: Int): Int { require(a > 0)
      return a }
    fun repeated(a: Int): Int = "ab".repeat(a).length
    fun coerced(a: Int): Int = 0.coerceIn(a, 1)
    fun stepped(a: Int): Int { var n = 0
      for (i in 0 until 10 step a) n++
      return n }
    fun named(a: Int): Int = E.valueOf(if (a == 0) "A" else "B").ordinal
    fun checked(a: Int): Int { check(a > 0)
      return a }
    fun failed(a: Int): Int = if (a > 0) a else error("x")
    fun modified(a: Int): Int { val l = mutableListOf(1, 2, 3)
      for (x in l) if (x == a) l.add(4)
      return l.size }
    fun sized(a: Int): Int = IntArray(a).size
    fun forced(a: Int): Int { val s: String? = if (a > 0) "x" else null
      return s!!.length }
    fun cast(a: Int): Int { val s: S = if (a > 0) Q(a) else R(a)
      return (s as Q).s }
    fun firstOf(a: Int): Int = listOf(1, 2).filter { it > a }.first()
    fun lastOf(a: Int): Int = listOf(1, 2).filter { it > a }.last()
    fun valueOf(a: Int): Int = mapOf(1 to 2).getValue(a)
    """;

  private static readonly Lazy<IrModule> _module = new(() => {
    var result = KotlinFrontend.Import("Types.kt", Source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  });

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value).Single().Content, false));

  /// <summary>What the interpreter does: <c>ok</c> and the value, or the name of the class of the exception that leaves the function.</summary>
  private static string Interpreted(string function, object[] arguments) {
    try {
      return "ok " + IrInterpreter.Call(_module.Value, function, arguments);
    } catch (IrException exception) {
      return exception.Class.Name;
    }
  }

  /// <summary>What the compiled C# does: <c>ok</c> and the value, or the full name of the .NET type of the exception that leaves the method.</summary>
  private static string Compiled(string function, object[] arguments) {
    try {
      return "ok " + _compiled.Value.Method(function).Invoke(null, arguments);
    } catch (TargetInvocationException exception) {
      return exception.InnerException!.GetType().FullName!;
    }
  }

  /// <summary>The C# gives the outcome, the interpreter the same with the IR's name of the class: the .NET name without its namespace.</summary>
  private static void Expect(string function, object[] arguments, string expected) => Assert.Multiple(() => {
    Assert.That(Compiled(function, arguments), Is.EqualTo(expected), "C#");
    Assert.That(Interpreted(function, arguments), Is.EqualTo(expected.StartsWith("ok ", StringComparison.Ordinal) ? expected : expected[(expected.LastIndexOf('.') + 1)..]), "interpreter");
  });

  // Test design 1 and 3: the copy of a range outside an array and the cut of one outside a string, and the ranges on their edges.
  [TestCase("arraycopy", 3, 2, "System.IndexOutOfRangeException")]
  [TestCase("arraycopy", -1, 2, "System.IndexOutOfRangeException")]
  [TestCase("arraycopy", 0, -1, "System.IndexOutOfRangeException")]
  [TestCase("arraycopy", 0, 5, "System.IndexOutOfRangeException")]
  [TestCase("arraycopy", 5, 0, "System.IndexOutOfRangeException")]
  [TestCase("arraycopy", 0, 4, "ok 1234")]
  [TestCase("arraycopy", 2, 2, "ok 3400")]
  [TestCase("arraycopy", 4, 0, "ok 0")]
  [TestCase("copyInto", 1, 4, "System.IndexOutOfRangeException")]
  [TestCase("copyInto", -1, 1, "System.IndexOutOfRangeException")]
  [TestCase("copyInto", 3, 5, "System.IndexOutOfRangeException")]
  [TestCase("copyInto", 2, 4, "ok 34")]
  [TestCase("copyInto", 4, 4, "ok 0")]
  [TestCase("cut", 4, 0, "System.IndexOutOfRangeException")]
  [TestCase("cut", -1, 0, "System.IndexOutOfRangeException")]
  [TestCase("cut", 3, 0, "ok 0")]
  [TestCase("cut", 0, 0, "ok 3")]
  [TestCase("cutRange", 0, 4, "System.IndexOutOfRangeException")]
  [TestCase("cutRange", 2, 1, "System.IndexOutOfRangeException")]
  [TestCase("cutRange", 0, 3, "ok 3")]
  [TestCase("cutRange", 3, 3, "ok 0")]
  public void ARangeOutsideItsArrayOrString_IsAnIndexOutOfRangeException(string function, int first, int second, string expected)
    => Expect(function, function == "cut" ? [first] : [first, second], expected);

  // Test design 2: each row of the table, thrown.
  [TestCase(0, "System.IndexOutOfRangeException")]
  [TestCase(1, "System.IndexOutOfRangeException")]
  [TestCase(2, "System.ArgumentException")]
  [TestCase(3, "System.InvalidOperationException")]
  [TestCase(4, "System.ArithmeticException")]
  [TestCase(5, "System.NullReferenceException")]
  [TestCase(6, "System.FormatException")]
  [TestCase(7, "System.NotSupportedException")]
  [TestCase(8, "System.Collections.Generic.KeyNotFoundException")]
  [TestCase(9, "System.InvalidCastException")]
  [TestCase(10, "System.Exception")]
  [TestCase(11, "System.Exception")]
  [TestCase(12, "System.Exception")]
  [TestCase(13, "ok 13")]
  public void AKotlinException_IsItsDotNetType(int row, string expected)
    => Expect("thrown", [row], expected);

  // Test design 2: each row of the table, caught by its own class and by the classes it derives from in Kotlin; the traps by the class Kotlin throws them as.
  [TestCase("catchIndex", 0)]
  [TestCase("catchIndex", 1)]
  [TestCase("catchArgument", 2)]
  [TestCase("catchArgument", 6)]
  [TestCase("catchState", 3)]
  [TestCase("catchArithmetic", 4)]
  [TestCase("catchNull", 5)]
  [TestCase("catchFormat", 6)]
  [TestCase("catchUnsupported", 7)]
  [TestCase("catchElement", 8)]
  [TestCase("catchCast", 9)]
  [TestCase("catchRuntime", 0)]
  [TestCase("catchRuntime", 8)]
  [TestCase("catchRuntime", 10)]
  [TestCase("catchException", 4)]
  [TestCase("catchException", 11)]
  [TestCase("catchThrowable", 12)]
  [TestCase("caughtCopy", 3)]
  [TestCase("caughtCopy", -1)]
  [TestCase("caughtCut", 4)]
  [TestCase("divided", 0)]
  public void ACatch_CatchesWhatKotlinsCatches(string function, int argument)
    => Expect(function, [argument], "ok -1");

  // Test design 4: a catch of one class of the table and an exception of another, which it passes, as Kotlin's does.
  [TestCase("catchIndex", 2, "System.ArgumentException")]
  [TestCase("catchArgument", 0, "System.IndexOutOfRangeException")]
  [TestCase("catchArgument", 3, "System.InvalidOperationException")]
  [TestCase("catchState", 8, "System.Collections.Generic.KeyNotFoundException")]
  [TestCase("catchState", 7, "System.NotSupportedException")]
  [TestCase("catchElement", 3, "System.InvalidOperationException")]
  [TestCase("catchFormat", 2, "System.ArgumentException")]
  [TestCase("catchArithmetic", 2, "System.ArgumentException")]
  [TestCase("catchNull", 9, "System.InvalidCastException")]
  [TestCase("catchCast", 5, "System.NullReferenceException")]
  [TestCase("catchUnsupported", 3, "System.InvalidOperationException")]
  [TestCase("missedCopy", 3, "System.IndexOutOfRangeException")]
  [TestCase("missedCut", 4, "System.IndexOutOfRangeException")]
  [TestCase("missedDivision", 0, "System.DivideByZeroException")]
  public void ACatchOfAnotherClass_PassesTheException(string function, int argument, string expected)
    => Expect(function, [argument], expected);

  // Test design 2: each operation of the table that fails, and on its edge where it does not.
  [TestCase("listed", 2, "System.IndexOutOfRangeException")]
  [TestCase("listed", -1, "System.IndexOutOfRangeException")]
  [TestCase("listed", 1, "ok 2")]
  [TestCase("stored", 2, "System.IndexOutOfRangeException")]
  [TestCase("stored", 1, "ok 4")]
  [TestCase("removed", 2, "System.IndexOutOfRangeException")]
  [TestCase("removed", 1, "ok 2")]
  [TestCase("indexed", 2, "System.IndexOutOfRangeException")]
  [TestCase("unit", 3, "System.IndexOutOfRangeException")]
  [TestCase("unit", 2, "ok 99")]
  [TestCase("required", 0, "System.ArgumentException")]
  [TestCase("required", 1, "ok 1")]
  [TestCase("repeated", -1, "System.ArgumentException")]
  [TestCase("repeated", 0, "ok 0")]
  [TestCase("coerced", 2, "System.ArgumentException")]
  [TestCase("coerced", 1, "ok 1")]
  [TestCase("stepped", 0, "System.ArgumentException")]
  [TestCase("stepped", 1, "ok 10")]
  [TestCase("named", 1, "System.ArgumentException")]
  [TestCase("named", 0, "ok 0")]
  [TestCase("checked", 0, "System.InvalidOperationException")]
  [TestCase("failed", 0, "System.InvalidOperationException")]
  [TestCase("modified", 1, "System.InvalidOperationException")]
  [TestCase("modified", 0, "ok 3")]
  [TestCase("sized", -1, "System.OverflowException")]
  [TestCase("sized", 0, "ok 0")]
  [TestCase("forced", 0, "System.NullReferenceException")]
  [TestCase("forced", 1, "ok 1")]
  [TestCase("cast", 0, "System.InvalidCastException")]
  [TestCase("cast", 1, "ok 1")]
  [TestCase("firstOf", 2, "System.Collections.Generic.KeyNotFoundException")]
  [TestCase("firstOf", 1, "ok 2")]
  [TestCase("lastOf", 2, "System.Collections.Generic.KeyNotFoundException")]
  [TestCase("valueOf", 0, "System.Collections.Generic.KeyNotFoundException")]
  [TestCase("valueOf", 1, "ok 2")]
  public void AFailingOperation_IsTheDotNetTypeOfItsKotlinException(string function, int argument, string expected)
    => Expect(function, [argument], expected);

  // Where nothing is thrown the body gives its value.
  [TestCase("caughtCopy", 2, "ok 3400")]
  [TestCase("missedCut", 1, "ok 2")]
  [TestCase("missedDivision", 5, "ok 2")]
  [TestCase("catchThrowable", 13, "ok 13")]
  public void ACatchWithNothingThrown_GivesTheValue(string function, int argument, string expected)
    => Expect(function, [argument], expected);

}
