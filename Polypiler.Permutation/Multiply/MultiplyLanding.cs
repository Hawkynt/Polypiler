using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Polypiler.Permutation.Multiply;

/// <summary>A partial product of a multiply: an input bit times a multiplier bit, which lands in the column of their positions' sum.</summary>
/// <param name="InputBit">The input bit, before the pre-shift.</param>
/// <param name="MultiplierBit">The multiplier bit.</param>
public readonly record struct Contributor(int InputBit, int MultiplierBit);

/// <summary>
/// Where the bits of a multiply's input may land, column by column of the product - analysis only. Its
/// masks say which columns are certain to hold a single input bit for every input (<see cref="CleanMask"/>);
/// they are never the value of a multiplication, which only <see cref="MultiplyForm.Evaluate"/> gives.
/// </summary>
/// <param name="Width">The width of the product.</param>
/// <param name="Contributors">For each column, the partial products that lie in it.</param>
/// <param name="Carries">For each column <c>p</c>, <c>carry(p)</c>: the largest carry into it any input can produce.</param>
/// <param name="PossibleMask">The columns some partial product lies in: BitPerm's <c>mul.apply</c> of the pre-masked input.</param>
/// <param name="CollisionMask">The columns two or more partial products lie in.</param>
/// <param name="CarryReachMask">The columns some carry may reach.</param>
/// <param name="CleanMask">The columns with at most one partial product and no carry: their bit is that input bit, or 0, for every input.</param>
public sealed record LandingMap(int Width, IReadOnlyList<IReadOnlyList<Contributor>> Contributors, IReadOnlyList<BigInteger> Carries,
  BigInteger PossibleMask, BigInteger CollisionMask, BigInteger CarryReachMask, BigInteger CleanMask);

/// <summary>
/// The possible-landing analysis of a multiply (#531): converted from the landing counts of BitPerm's
/// <c>mul.findRoutings</c> (see <c>THIRD-PARTY-NOTICE.BitPerm.txt</c>), with the carries of binary
/// multiplication as Knuth, TAOCP vol. 2 §4.3.1, adds its columns: <c>sum(p) = count(p) + carry(p)</c>,
/// <c>carry(p + 1) = ⌊sum(p) / 2⌋</c>, from <c>carry(0) = 0</c> - the largest column sum any input can
/// produce. Unlike BitPerm's carry risk, a carry is not stopped by an empty column: a sum of 4 below it
/// carries 2, which still carries 1 past it.
/// </summary>
public static class MultiplyLanding {

  /// <summary>Analyzes where the bits of a form's input may land.</summary>
  /// <param name="form">The form.</param>
  /// <returns>The landing map of its product, before the post-shift and post-mask.</returns>
  public static LandingMap Analyze(MultiplyForm form) {
    ArgumentNullException.ThrowIfNull(form);
    var columns = Enumerable.Range(0, form.Width).Select(_ => new List<Contributor>()).ToArray();
    for (var shifted = 0; shifted + form.PreShift < form.Width; ++shifted) {
      var input = shifted + form.PreShift;
      if ((form.PreMask >> input).IsEven)
        continue;

      for (var bit = 0; shifted + bit < form.Width; ++bit)
        if (!(form.Multiplier >> bit).IsEven)
          columns[shifted + bit].Add(new Contributor(input, bit));
    }

    var carries = new BigInteger[form.Width];
    var (possible, collision, reach, clean) = (BigInteger.Zero, BigInteger.Zero, BigInteger.Zero, BigInteger.Zero);
    var carry = BigInteger.Zero;
    for (var column = 0; column < form.Width; ++column) {
      var bit = BigInteger.One << column;
      var count = columns[column].Count;
      carries[column] = carry;
      if (count > 0)
        possible |= bit;
      if (count > 1)
        collision |= bit;
      if (carry > 0)
        reach |= bit;
      else if (count <= 1)
        clean |= bit;

      carry = (count + carry) / 2;
    }

    return new LandingMap(form.Width, [.. columns], carries, possible, collision, reach, clean);
  }

}
