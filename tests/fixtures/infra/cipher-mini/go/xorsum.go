// A stand-in translation of algorithms/checksum/xorsum.js to Go, of the form the harness of
// polypiler-tooling cipher kat reaches a translation through: a package variable that holds the
// registered algorithms, CreateInstance, Feed and Result, and the members in MixedCaps. The methods
// Take* check that the driver gives each recorded value as the declared type. Written for the tests
// of #2885.
package xorsum

import (
	"errors"
	"math"
	"math/big"
)

type Algorithm interface {
	CreateInstance(isInverse bool) Instance
}

type Instance interface {
	Feed(data []uint8)
	Result() []uint8
}

type XorSum struct {
	Name string
	Seed int32
}

type instanceBase struct {
	Input []uint8
}

func (this *instanceBase) Feed(data []uint8) {
	this.Input = append(this.Input, data...)
}

type XorSumInstance struct {
	instanceBase
	Seed   int32
	Key    int32
	Turns  float64
	Width  uint8
	Flag   bool
	hidden int32
	mask   []uint8
}

func (this *XorSum) CreateInstance(isInverse bool) Instance {
	if this.Seed == 99 {
		return nil
	}
	return &XorSumInstance{Seed: this.Seed}
}

func (this *XorSumInstance) SetKey(key int32) {
	this.Key = key & 0xFF
}

func (this *XorSumInstance) SetMask(mask []uint8) {
	this.mask = mask
}

func (this *XorSumInstance) Explode() {
	panic("boom")
}

func (this *XorSumInstance) Refuse() error {
	return errors.New("refused")
}

func (this *XorSumInstance) Accept() (int32, error) {
	this.Key ^= 1
	return 0, nil
}

func (this *XorSumInstance) Recurse(depth int32) int32 {
	return this.Recurse(depth+1) + 1
}

func (this *XorSumInstance) TakeNumbers(whole int32, fraction float32, flag bool, text string, long uint64, wide *big.Int, nothing []uint8) {
	if fraction != 1.5 || !flag || text != "abc" || long != math.MaxUint64 || wide.String() != "-340282366920938463463374607431768211456" || nothing != nil {
		panic("a number has not arrived")
	}
	this.Key ^= whole
}

func (this *XorSumInstance) TakeReals(reals []float64) {
	if !math.IsNaN(reals[0]) || !math.IsInf(reals[1], -1) || !math.Signbit(reals[2]) || reals[3] != 0.5 {
		panic("a real has not arrived")
	}
}

func (this *XorSumInstance) TakeSequences(data []uint8, fixed [2]uint8, words []uint32, rows [][]int32, pointed *int32) {
	this.Key ^= int32(data[0]) ^ int32(fixed[1]) ^ int32(words[0]) ^ rows[0][0] ^ *pointed
}

func (this *XorSumInstance) TakeAnything(number, big_, flag, text, data, typed, list any) {
	if number.(float64) != 6 || big_.(*big.Int).Int64() != 7 || !flag.(bool) || text.(string) != "t" || typed.([]float64)[0] != 2 || list.([]any)[0].(float64) != 3 {
		panic("a value has not arrived")
	}
	this.Key ^= int32(data.([]uint8)[0])
}

func (this *XorSumInstance) TakeByte(value uint8) {
	this.Key ^= int32(value)
}

func (this *XorSumInstance) TakeSmall(value int8) {
	this.Key ^= int32(value) & 0xFF
}

func (this *XorSumInstance) TakePair(pair [2]uint8) {
	this.Key ^= int32(pair[0])
}

func (this *XorSumInstance) TakeRest(first int32, rest ...uint8) {
	this.Key ^= first
	for _, item := range rest {
		this.Key ^= int32(item)
	}
}

func (this *XorSumInstance) TakeReal(value float64) {
	this.Key ^= int32(value)
}

func (this *XorSumInstance) TakeError(value error) {
	panic("a value that is no error was given")
}

func (this *XorSumInstance) TakeCipher(cipher *XorSumInstance) {
	this.Key ^= cipher.Key
}

func (this *XorSumInstance) TakeAlgorithm(algorithm *XorSum) {
	this.Key ^= algorithm.Seed
}

func (this *XorSumInstance) Result() []uint8 {
	sum := this.Seed ^ this.Key ^ int32(this.Turns) ^ int32(this.Width) ^ this.hidden
	if this.Flag {
		sum ^= 1
	}
	if this.mask != nil {
		sum ^= int32(this.mask[0])
	}
	for _, item := range this.Input {
		sum = (sum ^ int32(item)) & 0xFF
	}
	return []uint8{uint8(sum)}
}

var _ Algorithm = (*XorSum)(nil)

var count, names = 2, []string{"XorSum-0", "XorSum-7"}

var algorithms []Algorithm

func init() {
	algorithms = append(algorithms, nil, &XorSum{Name: names[0]}, &XorSum{Name: names[count-1], Seed: 7}, &XorSum{Name: "XorSum-99", Seed: 99})
}
