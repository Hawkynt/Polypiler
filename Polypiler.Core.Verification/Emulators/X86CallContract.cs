using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>How the x86 oracle runs the code under test (#941).</summary>
public enum HarnessShape {

  /// <summary>The registers, flags and memory are set directly and the bytes run inline; they end by falling through.</summary>
  Snippet,

  /// <summary>The routine is called under a calling convention with the vector's arguments; it ends by returning.</summary>
  Call

}

/// <summary>
/// One of the three i386 calling conventions the x86 oracle calls a routine or a stub under, with
/// integer arguments of at most 32 bits, one stack slot each. <c>cdecl</c> pushes every argument from
/// right to left and the caller removes them; <c>stdcall</c> pushes the same way and the callee removes
/// them; <c>fastcall</c> passes the first two in ECX and EDX, pushes the rest from right to left and
/// the callee removes those. The result is in EAX. Sourcing: rung 3 — the conventions as Microsoft's
/// documentation of <c>__cdecl</c>, <c>__stdcall</c> and <c>__fastcall</c> describes them; the
/// descriptors of #134 replace this table once they exist.
/// </summary>
/// <param name="Convention">The convention: <c>cdecl</c>, <c>stdcall</c> or <c>fastcall</c>.</param>
/// <param name="Arguments">The number of arguments.</param>
/// <param name="Returns">Whether the routine returns a value in EAX.</param>
public sealed record X86CallContract(string Convention, int Arguments, bool Returns) {

  private static readonly ImmutableArray<string> _conventions = ["cdecl", "stdcall", "fastcall"];
  private static readonly ImmutableArray<string> _types = ["u8", "u16", "u32", "i8", "i16", "i32"];
  private static readonly Regex _text = new(@"^(?<convention>[a-z]+) \((?<arguments>[^)]*)\) -> (?<result>[a-z0-9]+)$", RegexOptions.CultureInvariant);

  /// <summary>Whether a name is one of the three conventions.</summary>
  /// <param name="convention">The name.</param>
  public static bool IsConvention(string? convention) => convention is not null && _conventions.Contains(convention);

  /// <summary>Reads a contract such as <c>stdcall (u32, u32) -&gt; u32</c>.</summary>
  /// <param name="text">The contract.</param>
  /// <returns>The contract, or <see langword="null"/> when the text names another convention, a type wider than 32 bits or is not of that form.</returns>
  public static X86CallContract? Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var match = _text.Match(text);
    if (!match.Success || !IsConvention(match.Groups["convention"].Value))
      return null;

    var arguments = match.Groups["arguments"].Value;
    var types = arguments.Length == 0 ? [] : arguments.Split(", ");
    if (types.Any(type => !_types.Contains(type)))
      return null;

    var result = match.Groups["result"].Value;
    if (result != "void" && !_types.Contains(result))
      return null;

    return new(match.Groups["convention"].Value, types.Length, result != "void");
  }

  /// <summary>How many arguments travel in registers.</summary>
  public int RegisterArguments => this.Convention == "fastcall" ? Math.Min(2, this.Arguments) : 0;

  /// <summary>How many bytes of arguments the caller removes after the call: all of them under <c>cdecl</c>, none otherwise.</summary>
  public int CallerCleanup => this.Convention == "cdecl" ? 4 * this.Arguments : 0;

  /// <summary>The register an argument travels in, or <see langword="null"/> when it is pushed.</summary>
  /// <param name="argument">The argument's position.</param>
  public string? RegisterOf(int argument) => argument < this.RegisterArguments ? (argument == 0 ? "ecx" : "edx") : null;

  /// <summary>The argument a register carries, or <see langword="null"/> when it carries none.</summary>
  /// <param name="register">The register.</param>
  public int? ArgumentRegister(string register) => register switch {
    "ecx" when this.RegisterArguments > 0 => 0,
    "edx" when this.RegisterArguments > 1 => 1,
    _ => null
  };

}

/// <summary>An external routine the code under test calls: the harness logs the call and returns the scripted result.</summary>
/// <param name="Symbol">The routine's label.</param>
/// <param name="Contract">The convention it is called under.</param>
/// <param name="Result">The value it returns in EAX.</param>
public sealed record X86Stub(string Symbol, X86CallContract Contract, ulong Result);
