// A setter with a local named value, which C# reserves in a setter for the value set (CS0136).
// Written for this repository.

class Box {
  constructor() {
    this.total = 0;
  }

  set seed(bytes) {
    this.total = 0;
    for (let i = 0; i < 2; i++) {
      const value = bytes + i;
      this.total = this.total + value;
    }
  }

  get seed() {
    return this.total;
  }
}

export function f(n) {
  const box = new Box();
  box.seed = n;
  return box.seed;
}
