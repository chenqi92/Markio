package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/signal"
	"path/filepath"
	"strings"
	"syscall"

	"github.com/chenqi92/Markio/server/internal/backup"
)

// passphraseName 是放口令的环境变量。口令不能写在命令后面，别人列一下进程就看到了。
const passphraseName = "MARKIO_PASSPHRASE"

// parse 认写法，和备份的文件名谁先谁后都行。
func parse(flags *flag.FlagSet, args []string) (string, error) {
	file := ""
	for {
		_ = flags.Parse(args)
		if flags.NArg() == 0 {
			break
		}
		if file != "" {
			return "", fmt.Errorf("一次只能说一份备份，多了 %q", flags.Arg(0))
		}
		file, args = flags.Arg(0), flags.Args()[1:]
	}
	if file == "" {
		return "", errors.New("还要说是哪一份备份")
	}
	return file, nil
}

func passphrase(from string) (string, error) {
	if from == "" {
		return os.Getenv(passphraseName), nil
	}
	data, err := os.ReadFile(from)
	if err != nil {
		return "", fmt.Errorf("口令读不出来：%w", err)
	}
	return strings.TrimRight(string(data), "\r\n"), nil
}

// describe 说一份备份里有什么，缺了的也说。
func describe(to io.Writer, it backup.Summary) {
	fmt.Fprintf(to, "%s 备份的，文档库 %d 个文件，服务端自己的 %d 个\n", it.Made.Local().Format("2006-01-02 15:04"), it.Docs, it.Data)
	for _, one := range it.Missed {
		fmt.Fprintf(to, "备份时没读到    %s\n", one)
	}
	for _, one := range it.Moving {
		fmt.Fprintf(to, "备份时正在改    %s\n", one)
	}
	if it.Torn > 0 {
		fmt.Fprintf(to, "公开的内容里有 %d 份备份以前就坏了，放回去以后重新更新那几本就好\n", it.Torn)
	}
}

func interruptible() (context.Context, context.CancelFunc) {
	return signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
}

func verify(args []string, out io.Writer) error {
	flags := flag.NewFlagSet("verify", flag.ExitOnError)
	secret := flags.String("passphrase-file", "", "口令写在哪个文件里，不写就看 "+passphraseName)
	file, err := parse(flags, args)
	if err != nil {
		return err
	}
	words, err := passphrase(*secret)
	if err != nil {
		return err
	}
	ctx, stop := interruptible()
	defer stop()
	it, err := backup.Verify(ctx, file, words)
	if err != nil {
		return fmt.Errorf("这一份不能用：%w", err)
	}
	fmt.Fprintln(out, "是好的")
	describe(out, it)
	switch {
	case !it.IsSealed:
		fmt.Fprintln(out, "里面没有密码和密钥")
	case words == "":
		fmt.Fprintln(out, "锁着的密码和密钥没有试，要口令")
	default:
		fmt.Fprintln(out, "口令是对的")
	}
	return nil
}

func restore(args []string, out io.Writer) error {
	flags := flag.NewFlagSet("restore", flag.ExitOnError)
	docs := flags.String("docs", defaultDocs, "文档库放回到哪个文件夹")
	data := flags.String("data", defaultData, "服务端自己的东西放回到哪个文件夹")
	replace := flags.Bool("replace", false, "那里已经有东西时，把原来的挪到旁边再放")
	secret := flags.String("passphrase-file", "", "口令写在哪个文件里，不写就看 "+passphraseName)
	file, err := parse(flags, args)
	if err != nil {
		return err
	}
	for _, one := range [][2]string{{*docs, *data}, {*data, *docs}} {
		if inside, err := filepath.Rel(one[0], one[1]); err == nil && filepath.IsLocal(inside) {
			return errors.New("文档库和数据要放在两个分开的文件夹里")
		}
	}
	words, err := passphrase(*secret)
	if err != nil {
		return err
	}
	ctx, stop := interruptible()
	defer stop()
	it, err := backup.Restore(ctx, file, backup.Goal{Docs: *docs, Data: *data, Passphrase: words, Replace: *replace})
	if errors.Is(err, backup.ErrOccupied) {
		return fmt.Errorf("%w，什么都没有动。先停下服务端，要换掉就加上 -replace，原来的会挪到旁边", err)
	}
	if err != nil {
		return fmt.Errorf("没有放回去：%w", err)
	}
	fmt.Fprintln(out, "放回去了")
	describe(out, it.Summary)
	for _, one := range it.Moved {
		fmt.Fprintf(out, "原来的在        %s\n", one)
	}
	switch {
	case it.HasSecrets:
	case it.IsSealed:
		fmt.Fprintln(out, "锁着的密码和密钥没有放回去，要口令。起来以后会重新给一个设置码")
	default:
		fmt.Fprintln(out, "备份里没有密码和密钥，起来以后会重新给一个设置码，设备、访问码、模型和提醒要重新设")
	}
	return nil
}
