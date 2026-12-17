package outbound

import (
	"context"
	"errors"
	"github.com/metacubex/quic-go"
	"net"
	"testing"
)

func TestHiProxHY2(t *testing.T) {
	for _, tc := range []struct {
		err   error
		calls int
	}{{&quic.IdleTimeoutError{}, 2}, {&quic.StatelessResetError{}, 2}, {&quic.StreamLimitReachedError{}, 2}, {errors.New("auth"), 1}, {nil, 1}} {
		n := 0
		_, err := openHY2(context.Background(), func() (net.Conn, error) { n++; return nil, tc.err })
		if n != tc.calls || err != tc.err {
			t.Fatal(n, err)
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	n := 0
	openHY2(ctx, func() (net.Conn, error) { n++; cancel(); return nil, &quic.IdleTimeoutError{} })
	if n != 1 {
		t.Fatal(n)
	}
}
