// Labelled jumps and switch sections that fall through (#229). Written for this repository; the
// tests compare what these functions do in node with what the imported functions do.

/**
 * Loops with break and continue: the odd numbers below n, up to 7.
 * @param {int32} n
 * @returns {int32}
 */
export function oddsBelow(n) {
  let c = 0;
  for (var i = 0; i < n; i++) {
    if (i % 2 === 0)
      continue;
    if (i > 7)
      break;
    c += i;
  }

  return c | 0;
}

/**
 * A switch whose default stands first and falls through into the next section.
 * @param {int32} x
 * @returns {int32}
 */
export function defaultFirst(x) {
  let r = 0;
  switch (x) {
    default:
      r += 100;
    case 1:
      r += 1;
      break;
    case 2:
      r += 2;
  }

  return r | 0;
}

/**
 * Every layout of fall-through: a section without break, a section that breaks, the default last.
 * @param {int32} x
 * @returns {int32}
 */
export function fallThrough(x) {
  let r = 0;
  switch (x) {
    case 1:
      r += 1;
    case 2:
      r += 2;
      break;
    case 3:
      r += 10;
      break;
    default:
      r = 9;
  }

  return r;
}

/**
 * Empty sections that share a body, and a section that falls through on one branch only.
 * @param {int32} x
 * @param {boolean} t
 * @returns {int32}
 */
export function sharedAndConditional(x, t) {
  let r = 0;
  switch (x) {
    case 1:
    case 2:
      r += 5;
      if (t)
        break;
    case 3:
      r += 7;
  }

  return r;
}

/**
 * Labelled continue and break leave the right loop.
 * @param {int32} n
 * @returns {int32}
 */
export function labelled(n) {
  let c = 0;
  outer: for (let i = 0; i < n; ++i) {
    for (let j = 0; j < n; ++j) {
      if (j === 2)
        continue outer;
      if (i === 3)
        break outer;
      ++c;
    }
  }

  return c | 0;
}

/**
 * A labelled continue through a while and a do-while, and a break of the outer loop from a switch.
 * @param {int32} n
 * @returns {int32}
 */
export function throughLoops(n) {
  let c = 0;
  let i = 0;
  rows: while (i < n) {
    ++i;
    let j = 0;
    do {
      ++j;
      switch (j | 0) {
        case 2:
          continue rows;
        case 5:
          break rows;
      }

      c += i * j;
    } while (j < n);
  }

  return c | 0;
}

/**
 * A continue of the loop from a switch that falls through: the switch is no loop of JavaScript.
 * @param {int32} n
 * @returns {int32}
 */
export function continueThroughFallingSwitch(n) {
  let c = 0;
  for (let i = 0; i < n; ++i) {
    switch ((i % 3) | 0) {
      case 0:
        c += 1;
      case 1:
        if (i > 4)
          continue;
        c += 10;
        break;
      default:
        c += 100;
    }

    c += 1000;
  }

  return c | 0;
}

/**
 * A break out of a labelled block, and a labelled block no break names.
 * @param {int32} a
 * @returns {int32}
 */
export function labelledBlock(a) {
  let r = 1;
  check: {
    if (a < 0)
      break check;
    r = 2;
    if (a > 10)
      break check;
    r = 3;
  }

  plain: {
    r += 10;
  }

  return r;
}

/**
 * A labelled break out of three loops, and two labels on one loop.
 * @param {int32} n
 * @returns {int32}
 */
export function deep(n) {
  let c = 0;
  a: b: for (let i = 0; i < n; ++i) {
    for (let j = 0; j < n; ++j) {
      for (let k = 0; k < n; ++k) {
        if (i + j + k === 4)
          break a;
        if (k === 1)
          continue b;
        ++c;
      }
    }
  }

  return c | 0;
}

/**
 * A labelled continue of a for…of over a typed array.
 * @param {uint8[]} data
 * @returns {int32}
 */
export function overBytes(data) {
  let c = 0;
  each: for (const b of data) {
    for (let k = 0; k < 3; ++k) {
      if (b === k)
        continue each;
      c += 1;
    }
  }

  return c | 0;
}
