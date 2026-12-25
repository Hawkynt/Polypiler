using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-tables.feature</c> (#2969): the table of the emitted class read by a Java program.</summary>
[Binding, Scope(Feature = "Constant tables on the JVM")]
public sealed class JvmTableSteps {

  private IrModule? _module;
  private int _count;
  private string _written = "";
  private string _read = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  [Given(@"^a module with a constant table of (\d+) elements of type (u8|i32|u64), element i being i \* 2654435761 in that width$")]
  public void Table(int count, string type) {
    var element = type switch { "u8" => IrType.U8, "i32" => IrType.I32, _ => IrType.U64 };
    var values = Enumerable.Range(0, count).Select(index => IrOperators.Wrap(element, index * 2654435761L)).ToArray();
    var table = new IrModuleConst("Table", IrType.Array(element), values);
    this._count = count;
    this._written = string.Join('\n', values.Select(value => type == "u8" ? (sbyte)value : value));
    var at = new IrLocal("at", IrType.I32);
    this._module = new("Tables", [new IrFunction("Element", true, element, [at], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrConstRef(table), new IrLocalRef(at)))]))], [table]);
  }

  /// <summary>Row i of a list variable holds i and -i.</summary>
  private static IrGlobal Pairs(string name, int count) {
    var row = IrType.Array(IrType.I32);
    return new(name, IrType.List(row), new IrCollection(IrCollectionOp.ListOf, IrType.List(row),
      [.. Enumerable.Range(0, count).Select(index => new IrIntrinsic(IrIntrinsicOp.ArrayOf, row, [new IrConst(IrType.I32, index), new IrConst(IrType.I32, -index)]))]));
  }

  /// <summary>The element of the array; behind its end the numbers of the first list, then those of the second.</summary>
  [Given(@"^a module with an array variable of (\d+) i32 constants and two list variables of (\d+) pairs each$")]
  public void Variables(int count, int pairs) {
    var values = Enumerable.Range(0, count).Select(index => IrOperators.Wrap(IrType.I32, index * 2654435761L)).ToArray();
    var array = new IrGlobal("Values", IrType.Array(IrType.I32), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [.. values.Select(value => new IrConst(IrType.I32, value))]));
    IrGlobal[] lists = [Pairs("First", pairs), Pairs("Second", pairs)];
    var at = new IrLocal("at", IrType.I32);
    IrExpr Number(int value) => new IrConst(IrType.I32, value);
    IrExpr Of(IrBinaryOp op, IrExpr left, int right) => new IrBinary(op, left, Number(right));
    IrStmt Read(IrGlobal list, int start) {
      var place = Of(IrBinaryOp.Subtract, new IrLocalRef(at), start);
      var row = new IrCollection(IrCollectionOp.ListGet, IrType.Array(IrType.I32), [new IrGlobalRef(list), Of(IrBinaryOp.Divide, place, 2)]);
      return new IrReturn(new IrArrayLoad(row, Of(IrBinaryOp.Remainder, place, 2)));
    }

    IrStmt Below(int limit, IrStmt then) => new IrIf(Of(IrBinaryOp.Less, new IrLocalRef(at), limit), new IrBlock([then]), null);
    this._count = count + (4 * pairs);
    var rows = Enumerable.Range(0, pairs).SelectMany(index => new long[] { index, -index }).ToArray();
    this._written = string.Join('\n', values.Concat(rows).Concat(rows));
    this._module = new("Tables", [new IrFunction("Element", true, IrType.I32, [at], [], new IrBlock([
      Below(count, new IrReturn(new IrArrayLoad(new IrGlobalRef(array), new IrLocalRef(at)))),
      Below(count + (2 * pairs), Read(lists[0], count)),
      Read(lists[1], count + (2 * pairs))
    ]))]) { Globals = [array, .. lists] };
  }

  [Given(@"^a module with a list variable of (\d+) pairs$")]
  public void LongList(int pairs) => this._module = new("Tables", []) { Globals = [Pairs("Long", pairs)] };

  [Given(@"^a module with a function of (\d+) bytes of code$")]
  public void LongFunction(int bytes) {
    // x = x * 3 is four bytes: iload_0, iconst_3, imul, istore_0.
    var x = new IrLocal("x", IrType.I32);
    IrStmt step = new IrAssign(x, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(x), new IrConst(IrType.I32, 3)));
    this._module = new("Tables", [new IrFunction("Long", true, IrType.I32, [x], [], new IrBlock([.. Enumerable.Repeat(step, bytes / 4), new IrReturn(new IrLocalRef(x))]))]);
  }

  [When("^it is translated to JVM bytecode$")]
  public void Translated() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java$")]
  public void Run() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-tables-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ StringBuilder text = new StringBuilder(); for (int at = 0; at < {this._count}; ++at) text.append(Tables.Element(at)).append('\\n'); System.out.print(text); }} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._read = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Replace("\r\n", "\n").Trim();
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java read every element as written$")]
  public void ReadAsWritten() {
    Assert.That(this._read.Split('\n'), Has.Length.EqualTo(this._count));
    Assert.That(this._read, Is.EqualTo(this._written));
  }

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string what) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That(this._diagnostics[0].Code, Is.EqualTo(code));
    Assert.That(this._diagnostics[0].Message, Does.EndWith(what));
  }

}
