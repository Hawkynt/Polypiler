// An algorithm of the shape of a Cipher algorithm file whose instance has the property key of its base
// class and a method setKey of its own, as the modes of operation have: C++ has one name for the setter
// of the one and for the other. The method keeps what it is given apart, from the last byte to the first.
// The result is each byte fed, XORed with a byte of the property and a byte of the method in turn.
// Written for the tests of #3385.
const AlgorithmFramework = require('../../AlgorithmFramework');
const { Algorithm, IAlgorithmInstance, RegisterAlgorithm } = AlgorithmFramework;

class Keyed extends Algorithm {
  constructor() {
    super();
    this.name = 'Keyed';
  }

  /** @param {bool} isInverse */
  CreateInstance(isInverse) {
    return new KeyedMode();
  }
}

class KeyedInstance extends IAlgorithmInstance {
  constructor() {
    super();
    /** @type {uint8[]} */
    this._key = [0];
  }

  /** @param {uint8[]} value */
  set key(value) {
    this._key = value;
  }

  /** @returns {uint8[]} */
  get key() {
    return this._key;
  }
}

class KeyedMode extends KeyedInstance {
  constructor() {
    super();
    /** @type {uint8[]} */
    this.reversed = [0];
  }

  /** @param {uint8[]} key */
  setKey(key) {
    /** @type {uint8[]} */
    const reversed = [];
    for (let i = key.length - 1; i >= 0; i--)
      reversed.push(key[i]);
    this.reversed = reversed;
  }

  Result() {
    /** @type {uint8[]} */
    const output = [];
    for (let i = 0; i < this.input.length; i++)
      output.push(this.input[i] ^ this.key[i % this.key.length] ^ this.reversed[i % this.reversed.length]);
    return output;
  }
}

RegisterAlgorithm(new Keyed());

module.exports = { Keyed, KeyedInstance, KeyedMode };
