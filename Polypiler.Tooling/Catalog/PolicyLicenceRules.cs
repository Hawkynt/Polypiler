using System;
using Polypiler.Catalog;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Catalog;

/// <summary>The licence policy of #40 as the catalogue asks it (#291): <see cref="ILicenceRules"/> over a <see cref="LicencePolicy"/>.</summary>
/// <param name="policy">The policy.</param>
public sealed class PolicyLicenceRules(LicencePolicy policy) : ILicenceRules {

  private readonly LicencePolicy _policy = policy ?? throw new ArgumentNullException(nameof(policy));

  /// <inheritdoc/>
  /// <remarks>The distribution status first; a reference-only licence is denied there, so the corpus status decides between oracle use and none.</remarks>
  public LicenceStanding Standing(string expression) {
    ArgumentNullException.ThrowIfNull(expression);
    SpdxExpression parsed;
    try {
      parsed = SpdxExpression.Parse(expression);
    } catch (FormatException) {
      return LicenceStanding.Unparsable;
    }

    if (this._policy.Evaluate(parsed, LicenceMode.Distribution) == LicenceStatus.Allowed)
      return LicenceStanding.Allowed;
    return this._policy.Evaluate(parsed, LicenceMode.Corpus) == LicenceStatus.ReferenceOnly ? LicenceStanding.ReferenceOnly : LicenceStanding.Denied;
  }

  /// <inheritdoc/>
  /// <remarks>The class <see cref="EffectiveLicence.ClassOf"/> gives, which takes the weakest allowed alternative of an <c>OR</c> and the strongest member of an <c>AND</c>.</remarks>
  public bool RequiresGpl(string expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return EffectiveLicence.ClassOf(expression, this._policy) == LicenceClass.StrongCopyleft;
  }

}
