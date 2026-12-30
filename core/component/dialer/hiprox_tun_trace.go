package dialer

import (
	"context"
	"errors"
	"fmt"
	"os"
	"syscall"
	"time"
)

type tunTraceKey struct{}

// WithTunDNSTrace marks the sockets opened on behalf of a TUN DNS verification.
func WithTunDNSTrace(ctx context.Context, id string) context.Context {
	return context.WithValue(ctx, tunTraceKey{}, id)
}

func TunDNSTraceID(ctx context.Context) string {
	id, _ := ctx.Value(tunTraceKey{}).(string)
	return id
}

func traceSocket(id, action, network, target, iface string, err error) {
	var errno syscall.Errno
	errors.As(err, &errno)
	fmt.Fprintf(os.Stderr, "HIPROX_TUN_DNS time=%s trace=%s action=%s network=%s target=%q interface=%q errno=%d error=%q\n",
		time.Now().UTC().Format(time.RFC3339Nano), id, action, network, target, iface, errno, fmt.Sprint(err))
}
