package main

import (
	"encoding/base64"
	"encoding/binary"
)

// quickXor 是 OneDrive 自己定的散列：第 n 个字节落在第 n×11 位上，160 位一圈，最后八个字节再叠上长度。
func quickXor(data []byte) string {
	var stacked [160]byte
	for i, b := range data {
		stacked[i%160] ^= b
	}
	var hash [20]byte
	for i, b := range stacked {
		place, shift := i*11%160/8, i*11%160%8
		hash[place] ^= b << shift
		hash[(place+1)%20] ^= byte(uint(b) >> (8 - shift))
	}
	var size [8]byte
	binary.LittleEndian.PutUint64(size[:], uint64(len(data)))
	for i, b := range size {
		hash[12+i] ^= b
	}
	return base64.StdEncoding.EncodeToString(hash[:])
}
