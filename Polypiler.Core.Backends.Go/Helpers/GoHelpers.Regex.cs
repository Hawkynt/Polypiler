using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helper of <c>RegexExec</c> (#4557): the first match of a pattern in the canonical form of
/// <c>Polypiler.Core.IR.RegexRuntime</c>, over UTF-16 code units. Go's <c>regexp</c> has no look around and no
/// backreference, matches code points and keeps other captures of a repetition. The meaning is that of ECMA-262
/// §22.2.2, but a group keeps its capture of an earlier repetition, as .NET keeps it. The matches go back over one
/// stack of choices, so that a long text needs no deep recursion.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the function of the first match of a canonical pattern from a start on; it needs the four others.</summary>
  public const string RegexExec = "plyRegexExec";

  /// <summary>The name of the variable of the patterns the package has read.</summary>
  public const string Regexes = "plyRegexes";

  /// <summary>The name of the type of a pattern as steps, with the methods that read and match it.</summary>
  public const string Regex = "plyRegex";

  /// <summary>The name of the type of a step of <see cref="Regex"/>.</summary>
  public const string RegexStep = "plyRegexStep";

  /// <summary>The name of the type of a choice of a match, or of a value it had before.</summary>
  public const string RegexUndo = "plyRegexUndo";

  private static readonly Dictionary<string, string> _regexes = new(StringComparer.Ordinal) {
    [RegexExec] = """
      // plyRegexExec finds the first match of a pattern in the UTF-16 code units of s from start on: the
      // start and the length of it and of each group, -1 and 0 for a group without a match; nothing for none.
      func plyRegexExec(s, pattern string, start int32) []int32 {
      	made, ok := plyRegexes.Load(pattern)
      	if !ok {
      		reader := &plyRegex{pattern: utf16.Encode([]rune(pattern)), groups: []int{0}, slots: 2}
      		reader.steps = append(reader.choices(false), plyRegexStep{op: 9})
      		if reader.at < len(reader.pattern) {
      			panic("invalid operation")
      		}
      		made, _ = plyRegexes.LoadOrStore(pattern, reader)
      	}
      	x := made.(*plyRegex)
      	text := utf16.Encode([]rune(s))
      	slots := make([]int, x.slots)
      	var stack []plyRegexUndo
      	for i := int(start); i >= 0 && i <= len(text); i++ {
      		if i > 0 && x.steps[0].op == 8 {
      			break
      		}
      		for j := range slots {
      			slots[j] = -1
      		}
      		end := x.match(text, i, slots, &stack)
      		if end < 0 {
      			continue
      		}
      		slots[0], slots[1] = i, end
      		spans := make([]int32, 0, 2*len(x.groups))
      		for _, slot := range x.groups {
      			if slots[slot] < 0 {
      				spans = append(spans, -1, 0)
      			} else {
      				spans = append(spans, int32(slots[slot]), int32(slots[slot+1]-slots[slot]))
      			}
      		}
      		return spans
      	}
      	return []int32{}
      }
      """,
    [Regexes] = """
      // plyRegexes holds the regular expressions the package has read, by their pattern.
      var plyRegexes sync.Map
      """,
    [Regex] = """
      // plyRegex is a regular expression and the state of reading it.
      type plyRegex struct {
      	pattern []uint16
      	at      int
      	groups  []int
      	slots   int
      	steps   []plyRegexStep
      }

      // next tells whether the pattern goes on with a text of ASCII.
      func (x *plyRegex) next(text string) bool {
      	if x.at+len(text) > len(x.pattern) {
      		return false
      	}
      	for i := 0; i < len(text); i++ {
      		if x.pattern[x.at+i] != uint16(text[i]) {
      			return false
      		}
      	}
      	return true
      }

      // accept reads a text where the pattern goes on with it.
      func (x *plyRegex) accept(text string) bool {
      	if !x.next(text) {
      		return false
      	}
      	x.at += len(text)
      	return true
      }

      // take gives count new slots, the first of them.
      func (x *plyRegex) take(count int) int {
      	x.slots += count
      	return x.slots - count
      }

      // choices reads what stands between "|" up to a ")" or the end, back for steps that go towards the start.
      func (x *plyRegex) choices(back bool) []plyRegexStep {
      	steps := x.sequence(back)
      	if !x.accept("|") {
      		return steps
      	}
      	rest := x.choices(back)
      	steps = append([]plyRegexStep{{op: 1, to: len(steps) + 2}}, steps...)
      	steps = append(steps, plyRegexStep{op: 2, to: len(rest) + 1})
      	return append(steps, rest...)
      }

      func (x *plyRegex) sequence(back bool) []plyRegexStep {
      	var steps []plyRegexStep
      	for x.at < len(x.pattern) && !x.next("|") && !x.next(")") {
      		term := x.repeated(x.term(back))
      		if back {
      			steps = append(term, steps...)
      		} else {
      			steps = append(steps, term...)
      		}
      	}
      	return steps
      }

      // term reads a group, a look, a set or a unit without its repetition.
      func (x *plyRegex) term(back bool) []plyRegexStep {
      	if x.accept("^") {
      		return []plyRegexStep{{op: 8}}
      	}
      	if x.accept("(?:") {
      		return x.closed(x.choices(back))
      	}
      	for i, look := range []string{"(?=", "(?!", "(?<=", "(?<!"} {
      		if x.accept(look) {
      			slot := x.take(2)
      			steps := x.closed(x.choices(i > 1))
      			steps = append([]plyRegexStep{{op: 10, slot: slot, not: i%2 > 0, to: len(steps) + 2}}, steps...)
      			return append(steps, plyRegexStep{op: 11, slot: slot, not: i%2 > 0})
      		}
      	}
      	if x.accept("(") {
      		slot := x.take(3)
      		x.groups = append(x.groups, slot)
      		steps := append([]plyRegexStep{{op: 3, slot: slot}}, x.closed(x.choices(back))...)
      		return append(steps, plyRegexStep{op: 4, slot: slot})
      	}
      	step := plyRegexStep{min: 1, max: 1, back: back}
      	if x.accept("[") {
      		step.not = x.accept("^")
      		for !x.accept("]") {
      			low := x.unit()
      			high := low
      			if x.accept("-") {
      				high = x.unit()
      			}
      			step.set = append(step.set, low, high)
      		}
      		return []plyRegexStep{step}
      	}
      	if x.next("\\") && x.at+1 < len(x.pattern) && x.pattern[x.at+1]-49 < 9 {
      		x.at += 2
      		return []plyRegexStep{{op: 12, slot: int(x.pattern[x.at-1]) - 48, back: back}}
      	}
      	unit := x.unit()
      	step.set = []uint16{unit, unit}
      	return []plyRegexStep{step}
      }

      func (x *plyRegex) closed(steps []plyRegexStep) []plyRegexStep {
      	if !x.accept(")") {
      		panic("invalid operation")
      	}
      	return steps
      }

      // unit reads one code unit, itself or behind a backslash.
      func (x *plyRegex) unit() uint16 {
      	if x.accept("\\u") {
      		var unit uint16
      		for i := 0; i < 4; i++ {
      			digit := x.unit() | 32
      			if digit > 57 {
      				digit += 9
      			}
      			unit = unit<<4 | digit&15
      		}
      		return unit
      	}
      	x.accept("\\")
      	if x.at == len(x.pattern) {
      		panic("invalid operation")
      	}
      	x.at++
      	return x.pattern[x.at-1]
      }

      func (x *plyRegex) number(none int) int {
      	if x.at == len(x.pattern) || x.pattern[x.at]-48 > 9 {
      		return none
      	}
      	n := 0
      	for ; x.at < len(x.pattern) && x.pattern[x.at]-48 <= 9; x.at++ {
      		n = n*10 + int(x.pattern[x.at]-48)
      	}
      	return n
      }

      // repeated reads the repetition behind a term, if there is one.
      func (x *plyRegex) repeated(steps []plyRegexStep) []plyRegexStep {
      	least, most := 0, math.MaxInt32
      	if x.accept("?") {
      		most = 1
      	} else if x.accept("+") {
      		least = 1
      	} else if x.accept("{") {
      		least = x.number(0)
      		most = least
      		if x.accept(",") {
      			most = x.number(math.MaxInt32)
      		}
      		x.accept("}")
      	} else if !x.accept("*") {
      		return steps
      	}
      	lazy := x.accept("?")
      	if len(steps) == 1 && steps[0].op == 0 && steps[0].min == 1 && steps[0].max == 1 && !lazy {
      		steps[0].min, steps[0].max = least, most
      		return steps
      	}
      	if least == 0 && most == 1 {
      		return append([]plyRegexStep{{op: 1, lazy: lazy, to: len(steps) + 1}}, steps...)
      	}
      	slot := x.take(2)
      	steps = append([]plyRegexStep{{op: 5, slot: slot}, {op: 6, slot: slot, min: least, max: most, lazy: lazy, to: len(steps) + 3}, {op: 7, slot: slot}}, steps...)
      	return append(steps, plyRegexStep{op: 2, to: 1 - len(steps)})
      }

      // match gives the end of a match that starts at i, or -1.
      func (x *plyRegex) match(text []uint16, i int, slots []int, left *[]plyRegexUndo) int {
      	stack := (*left)[:0]
      	defer func() { *left = stack }()
      	set := func(slot, value int) {
      		stack = append(stack, plyRegexUndo{-1, slot, slots[slot]})
      		slots[slot] = value
      	}
      	at := 0
      	for {
      		step := &x.steps[at]
      		fits := true
      		at++
      		switch step.op {
      		case 0:
      			n, by := 0, 1
      			if step.back {
      				by = -1
      				for n < step.max && i-n > 0 && step.has(text[i-n-1]) {
      					n++
      				}
      			} else {
      				for n < step.max && i+n < len(text) && step.has(text[i+n]) {
      					n++
      				}
      			}
      			fits = n >= step.min
      			if n > step.min {
      				stack = append(stack, plyRegexUndo{at, i + by*step.min, i + by*(n-1)})
      			}
      			i += by * n
      		case 1:
      			other := at - 1 + step.to
      			if step.lazy {
      				at, other = other, at
      			}
      			stack = append(stack, plyRegexUndo{other, i, i})
      		case 2:
      			at += step.to - 1
      		case 3:
      			set(step.slot+2, i)
      		case 4:
      			low, high := slots[step.slot+2], i
      			if low > high {
      				low, high = high, low
      			}
      			set(step.slot, low)
      			set(step.slot+1, high)
      		case 5:
      			set(step.slot, 0)
      			set(step.slot+1, -1)
      		case 6:
      			n, leave := slots[step.slot], at-1+step.to
      			if n >= step.max || n >= step.min && slots[step.slot+1] == i {
      				at = leave
      			} else if n >= step.min {
      				if step.lazy {
      					at, leave = leave, at
      				}
      				stack = append(stack, plyRegexUndo{leave, i, i})
      			}
      		case 7:
      			set(step.slot, slots[step.slot]+1)
      			set(step.slot+1, i)
      		case 8:
      			fits = i == 0
      		case 9:
      			return i
      		case 10:
      			height := len(stack)
      			set(step.slot, height)
      			set(step.slot+1, i)
      			if step.not {
      				stack = append(stack, plyRegexUndo{at - 1 + step.to, i, i})
      			}
      		case 11:
      			// The choices inside a look are gone; the old values of the groups stay for a choice in front of it.
      			height := slots[step.slot]
      			i = slots[step.slot+1]
      			fits = !step.not
      			kept := stack[:height]
      			if fits {
      				for _, undo := range stack[height:] {
      					if undo.step < 0 {
      						kept = append(kept, undo)
      					}
      				}
      			} else {
      				for j := len(stack) - 1; j >= height; j-- {
      					if stack[j].step < 0 {
      						slots[stack[j].at] = stack[j].last
      					}
      				}
      			}
      			stack = kept
      		case 12:
      			from := x.groups[step.slot]
      			if slots[from] >= 0 {
      				same := text[slots[from]:slots[from+1]]
      				if step.back {
      					i -= len(same)
      				}
      				fits = i >= 0 && i+len(same) <= len(text)
      				for j := 0; fits && j < len(same); j++ {
      					fits = same[j] == text[i+j]
      				}
      				if !step.back {
      					i += len(same)
      				}
      			}
      		}
      		for !fits {
      			top := len(stack) - 1
      			if top < 0 {
      				return -1
      			}
      			undo := &stack[top]
      			if undo.step < 0 {
      				slots[undo.at] = undo.last
      				stack = stack[:top]
      				continue
      			}
      			at, i, fits = undo.step, undo.last, true
      			if undo.at == undo.last {
      				stack = stack[:top]
      			} else if undo.at < undo.last {
      				undo.last--
      			} else {
      				undo.last++
      			}
      		}
      	}
      }
      """,
    [RegexStep] = """
      // plyRegexStep is a step of a regular expression, op what it does: 0 reads min to max units of set,
      // 1 chooses the next step or the one to steps on, 2 goes to that one, 3 and 4 start and end a group,
      // 5 starts a repetition, 6 repeats it or goes to steps on, 7 counts it, 8 is the start of the text,
      // 9 the match, 10 and 11 start and end a look, 12 is what group slot has matched.
      type plyRegexStep struct {
      	op, slot, to, min, max int
      	// The first and the last unit of each range.
      	set []uint16
      	// All units but those of set or a look that must fail; towards the start; the fewest first.
      	not, back, lazy bool
      }

      func (step *plyRegexStep) has(unit uint16) bool {
      	for i := 0; i < len(step.set); i += 2 {
      		if step.set[i] <= unit && unit <= step.set[i+1] {
      			return !step.not
      		}
      	}
      	return step.not
      }
      """,
    [RegexUndo] = """
      // plyRegexUndo is a choice to go back to, a step at each place from last to at, or, for the step -1,
      // the value last of the slot at.
      type plyRegexUndo struct {
      	step, at, last int
      }
      """
  };

}
