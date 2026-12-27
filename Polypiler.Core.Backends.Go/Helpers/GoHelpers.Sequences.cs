namespace Polypiler.Core.Backends.Go;

/// <summary>The helpers of lazy sequences (#3686).</summary>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that makes one enumeration of all loops over a sequence, as a generator object is.</summary>
  public const string SinglePass = "plySinglePass";

  /// <summary>The name of the helper of the elements of a slice as a sequence, <c>slices.Values</c> below Go 1.23.</summary>
  public const string Values = "plyValues";

  /// <summary>The text of a helper of sequences, or <see langword="null"/> for another name.</summary>
  private static string? SequenceText(string name) => name switch {
    SinglePass => """
      func plySinglePass[T any](s iter.Seq[T]) iter.Seq[T] {
      	var next func() (T, bool)
      	var stop func()
      	return func(yield func(T) bool) {
      		if next == nil {
      			next, stop = iter.Pull(s)
      		}
      		defer stop()
      		for {
      			v, ok := next()
      			if !ok || !yield(v) {
      				return
      			}
      		}
      	}
      }
      """,
    Values => """
      func plyValues[T any](a []T) func(yield func(T) bool) {
      	return func(yield func(T) bool) {
      		for _, v := range a {
      			if !yield(v) {
      				return
      			}
      		}
      	}
      }
      """,
    _ => null
  };

}
