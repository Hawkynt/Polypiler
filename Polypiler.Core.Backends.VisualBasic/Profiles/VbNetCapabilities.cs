using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.VisualBasic;

/// <summary>
/// A construct of Visual Basic .NET, the first language version and the first framework that have it,
/// and what a profile without it writes instead.
/// </summary>
/// <param name="Name">The construct, as the emitter asks for it.</param>
/// <param name="Language">The first language version that has it, or <see langword="null"/> where every version has it.</param>
/// <param name="Framework">The first framework that has it, or <see langword="null"/> where every framework has it.</param>
/// <param name="Replacement">What a profile without it writes instead, or <see langword="null"/> where the construct is refused.</param>
public sealed record VbNetCapability(string Name, Version? Language, VisualBasicFramework? Framework, string? Replacement = null);

/// <summary>
/// What each language version and target framework of Visual Basic .NET has, from the language's
/// "What's new for Visual Basic" history and the framework API reference: the emitter asks the table
/// for every construct whose form depends on the profile. The table is one value, so a test can hand
/// the emitter another one.
/// </summary>
public sealed class VbNetCapabilities {

  private readonly Dictionary<string, VbNetCapability> _byName;

  /// <summary>Creates a table.</summary>
  /// <param name="entries">The entries, each name once.</param>
  /// <exception cref="ArgumentException">A name is listed twice.</exception>
  public VbNetCapabilities(IEnumerable<VbNetCapability> entries) {
    ArgumentNullException.ThrowIfNull(entries);
    this.Entries = [.. entries];
    this._byName = new(StringComparer.Ordinal);
    foreach (var entry in this.Entries)
      if (!this._byName.TryAdd(entry.Name, entry))
        throw new ArgumentException($"The capability '{entry.Name}' is listed twice.", nameof(entries));
  }

  /// <summary>
  /// A statement continued on the next line after a comma or an operator without <c> _</c>: Visual
  /// Basic 10. Below, the long initializer of a table ends each of its lines with <c> _</c>.
  /// </summary>
  public const string ImplicitLineContinuation = "ImplicitLineContinuation";

  /// <summary>
  /// <c>BitConverter.SingleToInt32Bits</c> and <c>Int32BitsToSingle</c>: .NET Standard 2.1. Below,
  /// the bits go through <c>BitConverter.GetBytes</c>.
  /// </summary>
  public const string SingleBits = "SingleBits";

  /// <summary>
  /// <c>Math.Min</c> and <c>Math.Max</c> that order -0 before +0, as IEEE 754-2019 and the IR do:
  /// .NET Core 3.0. Below, the helpers <c>PlyMin</c> and <c>PlyMax</c>.
  /// </summary>
  public const string SignedZeroMinMax = "SignedZeroMinMax";

  /// <summary>
  /// <c>Double.ToString</c> giving the shortest text that reads back as the same number: .NET Core
  /// 3.0. Below, the text of a floating-point number is refused.
  /// </summary>
  public const string ShortestFloatText = "ShortestFloatText";

  /// <summary>
  /// <c>Double.Parse</c> giving the nearest number for a text of any length: .NET Core 3.0. Below,
  /// <c>parseInt</c> is refused.
  /// </summary>
  public const string ExactFloatParse = "ExactFloatParse";

  /// <summary>
  /// <c>String.Trim</c>, <c>TrimStart</c> and <c>TrimEnd</c> without arguments removing what
  /// <c>Char.IsWhiteSpace</c> accepts: .NET Framework 4. Below, a trim of .NET's white space is refused,
  /// as those frameworks kept a list of their own.
  /// </summary>
  public const string WhiteSpaceTrim = "WhiteSpaceTrim";

  /// <summary>
  /// The members of <c>ArraySegment(Of T)</c> (<c>Slice</c>, <c>CopyTo</c>, <c>ToArray</c>),
  /// <c>MemoryExtensions</c> and <c>BinaryPrimitives</c> (#3267, #3358): .NET Standard 2.1. A span stands in an
  /// expression only, as Visual Basic refuses a variable of the type. Below, the helpers <c>PlySlice</c>,
  /// <c>PlyView…</c>, <c>PlyLoadView</c> and <c>PlyStoreView</c>.
  /// </summary>
  public const string SpanExpressions = "SpanExpressions";

  /// <summary><c>System.Numerics.BitOperations</c> (#3358): .NET Core 3.0. Below, the helpers of the library.</summary>
  public const string BitOperations = "BitOperations";

  /// <summary><c>Byte.RotateLeft</c> and its kin of 8 and 16 bits (#3358): .NET 7. Below, the helpers of the library.</summary>
  public const string NarrowRotation = "NarrowRotation";

  /// <summary>
  /// <c>System.Numerics.BigInteger</c>, the arbitrary-precision integer (#3280): .NET Framework 4. Below,
  /// the type is refused by name.
  /// </summary>
  public const string BigInteger = "BigInteger";

  /// <summary>
  /// A closed tagged union as an <c>Object</c> whose member <c>TypeOf … Is</c> tells and
  /// <c>DirectCast</c> reads under <c>Option Strict On</c> (#1604): every language version and
  /// framework. A table without it refuses a union by name.
  /// </summary>
  public const string UnionObject = "UnionObject";

  /// <summary>
  /// <c>Property P As T</c>, whose field the compiler declares (#3202): Visual Basic 10. Below, a
  /// property with <c>Get</c> and <c>Set</c> over a private field <c>_P</c>.
  /// </summary>
  public const string AutoProperty = "AutoProperty";

  /// <summary><c>ReadOnly Property P As T</c> set by a constructor alone (#3202): Visual Basic 14. Below, a property over a <c>ReadOnly</c> field.</summary>
  public const string ReadOnlyAutoProperty = "ReadOnlyAutoProperty";

  /// <summary>
  /// A lambda of statements, <c>Function() … End Function</c> and <c>Sub() … End Sub</c> (#3293): Visual
  /// Basic 10. Below, a lambda is <c>Function(x) value</c> alone and any other is refused.
  /// </summary>
  public const string StatementLambda = "StatementLambda";

  /// <summary>The variable of a <c>For Each</c> being one of its own every pass, which a lambda captures (#3293): Visual Basic 11. Below, a copy in the body.</summary>
  public const string ForEachVariable = "ForEachVariable";

  /// <summary><c>System.Func</c>, and <c>System.Action</c> of none and of up to four parameters (#3293): .NET Framework 3.5. Below, <c>Action(Of T)</c> alone.</summary>
  public const string DelegateOfFour = "DelegateOfFour";

  /// <summary><c>System.Func</c> and <c>System.Action</c> of up to sixteen parameters (#3293): .NET Framework 4. Below, such a function type is refused.</summary>
  public const string DelegateOfSixteen = "DelegateOfSixteen";

  /// <summary><c>HashSet(Of T)</c> (#3343): .NET Framework 3.5. Below, a set is refused.</summary>
  public const string HashSet = "HashSet";

  /// <summary>
  /// The <c>Dictionary</c> and <c>HashSet</c> of .NET Core 3.0 (#3343): <c>TryAdd</c>, enumerators that
  /// allow a removal and a replaced value, and a hash under which every NaN is one key and -0 is +0:
  /// .NET Standard 2.1. Below, <c>PlyTryAdd</c>; a loop that may change what it walks and a
  /// floating-point key are refused.
  /// </summary>
  public const string CoreDictionary = "CoreDictionary";

  /// <summary>The table of the language versions and frameworks as their references state them.</summary>
  public static VbNetCapabilities Standard { get; } = new([
    new(ImplicitLineContinuation, new Version(10, 0), null, "an explicit ' _' continuation"),
    new(SingleBits, null, VisualBasicFramework.NetStandard21, "BitConverter.GetBytes"),
    new(SignedZeroMinMax, null, VisualBasicFramework.NetCoreApp31, "PlyMin, PlyMax"),
    new(ShortestFloatText, null, VisualBasicFramework.NetCoreApp31),
    new(ExactFloatParse, null, VisualBasicFramework.NetCoreApp31),
    new(WhiteSpaceTrim, null, VisualBasicFramework.Net46),
    new(SpanExpressions, null, VisualBasicFramework.NetStandard21, "PlySlice, PlyView…, PlyLoadView, PlyStoreView"),
    new(BitOperations, null, VisualBasicFramework.NetCoreApp31, "the helpers of the library"),
    new(NarrowRotation, null, VisualBasicFramework.Net80, "the helpers of the library"),
    new(BigInteger, null, VisualBasicFramework.Net46),
    new(UnionObject, null, null),
    new(AutoProperty, new Version(10, 0), null, "Get and Set over a private field"),
    new(ReadOnlyAutoProperty, new Version(14, 0), null, "Get over a private ReadOnly field"),
    new(StatementLambda, new Version(10, 0), null),
    new(ForEachVariable, new Version(11, 0), null, "a copy per pass"),
    new(DelegateOfFour, null, VisualBasicFramework.Net35),
    new(DelegateOfSixteen, null, VisualBasicFramework.Net46),
    new(HashSet, null, VisualBasicFramework.Net35),
    new(CoreDictionary, null, VisualBasicFramework.NetStandard21, "PlyTryAdd")
  ]);

  /// <summary>The entries, in the order given.</summary>
  public IReadOnlyList<VbNetCapability> Entries { get; }

  /// <summary>The entry of a name.</summary>
  /// <exception cref="ArgumentException">The table has no such entry.</exception>
  public VbNetCapability this[string name]
    => this._byName.TryGetValue(name, out var entry) ? entry : throw new ArgumentException($"The capability '{name}' is not in the table.", nameof(name));

  /// <summary>Whether a profile has a construct: its language version and its framework are both at least the entry's.</summary>
  /// <param name="name">The construct.</param>
  /// <param name="profile">A Visual Basic .NET profile.</param>
  /// <returns>Whether the profile has it.</returns>
  /// <exception cref="ArgumentException">The table has no such entry, or the profile is a classic one.</exception>
  public bool Has(string name, VisualBasicProfile profile) {
    ArgumentNullException.ThrowIfNull(profile);
    if (!profile.IsNet)
      throw new ArgumentException($"The profile '{profile.Name}' is no Visual Basic .NET profile.", nameof(profile));

    var entry = this[name];
    return (entry.Language is null || profile.Version >= entry.Language) && (entry.Framework is null || profile.Framework!.Rank >= entry.Framework.Rank);
  }

  /// <summary>The names of the constructs a profile lacks, in table order.</summary>
  /// <param name="profile">A Visual Basic .NET profile.</param>
  /// <returns>The names.</returns>
  public IEnumerable<string> Missing(VisualBasicProfile profile) => this.Entries.Where(entry => !this.Has(entry.Name, profile)).Select(entry => entry.Name);

}
