@EndToEnd @Layer.native
Feature: C++ has no condition the types decide
  A test whose answer is a constant is not written, nor the code it switches off. A test that calls a function
  runs all the same.

  Scenario Outline: A test of an array that always is one is not written
    Given the decided module "class B { constructor() { this.b = []; } feed(n) { if (!this.b) this.b = []; this.b.push(n | 0); } size() { return this.b ? this.b.length : 0; } } export function f(n) { n = n | 0; const x = new B(); x.feed(n); x.feed(n); return x.size() + n; }"
    When the decided module is translated to C++ with "--profile <profile>"
    Then the decided C++ has no constant condition
    And "f" of the decided C++ gives 7 for 5 and 0 for -2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test that calls a function is still run
    Given the decided module "function t(l) { l.push(1); return l.length > 0; } export function f(n) { const l = [n | 0]; const s = 'x'; if (t(l) && typeof s === 'number') return -1; return l.length; }"
    When the decided module is translated to C++ with "--profile cpp/cpp20"
    Then "f" of the decided C++ gives 2 for 1 and 2 for 0

  Scenario Outline: The pass can be switched off
    Given the decided module "class B { constructor() { this.b = []; } size() { return this.b ? this.b.length : 7; } } export function f(n) { return new B().size() + (n | 0); }"
    When the decided module is translated to C++ with "<option>"
    Then the decided C++ has a constant condition
    And "f" of the decided C++ gives 5 for 5 and -2 for -2

    Examples:
      | option              |
      | --opt none          |
      | --disable-opt O0005 |

  Scenario Outline: A test the type of a number decides is not written
    Given the decided module "function word(a, b) { return (a | (b << 8)) >>> 0; } export function f(n) { const d = new Uint8Array([n | 0, 1]); const w = word(d[0], d[1]); if (w < 0) throw new Error('negative'); let k = 0; for (let i = 0; i < d.length; i++) if (d[i] === -1) k++; return w + k; }"
    When the decided module is translated to C++ with "<option>"
    Then the decided C++ does not contain "negative"
    And "f" of the decided C++ gives 261 for 5 and 510 for -2

    Examples:
      | option              |
      | --profile cpp/cpp17 |
      | --profile cpp/cpp20 |
      | --profile cpp/cpp23 |

  Scenario Outline: A test inside the range of the type is written
    Given the decided module "function word(a, b) { return (a | (b << 8)) >>> 0; } export function f(n) { const d = new Uint8Array([n | 0, 0]); const w = word(d[0], d[1]); if (w <= 0) return -1; return w; }"
    When the decided module is translated to C++ with "<option>"
    Then the decided C++ contains "return -1.0;"
    And "f" of the decided C++ gives -1 for 0 and 254 for -2

    Examples:
      | option              |
      | --profile cpp/cpp20 |
      | --opt none          |

  Scenario: The conversion of a number nobody reads is not written
    Given the decided module "class G { constructor(n) { this.n = n; } _step() { /** @type {uint32} */ let s = 0; for (let i = 0; i < 4; i++) s ^= (this.n >> i) & 1; this.n = this.n + 1 | 0; return s; } run() { for (let i = 0; i < 3; i++) this._step(); return (this._step() & 255) + this.n; } } export function f(n) { return new G(n | 0).run(); }"
    When the decided module is translated to C++ with "--profile cpp/cpp20"
    Then the decided C++ does not contain "static_cast<double>(this->step());"
    And "f" of the decided C++ gives 10 for 5 and 3 for -2

  Scenario Outline: The typeof of a value that may be missing asks whether it is there
    Given the decided module "class A { constructor(name) { /** @type {string|null} */ this.name = name; } } /** @param {A} a */ function size(a) { if (typeof a.name !== 'string') return -1; return a.name.length; } export function f(n) { return size(new A(n > 2 ? 'abc' : null)); }"
    When the decided module is translated to C++ with "--profile <profile>"
    Then the decided C++ does not contain "object"
    And "f" of the decided C++ gives 3 for 5 and -1 for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The typeof of a value that may be missing is compared where the pass is switched off
    Given the decided module "class A { constructor(name) { /** @type {string|null} */ this.name = name; } } /** @param {A} a */ function size(a) { if (typeof a.name !== 'string') return -1; return a.name.length; } export function f(n) { return size(new A(n > 2 ? 'abc' : null)); }"
    When the decided module is translated to C++ with "--opt none"
    Then the decided C++ contains "object"
    And "f" of the decided C++ gives 3 for 5 and -1 for 1
