// An algorithm of the shape of a Cipher algorithm file whose instance has the property step with a setter
// and no getter, which takes bytes, the highest first, and keeps an integer of any size, as the linear
// congruential generators have; and the field offset beside a method setOffset, which doubles what it is
// given. The result is the low byte of offset + step * i behind each byte fed, XORed with it.
// Written for the tests of #4433.
const AlgorithmFramework = require('../../AlgorithmFramework');
const { Algorithm, IAlgorithmInstance, RegisterAlgorithm } = AlgorithmFramework;

class Stepped extends Algorithm {
  constructor() {
    super();
    this.name = 'Stepped';
  }

  /** @param {bool} isInverse */
  CreateInstance(isInverse) {
    return new SteppedInstance();
  }
}

class SteppedInstance extends IAlgorithmInstance {
  constructor() {
    super();
    /** @type {BigInt} */
    this._step = 1n;
    /** @type {int32} */
    this.offset = 0;
  }

  /** @param {uint8[]} bytes */
  set step(bytes) {
    /** @type {BigInt} */
    let value = 0n;
    for (let i = 0; i < bytes.length; i++)
      value = (value << 8n) | BigInt(bytes[i]);
    this._step = value;
  }

  /** @param {int32} offset */
  setOffset(offset) {
    this.offset = offset * 2;
  }

  Result() {
    /** @type {uint8[]} */
    const output = [];
    let sum = BigInt(this.offset);
    for (let i = 0; i < this.input.length; i++) {
      output.push(this.input[i] ^ Number(sum & 0xFFn));
      sum = sum + this._step;
    }
    return output;
  }
}

RegisterAlgorithm(new Stepped());

module.exports = { Stepped, SteppedInstance };
