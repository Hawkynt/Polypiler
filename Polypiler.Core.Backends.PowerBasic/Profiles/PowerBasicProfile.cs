using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.PowerBasic;

/// <summary>
/// A PowerBASIC dialect the backend writes, as PB-Compiler's <c>--dialect</c> names it: <c>pb35</c>,
/// PowerBASIC 3.5 for DOS, and <c>pb36</c>, PB-Compiler's experimental successor, which accepts every
/// pb35 program and gets the same text, except that it refuses the 64-bit integers (<see cref="CarriesQuad"/>).
/// </summary>
public sealed record PowerBasicProfile {

  /// <summary>The prefix of every profile name.</summary>
  public const string Prefix = "powerbasic/";

  private PowerBasicProfile(string dialect, string title, bool isExperimental, bool carriesQuad) {
    this.Dialect = dialect;
    this.Title = title;
    this.IsExperimental = isExperimental;
    this.CarriesQuad = carriesQuad;
  }

  /// <summary>The dialect, as <c>pbc --dialect</c> takes it.</summary>
  public string Dialect { get; }

  /// <summary>The dialect's product name.</summary>
  public string Title { get; }

  /// <summary>Whether the dialect is an experimental one, which no genuine compiler checks.</summary>
  public bool IsExperimental { get; }

  /// <summary>
  /// Whether the 64-bit integers have a type: a <c>QUAD</c> in signatures, arrays and shared variables,
  /// an <c>EXT</c> in the locals of a procedure, split into 32-bit halves and joined through an
  /// <c>EXT</c>. PB-Compiler's pb36 converts a <c>QUAD</c> to an <c>EXT</c> at 53 bits and, as its pb35
  /// does, cannot build a <c>QUAD</c> that meets from two paths (Hawkynt/PB-Compiler#923).
  /// </summary>
  public bool CarriesQuad { get; }

  /// <summary>The profile's name: <c>powerbasic/</c> and the dialect.</summary>
  public string Name => Prefix + this.Dialect;

  /// <summary>PowerBASIC 3.5 for DOS.</summary>
  public static PowerBasicProfile Pb35 { get; } = new("pb35", "PowerBASIC 3.5 for DOS", false, true);

  /// <summary>PB-Compiler's experimental PowerBASIC 3.6.</summary>
  public static PowerBasicProfile Pb36 { get; } = new("pb36", "PowerBASIC 3.6 (experimental)", true, false);

  /// <summary>Every profile, oldest first.</summary>
  public static IReadOnlyList<PowerBasicProfile> All { get; } = [Pb35, Pb36];

  /// <summary>The names of every profile.</summary>
  public static IReadOnlyList<string> Names { get; } = [.. All.Select(profile => profile.Name)];

  /// <summary>The profile without <c>--profile</c>: <c>powerbasic/pb35</c>.</summary>
  public static PowerBasicProfile Default => Pb35;

  /// <summary>Reads a profile name: a full name, or <see langword="null"/> or <c>powerbasic</c> for the default.</summary>
  /// <param name="name">The name.</param>
  /// <param name="profile">The profile, or <see langword="null"/>.</param>
  /// <param name="error">Why the name names no profile, or <see langword="null"/>.</param>
  /// <returns>Whether the name names a profile.</returns>
  public static bool TryParse(string? name, out PowerBasicProfile? profile, out string? error) {
    if (name is null || string.Equals(name, "powerbasic", StringComparison.OrdinalIgnoreCase)) {
      profile = Default;
      error = null;
      return true;
    }

    profile = All.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
    error = profile is null ? $"unknown PowerBASIC profile '{name}'; expected {string.Join(", ", Names)}" : null;
    return profile is not null;
  }

  /// <summary>Reads a profile name.</summary>
  /// <param name="name">The name; <see langword="null"/> for the default.</param>
  /// <returns>The profile.</returns>
  /// <exception cref="ArgumentException">The name names no profile.</exception>
  public static PowerBasicProfile Parse(string? name)
    => TryParse(name, out var profile, out var error) ? profile! : throw new ArgumentException(error, nameof(name));

  /// <inheritdoc />
  public override string ToString() => this.Name;

}
