namespace Polypiler.Core.Backends.Go;

/// <summary>The helpers of lazy sequences (#3686).</summary>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that makes one enumeration of all loops over a sequence, as a generator object is.</summary>
  public const string SinglePass = "plySinglePass";

  /// <summary>The name of the helper of the elements of a slice as a sequence, <c>slices.Values</c> below Go 1.23.</summary>
  public const string Values = "plyValues";

  /// <summary>The name of the type of a position in a sequence, which stays where the last step left it (#1870).</summary>
  public const string Cursor = "plyCursor";

  /// <summary>The name of the helper that opens a cursor on a sequence: a coroutine of the package <c>iter</c>.</summary>
  public const string OpenCursor = "plyOpenCursor";

  /// <summary>The name of the helper that opens a cursor on a slice, whose place is an index.</summary>
  public const string OpenSlice = "plyOpenSlice";

  /// <summary>The name of the helper of the values a loop still finds at a cursor it closes, as a generator object that is stepped as well gives them.</summary>
  public const string Remaining = "plyRemaining";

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
    Cursor => """
      // plyCursor is a position in a sequence that stays where the last step left it.
      type plyCursor[T any] struct {
      	next    func() (T, bool)
      	stop    func()
      	current T
      }

      func (c *plyCursor[T]) moveNext() bool {
      	v, ok := c.next()
      	if ok {
      		c.current = v
      	}
      	return ok
      }
      """,
    OpenCursor => """
      func plyOpenCursor[T any](s iter.Seq[T]) *plyCursor[T] {
      	c := new(plyCursor[T])
      	c.next, c.stop = iter.Pull(s)
      	return c
      }
      """,
    OpenSlice => """
      func plyOpenSlice[T any](a []T) *plyCursor[T] {
      	c := new(plyCursor[T])
      	i := 0
      	c.next = func() (T, bool) {
      		if i == len(a) {
      			var none T
      			return none, false
      		}
      		i++
      		return a[i-1], true
      	}
      	c.stop = func() {
      		i = len(a)
      	}
      	return c
      }
      """,
    Remaining => """
      func plyRemaining[T any](c *plyCursor[T]) iter.Seq[T] {
      	return func(yield func(T) bool) {
      		defer c.stop()
      		for c.moveNext() {
      			if !yield(c.current) {
      				return
      			}
      		}
      	}
      }
      """,
    _ => null
  };

}
