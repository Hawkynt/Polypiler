namespace Polypiler.Catalog;

/// <summary>Where an SPDX expression stands under a licence policy.</summary>
public enum LicenceStanding {

  /// <summary>The text is no SPDX expression.</summary>
  Unparsable,

  /// <summary>Neither distributed nor used as an oracle.</summary>
  Denied,

  /// <summary>Not distributed, but readable and runnable out of process as an oracle.</summary>
  ReferenceOnly,

  /// <summary>Allowed in what is distributed.</summary>
  Allowed

}

/// <summary>
/// The licence policy as the catalogue asks it (#291, #40). The policy itself lives in <c>Polypiler.Tooling</c>, a
/// layer above the catalogue, which passes it in through this port; the catalogue alone turns the answers into an
/// entry's <see cref="SourceUse"/> and <see cref="CatalogEntry.OutputLicence"/>.
/// </summary>
public interface ILicenceRules {

  /// <summary>
  /// The standing of an expression: <see cref="LicenceStanding.Allowed"/> when it may be distributed, else
  /// <see cref="LicenceStanding.ReferenceOnly"/> when it may serve as an oracle, else <see cref="LicenceStanding.Denied"/>.
  /// <c>OR</c> takes the better operand, <c>AND</c> the worse.
  /// </summary>
  /// <param name="expression">The SPDX expression.</param>
  /// <returns>The standing.</returns>
  LicenceStanding Standing(string expression);

  /// <summary>Whether an allowed expression cannot be satisfied without an identifier of the GPL family.</summary>
  /// <param name="expression">The SPDX expression.</param>
  /// <returns><see langword="true"/> when everything derived from it must carry <c>GPL-3.0-or-later</c>.</returns>
  bool RequiresGpl(string expression);

}
