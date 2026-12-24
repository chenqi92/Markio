package bell

import (
	"bytes"
	"context"
	"crypto/rand"
	"crypto/tls"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"mime"
	"net"
	"net/mail"
	"net/smtp"
	"net/textproto"
	"strconv"
	"strings"
	"time"
)

// Mail 是用自己的邮箱发给自己。
type Mail struct {
	Host string `json:"host,omitempty"`
	// Port 是 465 就一上来就加密，别的先连上再加密。
	Port     int    `json:"port,omitempty"`
	User     string `json:"user,omitempty"`
	Password string `json:"password,omitempty"`
	From     string `json:"from,omitempty"`
	To       string `json:"to,omitempty"`
}

// IsSet 是填够了能发。
func (m Mail) IsSet() bool { return m.Host != "" && m.To != "" }

const wrap = 76

// letter 是写好的一封信。
func (m Mail) letter(it Message, from, to *mail.Address, now time.Time) []byte {
	var out bytes.Buffer
	id := make([]byte, 12)
	_, _ = rand.Read(id)
	_, host, _ := strings.Cut(from.Address, "@")
	for _, line := range [][2]string{
		{"From", (&mail.Address{Name: it.Site, Address: from.Address}).String()}, {"To", to.String()}, {"Subject", mime.BEncoding.Encode("utf-8", strings.Join(strings.Fields(it.Site+"："+it.Title), " "))},
		{"Date", now.Format(time.RFC1123Z)}, {"Message-ID", "<" + hex.EncodeToString(id) + "@" + host + ">"}, {"Auto-Submitted", "auto-generated"},
		{"MIME-Version", "1.0"}, {"Content-Type", "text/plain; charset=utf-8"}, {"Content-Transfer-Encoding", "base64"},
	} {
		out.WriteString(line[0] + ": " + line[1] + "\r\n")
	}
	out.WriteString("\r\n")
	body := base64.StdEncoding.EncodeToString([]byte(strings.ReplaceAll(it.text(64<<10), "\n", "\r\n") + "\r\n"))
	for len(body) > 0 {
		count := min(wrap, len(body))
		out.WriteString(body[:count] + "\r\n")
		body = body[count:]
	}
	return out.Bytes()
}

func (b *Bell) mail(ctx context.Context, m Mail, it Message) error {
	if m.From == "" {
		m.From = m.User
	}
	from, err := mail.ParseAddress(m.From)
	if err != nil {
		return &Trouble{"发信的邮箱写得不对"}
	}
	to, err := mail.ParseAddress(m.To)
	if err != nil {
		return &Trouble{"收信的邮箱写得不对"}
	}
	if m.Port == 0 {
		m.Port = 465
	}
	ctx, stop := context.WithTimeout(ctx, 40*time.Second)
	defer stop()
	line, err := (&net.Dialer{Timeout: 15 * time.Second}).DialContext(ctx, "tcp", net.JoinHostPort(m.Host, strconv.Itoa(m.Port)))
	if err != nil {
		return errReach
	}
	defer line.Close()
	if until, ok := ctx.Deadline(); ok {
		_ = line.SetDeadline(until)
	}
	secure := &tls.Config{}
	if b.TLS != nil {
		secure = b.TLS.Clone()
	}
	secure.ServerName = m.Host
	if m.Port == b.tlsPort {
		line = tls.Client(line, secure)
	}
	server, err := smtp.NewClient(line, m.Host)
	if err != nil {
		return mailTrouble(err)
	}
	defer server.Close()
	if can, _ := server.Extension("STARTTLS"); can && m.Port != b.tlsPort {
		if err := server.StartTLS(secure); err != nil {
			return mailTrouble(err)
		}
	}
	// 密码和访客的问题都不能明着在路上走。
	if _, isSecret := server.TLSConnectionState(); !isSecret && !isHere(m.Host) {
		return &Trouble{"这个端口不加密，换一个，多半是 465 或 587"}
	}
	if m.Password != "" {
		if err := server.Auth(smtp.PlainAuth("", m.User, m.Password, m.Host)); err != nil {
			return mailTrouble(err)
		}
	}
	if err := server.Mail(from.Address); err != nil {
		return mailTrouble(err)
	}
	if err := server.Rcpt(to.Address); err != nil {
		return mailTrouble(err)
	}
	body, err := server.Data()
	if err != nil {
		return mailTrouble(err)
	}
	if _, err := body.Write(m.letter(it, from, to, b.now())); err != nil {
		return mailTrouble(err)
	}
	if err := body.Close(); err != nil {
		return mailTrouble(err)
	}
	// 信已经收下了，道别没道成不算没发。
	_ = server.Quit()
	return nil
}

// isHere 是发信服务器就在这台机器上。
func isHere(host string) bool {
	ip := net.ParseIP(host)
	return host == "localhost" || ip != nil && ip.IsLoopback()
}

// mailTrouble 把发信服务器说的变成一句。它的原话里可能有邮箱，只留代号。
func mailTrouble(err error) error {
	var said *textproto.Error
	var bad *tls.CertificateVerificationError
	switch {
	case errors.As(err, &said) && (said.Code == 535 || said.Code == 534 || said.Code == 530):
		return &Trouble{"邮箱的用户名或密码不对，多数邮箱要用单独的授权码"}
	case errors.As(err, &said):
		return &Trouble{"发信服务器没收，回的是 " + strconv.Itoa(said.Code)}
	case errors.As(err, &bad):
		return &Trouble{"发信服务器的证书不对"}
	}
	return &Trouble{"和发信服务器没说通，看看地址和端口"}
}
