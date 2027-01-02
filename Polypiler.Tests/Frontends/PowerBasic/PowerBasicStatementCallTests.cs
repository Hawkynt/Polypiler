using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// A <c>SUB</c> called without <c>CALL</c> whose first argument starts with a parenthesis (#5025). Every
/// expected value is what the program built by <c>pbc --platform x64</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints, and what is refused here it refuses.
/// </summary>
[TestFixture]
public sealed class PowerBasicStatementCallTests {

  private static PowerBasicImportResult Import(string statement, string dialect) => PowerBasicFrontend.Import("T.BAS", $"""
    DECLARE SUB S(BYVAL a AS LONG)
    DECLARE SUB T(BYVAL a AS LONG, BYVAL b AS LONG)
    DECLARE SUB X(BYVAL a AS STRING)
    i = 3
    {statement}
    END
    SUB S(BYVAL a AS LONG)
      PRINT a
    END SUB
    SUB T(BYVAL a AS LONG, BYVAL b AS LONG)
      PRINT a; b
    END SUB
    SUB X(BYVAL a AS STRING)
      PRINT a
    END SUB

    """, new() { Dialect = dialect });

  private static string Run(string statement, string dialect) {
    var result = Import(statement, dialect);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  [TestCase("S (i + 1) * 2", " 8")]
  [TestCase("S (i) + 1", " 4")]
  [TestCase("S (i)", " 3")]
  [TestCase("S ((i) + 1)", " 4")]
  [TestCase("S (i + 1) * (i - 1)", " 8")]
  [TestCase("S (i) -1", " 2")]
  [TestCase("S (i) \\ 2", " 1")]
  [TestCase("S (i) / 3", " 1")]
  [TestCase("S (i) ^ 2", " 9")]
  [TestCase("S (i) MOD 2", " 1")]
  [TestCase("S (i) <> 3", " 0")]
  [TestCase("S (i) > 2", "-1")]
  [TestCase("S (i) * 2 = 6", "-1")]
  [TestCase("S (i) AND 1", " 1")]
  [TestCase("S (i) OR 4", " 7")]
  [TestCase("S (i) XOR 1", " 2")]
  [TestCase("S (i) EQV 1", "-3")]
  [TestCase("S (i) IMP 1", "-3")]
  [TestCase("S (i) * 2 : S (i) + 5", " 6\n 8")]
  [TestCase("IF i THEN S (i) * 2 ELSE S (i) + 1", " 6")]
  [TestCase("IF i = 0 THEN S (i) * 2 ELSE S (i) + 1", " 4")]
  [TestCase("IF i THEN S (i) ELSE S (i) + 1", " 3")]
  [TestCase("T (i), 2", " 3  2")]
  [TestCase("T (i, 2)", " 3  2")]
  [TestCase("T (i) + 1, 2", " 4  2")]
  [TestCase("T (i), (2) * 3", " 3  6")]
  [TestCase("X (\"a\")", "a")]
  [TestCase("X (\"a\") + \"b\"", "ab")]
  [TestCase("X (\"a\") & \"b\"", "ab")]
  public void AStatementCall_ReadsItsFirstArgumentAsPbcDoes(string statement, string expected) {
    Assert.That(Run(statement, "pb35"), Is.EqualTo(expected));
    Assert.That(Run(statement, "pb36"), Is.EqualTo(expected));
  }

  [TestCase("S (i) << 2", " 12")]
  [TestCase("S (i) ANDALSO 1", "-1")]
  [TestCase("S (i) IN 1 TO 5", "-1")]
  public void AnOperatorOfPb36_GoesOnWithTheArgument_AndIsRefusedInPb35(string statement, string expected) {
    Assert.That(Run(statement, "pb36"), Is.EqualTo(expected));
    Assert.That(Import(statement, "pb35").Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.One.Contains("PLY1200").And.One.Contains("pb36"));
  }

  /// <summary>An operator without its right operand, a second expression, and the assignment <c>=</c> makes of it.</summary>
  [TestCase("S (i) *", "PLY1200")]
  [TestCase("S (i) 4", "PLY1200")]
  [TestCase("S (i) = 3", "PLY120")]
  public void WhatIsNoArgument_IsRefusedByItsLine(string statement, string code) {
    foreach (var dialect in new[] { "pb35", "pb36" })
      Assert.That(Import(statement, dialect).Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains(code).And.Some.Contains("T.BAS(5"), dialect);
  }

  /// <summary>An element, a field of one and a compound assignment start with a name and parentheses too, and stay targets.</summary>
  [TestCase("DIM a(5) AS LONG : a(i) = 3 : a(i) = a(i) * 2 : S a(i)", "pb35", " 6")]
  [TestCase("DIM a(5) AS LONG : a(i) += 4 : S a(i)", "pb36", " 4")]
  public void AnAssignment_StaysOne(string statement, string dialect, string expected)
    => Assert.That(Run(statement, dialect), Is.EqualTo(expected));

}
