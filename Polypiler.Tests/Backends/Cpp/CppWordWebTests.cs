using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppWordFieldTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The parts of a variable of any size that have nothing to do with each other. Every module is run by the interpreter before
/// and after; the C++ is built and run in <c>tests/features/lang/cpp/be-cpp-words.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWordWebTests {

  /// <summary>A number of more than a word.</summary>
  private const string Wide = "BigInt(n) * 0x9E3779B97F4A7C15F39CC060n - 77n";

  /// <summary>The variables the C++ has for <c>x</c>, with their types, in the order they are declared.</summary>
  private static string Of(string body) {
    var module = Same(Script($"export function f(n) {{ const wide = [{Wide}, 5n]; {body} }}"));
    var function = Named(module, "f")!;
    var declared = IrBodies.Statements(function.Body).OfType<IrDeclare>().Select(declaration => declaration.Local).Where(local => local.Name == "x" || local.Name.StartsWith("x_", StringComparison.Ordinal)).ToList();
    Assert.That(declared, Is.Unique);
    Assert.That(function.Locals.Where(local => local.Name == "x" || local.Name.StartsWith("x_", StringComparison.Ordinal)), Is.EquivalentTo(declared));
    return string.Join(' ', declared.Select(local => $"{local.Name}:{local.Type}"));
  }

  /// <summary>A part whose values are words, or of which the low bits are read alone, is a word; all such parts are one variable.</summary>
  [TestCase("let x = wide[0]; x = x & M; return String(x >> 3n);", "x:u64")]
  [TestCase("let x = wide[0]; const y = x >> 70n; x = x & M; return String((x >> 3n) + y);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; x = (x * 5n) & M; x = (x ^ (x >> 7n)) & M; x = x + 9n & M; return String(x);", "x:u64")]
  [TestCase("let x = 7n; let s = x >> 2n; x = wide[0]; s += x >> 3n; x = s & M; return String(x >> 3n);", "x:u64 x_2:bigint")]
  [TestCase("let x = wide[0]; return String(x >> 3n);", "x:bigint")]
  [TestCase("let x = wide[0]; x = x * x; return String(x >> 3n);", "x:bigint")]
  public void AVariable_IsAWordInTheParts(string body, string variables) => Assert.That(Of(body), Is.EqualTo(variables));

  /// <summary>Where writes of two ways reach one read, they are one part.</summary>
  [TestCase("let x = wide[0]; if (n > 2) x = x & M; return String(x >> 3n);", "x:bigint")]
  [TestCase("let x = wide[0]; if (n > 2) x = x & M; else x = 5n; return String(x >> 3n);", "x:u64")]
  [TestCase("let x = wide[0]; if (n > 2) { x = x & M; return String(x >> 3n); } return String(x >> 4n);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; if (n > 2) { x = x & M; } else { return String(x >> 4n); } return String(x >> 3n);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; if (n > 200) throw new Error(String(x)); x = x & M; return String(x >> 3n);", "x:bigint x_2:u64")]
  public void AChoice_JoinsWhatReachesTheReadBehindIt(string body, string variables) => Assert.That(Of(body), Is.EqualTo(variables));

  /// <summary>What a pass of a loop leaves reaches the next one, by its end and by <c>continue</c>, and what is behind it by <c>break</c>.</summary>
  [TestCase("let x = wide[0]; for (let i = 0; i < 3; ++i) { x = (x + 3n) & M; x ^= x >> 9n; } return String(x & M);", "x:u64")]
  [TestCase("let x = wide[0]; for (let i = 0; i < 3; ++i) { x = (x + 3n) & M; x = (x ^ (x >> 9n)) * 5n; } return String(x >> 1n);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; let i = 0; while (i++ < 3) { x = (x + 3n) & M; if (i === n) { x = x * x; continue; } x ^= x >> 9n; } return String(x >> 1n);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; let i = 0; do { x = (x + 3n) & M; if (i === n) { x = x * x; break; } x ^= x >> 9n; } while (++i < 4); return String(x >> 1n);", "x:bigint x_2:u64")]
  [TestCase("let x = 0n, s = 0; for (let i = 0; i < 3; ++i) { x = wide[i & 1]; s += Number((x >> 70n) & 7n); x = x & M; s += Number((x >> 3n) & 7n); } return String(s);", "x:bigint x_2:u64")]
  [TestCase("let x = wide[0]; for (const w of wide) { x = (x + w) & M; x ^= x >> 9n; } return String(x & M);", "x:u64")]
  [TestCase("let s = 0n; for (let i = 0; i < 3; ++i) { let x; x = wide[i & 1]; s ^= x >> 9n; x = s & M; s += x >> 3n; } return String(s);", "x:bigint x_2:u64")]
  public void ALoop_CarriesItsWritesAround(string body, string variables) => Assert.That(Of(body), Is.EqualTo(variables));

  /// <summary>What the statements do not show, or what may leave a statement at any place, keeps a variable whole.</summary>
  [TestCase("let x = wide[0]; const y = x >> 70n; const g = () => { x = x + 1n; }; x = x & M; g(); return String((x >> 3n) + y);")]
  [TestCase("let x = wide[0]; const y = x >> 70n; try { x = x & M; if (n > 2) throw new Error('a'); x = x * x; } catch { x = x + 1n; } return String((x >> 3n) + y);")]
  [TestCase("let x = wide[0]; const y = x >> 70n; switch (n) { case 1: x = x & M; break; case 2: x = x * x; break; } return String((x >> 3n) + y);")]
  public void AnythingElse_KeepsTheVariable(string body) => Assert.That(Of(body), Is.EqualTo("x:bigint"));

  /// <summary>A switch the variable does not stand in may still leave the loop around it: the second write is one with the first value, and only the product between them is a word.</summary>
  [Test]
  public void ASwitchBeside_MayLeaveTheLoop()
    => Assert.That(Of("let x = wide[0]; for (let i = 0; i < 4; ++i) { x = (x * 3n) & M; x ^= x >> 9n; switch (n) { case 1: continue; case 2: break; default: n -= 1; } x = x * x; } return String(x >> 1n);"), Is.EqualTo("x:bigint x_2:u64"));

  /// <summary>A word that is only made one of any size again is no gain: the variable stays one.</summary>
  [Test]
  public void AWordThatIsWidenedAtOnce_StaysWithTheVariable()
    => Assert.That(Of("let x = BigInt(n >>> 0); x = x ^ wide[0]; x = x ^ (x >> 5n); return String(x);"), Is.EqualTo("x:bigint"));

  /// <summary>A part is declared where it is first written, unless something else names it in front of that.</summary>
  [TestCase("let x = wide[0]; const y = x >> 70n; x = x & M; return String((x >> 3n) + y);", true)]
  [TestCase("let x = wide[0]; const y = x >> 70n; if (n > 2) { x = x & M; x ^= x >> 3n; return String(x); } return String(y);", true)]
  [TestCase("let x = wide[0]; const y = x >> 70n; if (n > 2) x = x & M; else x = 5n; return String((x >> 3n) + y);", false)]
  public void APart_IsDeclaredWithItsFirstValue(string body, bool isFirst) {
    var module = Same(Script($"export function f(n) {{ const wide = [{Wide}, 5n]; {body} }}"));
    Assert.That(IrBodies.Statements(Named(module, "f")!.Body).OfType<IrDeclare>().Single(declaration => declaration.Local.Name == "x_2").Initializer is not null, Is.EqualTo(isFirst));
  }

  /// <summary>No new variable has the name of another one.</summary>
  [Test]
  public void ThePart_HasANameOfItsOwn()
    => Assert.That(Of("const x_2 = n + 1; let x = wide[0]; const y = x >> 70n; x = x & M; return String((x >> 3n) + y + BigInt(x_2));"), Does.Contain("x:bigint").And.Contain("x_3:u64"));

}
