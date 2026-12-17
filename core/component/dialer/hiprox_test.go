package dialer

import (
	"context"
	"net"
	"net/netip"
	"testing"
	"time"
)

func TestHiProxCancelLoser(t *testing.T) {
	started, stopped := make(chan struct{}), make(chan struct{})
	a, b := net.Pipe()
	defer b.Close()
	attempt := func(ctx context.Context, _ string, ips []netip.Addr, _ string, _ option) (net.Conn, error) {
		if ips[0].Is6() {
			close(started)
			<-ctx.Done()
			close(stopped)
			return nil, ctx.Err()
		}
		<-started
		return a, nil
	}
	c, err := dualStackDialContext(context.Background(), attempt, "tcp", []netip.Addr{netip.MustParseAddr("192.0.2.1"), netip.MustParseAddr("2001:db8::1")}, "443", option{prefer: 4})
	if err != nil || c != a {
		t.Fatal(err)
	}
	defer c.Close()
	select {
	case <-stopped:
	case <-time.After(time.Second):
		t.Fatal("remaining dial not cancelled")
	}
}
func TestHiProxLateFallback(t *testing.T) {
	a, b := net.Pipe()
	defer b.Close()
	attempt := func(ctx context.Context, _ string, ips []netip.Addr, _ string, _ option) (net.Conn, error) {
		if ips[0].Is6() {
			<-ctx.Done()
			return nil, ctx.Err()
		}
		time.Sleep(dualStackFallbackTimeout + 30*time.Millisecond)
		return a, nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), 510*time.Millisecond)
	defer cancel()
	c, err := dualStackDialContext(ctx, attempt, "tcp", []netip.Addr{netip.MustParseAddr("192.0.2.1"), netip.MustParseAddr("2001:db8::1")}, "443", option{prefer: 6})
	if err != nil || c != a || ctx.Err() != nil {
		t.Fatal("fallback waited an extra tick", err)
	}
	c.Close()
}
