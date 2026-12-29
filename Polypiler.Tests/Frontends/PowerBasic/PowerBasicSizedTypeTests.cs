using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's sized type names (#4262), as PB-Compiler's docs/PB36-LANGUAGE.md ("Sized type names") specifies them:
/// <c>UINT8</c> to <c>INT64</c> name the classic scalars, the removed spellings are refused with their
/// replacement. Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicSizedTypeTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source) {
    var result = Import(source, "pb36");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  [TestCase("DIM b AS uint8, i AS int16, w AS UINT16, l AS INT32, d AS uint32, q AS INT64\nb = 200 : i = -1000 : w = 65535 : l = -70000 : d = 4000000000 : q = -5\nPRINT b; i; w; l; d; q\nb = b + 100 : PRINT b\nTYPE R\n  a AS UINT8\n  c AS INT32\nEND TYPE\nDIM r AS R\nr.c = 7 : PRINT LEN(r); r.c\nint16 = 3 : PRINT int16\nFUNCTION F(BYVAL x AS UINT16) AS INT32\n  F = x * 2\nEND FUNCTION\nPRINT F(40000)\n", " 200 -1000  65535 -70000  4000000000 -5\n 44\n 5  7\n 3\n 80000")]
  [TestCase("TYPE SHORT\n  v AS INTEGER\nEND TYPE\nDIM s AS SHORT\ns.v = 4 : PRINT s.v\n", " 4")]
  [TestCase("DIM b AS uint8, i AS int16, d AS uint32\nb = 200\ni = -1000\nd = 4000000000\nPRINT b; i; d\n", " 200 -1000  4000000000")]
  public void ASizedName_NamesItsClassicType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("SBYTE", "INT8")]
  [TestCase("SHORT", "INT16 (or INTEGER)")]
  [TestCase("DQUAD", "INT128")]
  [TestCase("QQUAD", "INT256")]
  [TestCase("OQUAD", "INT512")]
  [TestCase("DQWORD", "UINT128")]
  [TestCase("QQWORD", "UINT256")]
  [TestCase("OWORD", "UINT512")]
  public void ARemovedName_NamesItsReplacement(string name, string replacement) {
    var result = Import($"DIM s AS {name}\n", "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains($"{name} was removed in pb36: write {replacement}")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("DIM b AS UINT8\n", "pb36")]
  [TestCase("DIM s AS SHORT\n", "the type 'SHORT' is not declared")]
  public void UnderPb35_ASizedOrRemovedName_IsRefused(string program, string message) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }
}
