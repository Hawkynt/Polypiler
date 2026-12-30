using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.BigInt;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-bigint.feature</c> (#3239): every operation on integers of
/// any size, the places nothing was stored into and <c>BigInt</c> of JavaScript, built with every warning an
/// error - on Linux with the sanitizer of undefined behaviour as well - and compared with the interpreter,
/// with zero and with what node gives. The program prints an integer from its digits in base 16, so that no
/// operator of the type stands between a result and the comparison.
/// </summary>
[Binding, Scope(Feature = "C++ backend: integers of any size")]
public sealed partial class CppBigIntSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-bigint-").FullName;
  private IrModule? _module;
  private IrModule? _legalized;
  private CppProfile _profile = CppProfile.Default;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the module of every operation on integers of any size$")]
  public void TheOperations() => this._module = BigIntCases.Module();

  [Given("^the module of the places of integers of any size$")]
  public void ThePlaces() {
    var big = IrType.BigInt;
    var (a, n, local, items) = (new IrLocal("a", big), new IrLocal("n", IrType.I32), new IrLocal("v", big), new IrLocal("items", IrType.Array(big)));
    var (empty, filled) = (new IrGlobal("total", big, null), new IrGlobal("start", big, new IrBigConst(BigInteger.One << 70)));
    static IrLocalRef R(IrLocal local) => new(local);
    static IrBlock Block(params IrStmt[] statements) => new(statements);
    static IrBinary Sum(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
    this._module = new("Places", [
      new("Local", true, big, [a], [local], Block(new IrDeclare(local, null), new IrReturn(Sum(R(a), R(local))))),
      new("Global", true, big, [a], [], Block(new IrReturn(Sum(R(a), new IrGlobalRef(empty))))),
      new("Filled", true, big, [a], [], Block(new IrReturn(Sum(R(a), new IrGlobalRef(filled))))),
      new("Element", true, big, [n], [items], Block(
        new IrDeclare(items, new IrNewArray(IrType.Array(big), new IrConst(IrType.I32, 2))),
        new IrStore(R(items), new IrConst(IrType.I32, 1), new IrBigConst(BigInteger.One << 70)),
        new IrReturn(new IrArrayLoad(R(items), R(n)))))
    ]) { Globals = [empty, filled] };
  }

  /// <summary>The types a word is cut to before it becomes an integer of any size, by the name of the function that shifts it.</summary>
  private static readonly IReadOnlyDictionary<string, IrType> _words = new Dictionary<string, IrType> {
    ["ShiftI8"] = IrType.I8, ["ShiftU8"] = IrType.U8, ["ShiftI32"] = IrType.I32, ["ShiftU32"] = IrType.U32, ["ShiftI64"] = IrType.I64, ["ShiftU64"] = IrType.U64
  };

  [Given("^the module of words shifted as integers of any size$")]
  public void TheWords() {
    var (w, n, a) = (new IrLocal("w", IrType.U64), new IrLocal("n", IrType.I32), new IrLocal("a", IrType.BigInt));
    IrFunction Shift(string name, IrType type, IrType result, IrExpr count)
      => new(name, true, result, [w, n], [], new([new IrReturn(new IrConvert(result, new IrBinary(IrBinaryOp.ShiftRight, new IrConvert(IrType.BigInt, type == IrType.U64 ? new IrLocalRef(w) : new IrConvert(type, new IrLocalRef(w))), count)))]));
    var masked = new IrBinary(IrBinaryOp.And, new IrLocalRef(n), new IrConst(IrType.I32, 63));
    this._module = new("Shifts", [
      .. _words.Select(word => Shift(word.Key, word.Value, IrType.U64, new IrLocalRef(n))),
      .. _words.Select(word => Shift(word.Key + "Masked", word.Value, IrType.I32, masked)),
      // The driver prints with the type, which nothing else of this module needs.
      new("Whole", true, IrType.BigInt, [a], [], new([new IrReturn(new IrLocalRef(a))]))
    ]);
  }

  [Then("^the C\\+\\+ reads no word from an integer of any size$")]
  public void ReadsNoWord()
    => Assert.That(CppEmitter.Emit(this._legalized!, this._profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Not.Contain("low()").And.Contain("ply_shifted_word(w, n)"));

  [Then("^every word shifted by -65 to 65 is that of the interpreter$")]
  public void ShiftsWords() {
    ulong[] words = [0, 1, 0x7f, 0x80, 0xff, 0x7fffffff, 0x80000000, 0xffffffff, 0x0123456789abcdef, long.MaxValue, 1UL << 63, ulong.MaxValue];
    int[] counts = [.. Enumerable.Range(-65, 131), int.MinValue, int.MaxValue];
    this.AssertInterpreted([.. _words.Keys.SelectMany(name => new[] { name, name + "Masked" }).SelectMany(name => words.SelectMany(word => counts.Where(count => count != int.MinValue || name.EndsWith("Masked", StringComparison.Ordinal)).Select(count => new PrototypeCall(name, [word, count]))))]);
  }

  [Then("^\"(.*)\" of (\\d+) by (-?\\d+) gives (\\d+)$")]
  public void Gives(string function, ulong word, int count, int expected)
    => Assert.That(this.Outcomes([new(function, [word, count])]), Is.EqualTo(new[] { Show((BigInteger)expected) }));

  [Given("^the JavaScript functions that compute with BigInt$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("bigints.js", GoBigIntCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [When("^it is translated to C\\+\\+ for \"(.*)\"$")]
  public void Translate(string profile) {
    this._profile = CppProfile.Parse(profile);
    this._legalized = CppEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module, this._profile);
    Assert.That(CppEmitter.Check(this._legalized, this._profile), Is.Empty);
  }

  [Then("^every call gives what the interpreter gives$")]
  public void GivesTheInterpreters()
    => this.AssertInterpreted([.. BigIntCases.Calls().Select(call => new PrototypeCall(call.Function, call.Arguments))]);

  [Then("^the quotients and remainders of long divisions are those of the interpreter$")]
  public void DividesLong() {
    // The digits at which the guess of a quotient digit is one or two too large, and the divisor is added back.
    uint[] digits = [0, 1, 0x7fffffff, 0x80000000, 0xffffffff];
    IEnumerable<BigInteger> Numbers(int length) => length == 0 ? [BigInteger.Zero] : Numbers(length - 1).SelectMany(high => digits.Select(digit => (high << 32) | digit));
    var divisors = Numbers(2).Where(number => number > uint.MaxValue).Concat(new[] { "800000000000000000000001", "7fffffff80000000ffffffff", "ffffffff0000000000000001", "0100000000ffffffffffffffff" }
      .Select(text => BigInteger.Parse("0" + text, NumberStyles.HexNumber, CultureInfo.InvariantCulture))).ToList();
    this.AssertInterpreted([.. new[] { "Divide", "Remainder" }.SelectMany(name => Numbers(4).SelectMany(a => divisors.Select(b => new PrototypeCall(name, [a, b]))))]);
  }

  [Then("^the operations on values of 64, 256 and 288 bits are those of the interpreter$")]
  public void ComputesAtTheLimits() {
    var values = new[] { 32, 64, 96, 256, 288, 320 }.SelectMany(bits => new[] { -1, 0, 1 }.Select(offset => (BigInteger.One << bits) + offset)).SelectMany(value => new[] { value, -value }).ToList();
    var binary = BigIntCases.Binary.SelectMany(op => values.SelectMany(a => values.Select(b => new PrototypeCall(op.ToString(), [a, b]))));
    var shifts = new[] { "ShiftLeft", "ShiftRight" }.SelectMany(name => values.SelectMany(a => new[] { 0, 1, 31, 32, 63, 64, 256, 288 }.Select(count => new PrototypeCall(name, [a, count]))));
    this.AssertInterpreted([.. binary, .. shifts]);
  }

  // 3^161 has 256 bits and 3^162 has 257, so that the product with three needs room for 288 and for 320 bits.
  [Then("^the power 162 of three and the operations on 128 bits allocate nothing$")]
  public void AllocatesNothing() => Assert.That(this.Counted("""
      const PlyBigInt a(~std::uint64_t{0});
      const PlyBigInt b = -((a << 64) + a);
      allocations = 0;
      power_of_three(162);
      for (const PlyBigInt& left : {a, b}) {
        for (const PlyBigInt& right : {a, b}) {
          PlyBigInt value = add(left, right);
          value = subtract(value, multiply(left, right));
          value = divide(value, right);
          value = remainder(value, left);
          value = and_(or_(value, left), xor_(value, right));
          value = shift_left(shift_right(value, 65), 65);
          value = negate(complement(value));
        }
      }
      """), Is.Zero);

  [Then("^the power 163 of three allocates$")]
  public void Allocates() => Assert.That(this.Counted("power_of_three(163);"), Is.Positive);

  [Then("^a value whose digits were moved away is zero or a copy$")]
  public void StaysANumber() => Assert.That(this.Counted("""
      for (const int count : {0, 1, 181, 182, 400}) {
        const PlyBigInt value = power_of_three(count);
        PlyBigInt from = value;
        const PlyBigInt to = std::move(from);
        if (to != value || (!from.magnitude.empty() && from != value))
          return 1;
        from = value;
        if (from != value)
          return 1;
      }
      allocations = 0;
      """), Is.Zero);

  /// <summary>How often the statements allocate, in a program that counts the calls of <c>operator new</c>.</summary>
  private int Counted(string statements) {
    var compiler = CppAcceptanceTests.FindCppCompiler();
    if (compiler is null)
      Assert.Ignore("No g++/clang++ compiler on PATH.");

    var files = CppEmitter.Emit(this._legalized!, this._profile);
    foreach (var file in files)
      File.WriteAllText(Path.Combine(this._folder, file.Path), file.Content);

    var header = files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal));
    var calls = CalledPattern().Replace(statements, call => Callee(header.Content, "", call.Groups[1].Value)[2..] + "(");
    var driver = Path.Combine(this._folder, "counted.cpp");
    File.WriteAllText(driver, $$"""
      #include "{{header.Path}}"
      #include <cstdio>
      #include <cstdlib>
      #include <new>
      #include <utility>

      static int allocations = 0;

      void* operator new(std::size_t size) {
        ++allocations;
        if (void* memory = std::malloc(size))
          return memory;
        throw std::bad_alloc();
      }

      void operator delete(void* memory) noexcept { std::free(memory); }

      void operator delete(void* memory, std::size_t) noexcept { std::free(memory); }

      using namespace {{NamespacePattern().Match(header.Content).Groups[1].Value}};

      static int run() {
      {{calls}}
        return 0;
      }

      int main() {
        const int failed = run();
        std::printf("%d", failed != 0 ? -1 : allocations);
      }
      """);
    var program = Path.Combine(this._folder, OperatingSystem.IsWindows() ? "counted.exe" : "counted");
    var built = CppAcceptanceTests.RunProcess(compiler!, this._folder, ["-std=" + this._profile.Name["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", "-O1",
      driver, Path.Combine(this._folder, files.Single(file => file != header).Path), "-o", program]);
    Assert.That(built.ExitCode, Is.Zero, built.Stderr);
    var run = CppAcceptanceTests.RunProcess(program, this._folder);
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
    return int.Parse(run.Stdout, CultureInfo.InvariantCulture);
  }

  [Then("^\"(.*)\" of (\\d+) and (\\d+) throws \"(.*)\"$")]
  public void Throws(string function, int left, int right, string message)
    => Assert.That(this.Outcomes([new(function, [(BigInteger)left, (BigInteger)right])]), Is.EqualTo(new[] { "trap: " + message }));

  [Then("^each place holds zero until something is stored into it$")]
  public void HoldsZero() {
    var large = BigInteger.One << 70;
    (PrototypeCall Call, BigInteger Value)[] rows = [
      (new("Local", [large]), large), (new("Global", [large]), large), (new("Filled", [large]), large * 2), (new("Element", [0]), 0), (new("Element", [1]), large)
    ];
    Assert.That(this.Outcomes([.. rows.Select(row => row.Call)]), Is.EqualTo(rows.Select(row => Show(row.Value))));
  }

  [Then("^every call gives what node gives$")]
  public void GivesNodes() {
    // An array the function was given stands behind the value there; none of these functions writes into it.
    var values = GoBigIntCases.Calls.Select(entry => entry.Value.Split(" | ")[0])
      .Select(value => BigInteger.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? Show(number) : value);
    Assert.That(this.Outcomes([.. GoBigIntCases.Calls.Select(entry => entry.Call)]), Is.EqualTo(values));
  }

  private void AssertInterpreted(IReadOnlyList<PrototypeCall> calls) {
    var mismatches = this.Outcomes(calls).Zip(calls, (outcome, call) => (Call: call, Outcome: outcome, Expected: this.Interpreted(call))).Where(row => row.Outcome != row.Expected)
      .Select(row => $"{row.Call}: {row.Outcome}, the interpreter {row.Expected}").ToList();
    TestContext.Out.WriteLine($"{calls.Count} calls, {mismatches.Count} mismatches");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  private string Interpreted(PrototypeCall call) {
    try {
      return Show(IrInterpreter.Call(this._module!, call.Method, call.Arguments)!);
    } catch (IrException) {
      var outcome = PrototypeFixture.InterpretedOutcome(this._module!, call);
      Assert.That(outcome, Does.StartWith("trap: "));
      return outcome;
    }
  }

  /// <summary>A value as the program prints it.</summary>
  private static string Show(object value) => value switch {
    BigInteger { IsZero: true } => "0",
    BigInteger number => (number.Sign < 0 ? "-" : "") + BigInteger.Abs(number).ToString("x", CultureInfo.InvariantCulture).TrimStart('0'),
    double number => "f " + BitConverter.DoubleToUInt64Bits(number).ToString("x16", CultureInfo.InvariantCulture),
    bool truth => truth ? "true" : "false",
    _ => Show(BigInteger.Parse(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture))
  };

  /// <summary>
  /// What each call gives, or <c>trap: </c> and the text of what it throws. The arguments stand in one table for
  /// each type and the calls of a function are the rows of its own, so that thousands of them build in seconds.
  /// </summary>
  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    var compiler = CppAcceptanceTests.FindCppCompiler();
    if (compiler is null)
      Assert.Ignore("No g++/clang++ compiler on PATH.");

    var files = CppEmitter.Emit(this._legalized!, this._profile);
    foreach (var file in files)
      File.WriteAllText(Path.Combine(this._folder, file.Path), file.Content);

    var header = files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal));
    var space = NamespacePattern().Match(header.Content).Groups[1].Value;
    var tables = new SortedDictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
    string Entry(object argument) {
      var (table, text) = argument switch {
        BigInteger number => ("bigs", $"{{{(number.Sign < 0 ? "true" : "false")}, {{{string.Join(", ", Digits(number))}}}}}"),
        byte[] bytes => ("bytes", $"{{{string.Join(", ", bytes)}}}"),
        double number => ("doubles", double.IsNaN(number) ? "NAN" : double.IsInfinity(number) ? "INFINITY" : number.ToString("E16", CultureInfo.InvariantCulture)),
        ulong number => ("words", number.ToString(CultureInfo.InvariantCulture) + "ULL"),
        int number => ("ints", number == int.MinValue ? "-2147483647 - 1" : number.ToString(CultureInfo.InvariantCulture)),
        _ => throw new ArgumentException($"no table for {argument.GetType()}", nameof(calls))
      };
      if (!tables.TryGetValue(table, out var entries))
        tables[table] = entries = new(StringComparer.Ordinal);

      if (!entries.TryGetValue(text, out var index))
        entries[text] = index = entries.Count;

      return $"{table}[{index}]";
    }

    var body = new StringBuilder();
    for (var start = 0; start < calls.Count;) {
      var name = calls[start].Method;
      var group = calls.Skip(start).TakeWhile(call => call.Method == name).ToList();
      start += group.Count;
      var rows = group.Select(call => call.Arguments.Select(Entry).ToArray()).ToList();
      var arguments = rows[0].Select((entry, index) => $"{entry[..entry.IndexOf('[')]}[row[{index}]]");
      if (rows[0].Length == 0)
        body.Append("  show([] { return ").Append(Callee(header.Content, space, name)).Append("(); });\n");
      else
        body.Append("  {\n    static const int rows[][").Append(rows[0].Length).Append("] = {")
          .AppendJoin(", ", rows.Select(row => "{" + string.Join(", ", row.Select(entry => entry[(entry.IndexOf('[') + 1)..^1])) + "}")).Append("};\n")
          .Append("    for (const auto& row : rows)\n      show([&] { return ").Append(Callee(header.Content, space, name)).Append('(').AppendJoin(", ", arguments).Append("); });\n  }\n");
    }

    var types = new Dictionary<string, string> { ["bigs"] = $"{space}::PlyBigInt", ["bytes"] = "std::vector<std::uint8_t>", ["doubles"] = "double", ["words"] = "std::uint64_t", ["ints"] = "std::int32_t" };
    var driver = Path.Combine(this._folder, "driver.cpp");
    File.WriteAllText(driver, $$"""
      #include "{{header.Path}}"
      #include <cmath>
      #include <cstdio>
      #include <cstring>
      #include <exception>
      #include <string>
      #include <type_traits>
      #include <vector>

      [[maybe_unused]] static std::string shown(const {{space}}::PlyBigInt& value) {
        std::string digits = value.negative ? "-" : value.magnitude.empty() ? "0" : "";
        for (std::size_t i = value.magnitude.size(); i-- > 0;) {
          char part[9];
          std::snprintf(part, sizeof part, i + 1 == value.magnitude.size() ? "%x" : "%08x", static_cast<unsigned>(value.magnitude[i]));
          digits += part;
        }
        return digits;
      }

      [[maybe_unused]] static std::string shown(const std::string& value) { return value; }

      [[maybe_unused]] static std::string shown(bool value) { return value ? "true" : "false"; }

      [[maybe_unused]] static std::string shown(double value) {
        unsigned long long bits = 0;
        std::memcpy(&bits, &value, sizeof bits);
        char part[24];
        std::snprintf(part, sizeof part, "f %016llx", bits);
        return part;
      }

      [[maybe_unused]] static std::string shown(const std::vector<std::uint8_t>& value) {
        std::string list;
        for (const auto item : value)
          list += (list.empty() ? "" : ",") + std::to_string(item);
        return "[" + list + "]";
      }

      template <typename T, typename = std::enable_if_t<std::is_integral_v<T>>>
      static std::string shown(T value) {
        char part[24];
        if constexpr (std::is_signed_v<T>)
          std::snprintf(part, sizeof part, "%s%llx", value < 0 ? "-" : "", value < 0 ? 0ULL - static_cast<unsigned long long>(value) : static_cast<unsigned long long>(value));
        else
          std::snprintf(part, sizeof part, "%llx", static_cast<unsigned long long>(value));
        return part;
      }

      template <typename F>
      static void show(F call) {
        try {
          std::puts(shown(call()).c_str());
        } catch (const std::exception& error) {
          std::puts((std::string("trap: ") + error.what()).c_str());
        }
      }

      {{string.Join("\n", tables.Select(table => $"static const std::vector<{types[table.Key]}> {table.Key} = {{{string.Join(", ", table.Value.OrderBy(entry => entry.Value).Select(entry => entry.Key))}}};"))}}

      int main() {
      {{body}}}
      """);
    var program = Path.Combine(this._folder, OperatingSystem.IsWindows() ? "bigints.exe" : "bigints");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=undefined,float-cast-overflow", "-fno-sanitize-recover=all"] : [];
    string[] flags = ["-std=" + this._profile.Name["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", .. sanitizers];
    // The driver is tables and calls, which the compiler takes long to optimize for nothing.
    (string Level, string File, string Object)[] units = [
      ("-O1", Path.Combine(this._folder, files.Single(file => file != header).Path), Path.Combine(this._folder, "translation.o")),
      ("-O0", driver, Path.Combine(this._folder, "driver.o"))
    ];
    var compiled = units.AsParallel().WithDegreeOfParallelism(units.Length)
      .Select(unit => CppAcceptanceTests.RunProcess(compiler!, this._folder, [.. flags, unit.Level, "-c", unit.File, "-o", unit.Object])).ToList();
    Assert.That(compiled.Select(unit => unit.ExitCode), Is.All.Zero, string.Join("\n", compiled.Select(unit => unit.Stderr)));
    var linked = CppAcceptanceTests.RunProcess(compiler!, this._folder, [.. sanitizers, "-o", program, .. units.Select(unit => unit.Object)]);
    Assert.That(linked.ExitCode, Is.Zero, linked.Stderr);
    var run = CppAcceptanceTests.RunProcess(program, this._folder);
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
    var lines = run.Stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    Assert.That(lines, Has.Length.EqualTo(calls.Count));
    return lines;
  }

  private static IEnumerable<string> Digits(BigInteger number) {
    for (var rest = BigInteger.Abs(number); !rest.IsZero; rest >>= 32)
      yield return ((uint)(rest & uint.MaxValue)).ToString(CultureInfo.InvariantCulture) + "U";
  }

  /// <summary>The function as the header declares it: in snake case, with an underscore behind a word C++ reserves.</summary>
  private static string Callee(string header, string space, string name) {
    var snake = WordPattern().Replace(name, "_$0").ToLowerInvariant().TrimStart('_');
    var declared = Regex.Match(header, $" ({snake}_?)\\(");
    Assert.That(declared.Success, Is.True, $"{name} is not declared:\n{header}");
    return $"{space}::{declared.Groups[1].Value}";
  }

  [GeneratedRegex("^namespace ([\\w:]+) \\{", RegexOptions.Multiline)]
  private static partial Regex NamespacePattern();

  /// <summary>A call of a function of the module in the statements of <see cref="Counted"/>.</summary>
  [GeneratedRegex("\\b(power_of_three|add|subtract|multiply|divide|remainder|and|or|xor|shift_left|shift_right|negate|complement)_?\\(")]
  private static partial Regex CalledPattern();

  [GeneratedRegex("(?<=[a-z0-9])[A-Z]|[A-Z](?=[a-z])")]
  private static partial Regex WordPattern();

}
