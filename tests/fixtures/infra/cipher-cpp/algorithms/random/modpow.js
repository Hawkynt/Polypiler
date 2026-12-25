// An algorithm of the shape of a Cipher algorithm file whose instance takes integers of any size: the
// remainder of base^exponent by a modulus, with the sign of the base, and the bytes fed added to the
// base. The result is a byte for the sign, 1 for less than 0, and the bytes of the amount, the least
// significant first. Written for the tests of #3375.
const AlgorithmFramework = require('../../AlgorithmFramework');
const { Algorithm, IAlgorithmInstance, RegisterAlgorithm } = AlgorithmFramework;

class ModPow extends Algorithm {
  constructor() {
    super();
    this.name = 'ModPow';
  }

  /** @param {bool} isInverse */
  CreateInstance(isInverse) {
    return new ModPowInstance();
  }
}

class ModPowInstance extends IAlgorithmInstance {
  constructor() {
    super();
    /** @type {BigInt} */
    this._base = 0n;
    /** @type {BigInt} */
    this._modulus = 1n;
    /** @type {int32} */
    this.exponent = 1;
  }

  /** @param {BigInt} value */
  set base(value) {
    this._base = value;
  }

  /** @returns {BigInt} */
  get base() {
    return this._base;
  }

  /** @param {BigInt} modulus */
  setModulus(modulus) {
    this._modulus = modulus;
  }

  Result() {
    let start = this._base;
    for (let i = 0; i < this.input.length; i++)
      start = start + BigInt(this.input[i]);
    let power = 1n;
    for (let i = 0; i < this.exponent; i++)
      power = (power * start) % this._modulus;
    /** @type {uint8[]} */
    const bytes = [power < 0n ? 1 : 0];
    let left = power < 0n ? -power : power;
    while (left > 0n) {
      bytes.push(Number(left & 0xFFn));
      left = left >> 8n;
    }
    return bytes;
  }
}

RegisterAlgorithm(new ModPow());

module.exports = { ModPow, ModPowInstance };
