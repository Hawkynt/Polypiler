using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A local function inside a lambda whose result type is inferred, calling a helper of the module (#3800): the
/// function is lowered while the type is found out and stays in the module, so the helper it calls stays too. What a
/// snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same code.
/// </summary>
[TestFixture]
public sealed class KotlinProbedLocalFunctionsTests {

  private static string Run(string source, string path) {
    var result = KotlinFrontend.Import("Snippet.kt", "import java.io.File\n" + source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return (string)IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("f", [path])!;
  }

  private const string ProbedLet = "fun f(p: String): String = File(p, \"b.txt\").let {\n  fun t() = it.name + it.name\n  t()\n}";
  private const string ProbedRun = "fun f(p: String): String = File(p, \"c.md\").run {\n  fun t() = name + extension\n  t()\n}";
  private const string ProbedJoin = "fun f(p: String): String = listOf(1, 2).let {\n  fun t() = it.joinToString(\"-\") + p.isEmpty()\n  t()\n}";

  [TestCase(ProbedLet, "/fixed/o", "b.txtb.txt", TestName = "ProbedLet")]
  [TestCase(ProbedRun, "/fixed/o", "c.mdmd", TestName = "ProbedRun")]
  [TestCase(ProbedJoin, "/fixed/o", "1-2false", TestName = "ProbedJoin")]
  public void ALocalFunctionOfAnInferredLambda_KeepsTheHelpersItCalls(string source, string path, string expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));
}
