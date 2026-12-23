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
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run() error {
	docs := flag.String("docs", "markio/文档", "文档库放在哪个文件夹")
	data := flag.String("data", "markio/数据", "服务端自己的东西放在哪个文件夹")
	listen := flag.String("listen", ":7420", "在哪个地址和端口等着")
	flag.Parse()
	if flag.NArg() > 0 {
		return fmt.Errorf("看不懂 %q，用 -h 看能写什么", flag.Arg(0))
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
