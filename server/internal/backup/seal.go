package backup

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"encoding/json"
	"errors"
)

// Seal 是锁密码和密钥用的钥匙，从口令算出来。口令自己不存。
type Seal struct {
	Rounds int    `json:"rounds"`
	Salt   []byte `json:"salt"`
	Key    []byte `json:"key,omitempty"`
}

const (
	rounds = 600_000
	// MinPassphrase 是口令最短几个字。
	MinPassphrase = 10
	about         = "markio-secrets-1"
)

var (
	ErrShort      = errors.New("口令至少要 10 个字")
	ErrPassphrase = errors.New("口令不对，或者这一份坏了")
)

// NewSeal 从口令做一把钥匙。
func NewSeal(passphrase string) (Seal, error) {
	if len([]rune(passphrase)) < MinPassphrase {
		return Seal{}, ErrShort
	}
	salt := make([]byte, 16)
	_, _ = rand.Read(salt)
	key, err := pbkdf2.Key(sha256.New, passphrase, salt, rounds, 32)
	return Seal{rounds, salt, key}, err
}

type sealedFile struct {
	Data []byte `json:"data"`
}

// sealed 是锁好的样子。
type sealed struct {
	Seal
	Nonce []byte `json:"nonce"`
	Data  []byte `json:"data"`
}

func (s Seal) box() (cipher.AEAD, error) {
	block, err := aes.NewCipher(s.Key)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCM(block)
}

func (s Seal) lock(files map[string]sealedFile) ([]byte, error) {
	box, err := s.box()
	if err != nil {
		return nil, err
	}
	plain, err := json.Marshal(files)
	if err != nil {
		return nil, err
	}
	nonce := make([]byte, box.NonceSize())
	_, _ = rand.Read(nonce)
	return json.Marshal(sealed{Seal{Rounds: s.Rounds, Salt: s.Salt}, nonce, box.Seal(nil, nonce, plain, []byte(about))})
}

func unlock(locked []byte, passphrase string) (map[string]sealedFile, error) {
	var it sealed
	if err := json.Unmarshal(locked, &it); err != nil || it.Rounds < 1 || it.Rounds > 100*rounds {
		return nil, ErrPassphrase
	}
	key, err := pbkdf2.Key(sha256.New, passphrase, it.Salt, it.Rounds, 32)
	if err != nil {
		return nil, err
	}
	box, err := Seal{Key: key}.box()
	if err != nil || len(it.Nonce) != box.NonceSize() {
		return nil, ErrPassphrase
	}
	plain, err := box.Open(nil, it.Nonce, it.Data, []byte(about))
	if err != nil {
		return nil, ErrPassphrase
	}
	files := map[string]sealedFile{}
	return files, json.Unmarshal(plain, &files)
}
