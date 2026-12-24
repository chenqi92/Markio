// markio-server 把自己的文档库变成网站：公开选中的文集，访客能搜索和提问，自己的设备也能同步到这里。
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/web"
)

func main() {
	log.SetFlags(log.LstdFlags)
	if err := start(os.Args[1:]); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

// start 看要做哪一件：不说就是把网站开起来。
func start(args []string) error {
	if len(args) > 0 {
		switch args[0] {
		case "verify":
			return verify(args[1:], os.Stdout)
		case "restore":
			return restore(args[1:], os.Stdout)
		}
	}
	return serve(args)
}

const (
	defaultDocs = "markio/文档"
	defaultData = "markio/数据"
)

func serve(args []string) error {
	flags := flag.NewFlagSet("markio-server", flag.ExitOnError)
	docs := flags.String("docs", defaultDocs, "文档库放在哪个文件夹")
	data := flags.String("data", defaultData, "服务端自己的东西放在哪个文件夹")
	listen := flags.String("listen", ":7420", "在哪个地址和端口等着")
	flags.Usage = func() {
		fmt.Fprint(flags.Output(), "markio-server [写法]              把网站开起来\nmarkio-server verify 备份.zip     查一份备份好没好\nmarkio-server restore 备份.zip    把备份放回去\n\n")
		flags.PrintDefaults()
	}
	_ = flags.Parse(args)
	if flags.NArg() > 0 {
		return fmt.Errorf("看不懂 %q，用 -h 看能写什么", flags.Arg(0))
	}
	inside, err := filepath.Rel(*docs, *data)
	if err == nil && filepath.IsLocal(inside) {
		return errors.New("数据文件夹不能放在文档库里面，不然会跟着同步到每台设备上")
	}
	library, err := shelf.OpenLibrary(*docs)
	if err != nil {
		return fmt.Errorf("文档库打不开：%w", err)
	}
	server, err := web.Open(library, *data)
	if err != nil {
		return fmt.Errorf("数据读不出来：%w", err)
	}
	listener, err := net.Listen("tcp", *listen)
	if err != nil {
		return fmt.Errorf("端口用不了：%w", err)
	}
	_, port, _ := net.SplitHostPort(listener.Addr().String())
	address := "http://localhost:" + port
	fmt.Println("网站    " + address + "/")
	fmt.Println("管理    " + address + "/desk")
	if code := server.SetupCode(); code != "" {
		fmt.Println("设置码  " + code)
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	go server.Watch(ctx.Done())
	site := &http.Server{Handler: server.Handler(), ReadHeaderTimeout: 10 * time.Second, IdleTimeout: 2 * time.Minute}
	site.RegisterOnShutdown(server.Leave)
	done := make(chan error, 1)
	go func() { done <- site.Serve(listener) }()
	select {
	case err := <-done:
		return err
	case <-ctx.Done():
	}
	// 正在传的文件给一点时间传完。
	wait, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	return site.Shutdown(wait)
}
