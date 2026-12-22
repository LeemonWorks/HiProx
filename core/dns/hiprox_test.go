package dns

import (
	"context"
	D "github.com/miekg/dns"
	"sync/atomic"
	"testing"
	"time"
)

type delayedRefresh struct {
	calls   atomic.Int32
	release chan struct{}
	stored  chan struct{}
}

func (c *delayedRefresh) GetWithExpire(_ string) (*D.Msg, time.Time, bool) {
	return new(D.Msg), time.Now().Add(-time.Minute), true
}
func (c *delayedRefresh) SetWithExpire(_ string, _ *D.Msg, _ time.Time) {
	select {
	case c.stored <- struct{}{}:
	default:
	}
}
func (*delayedRefresh) Clear()           {}
func (*delayedRefresh) Address() string  { return "fixture" }
func (*delayedRefresh) ResetConnection() {}
func (c *delayedRefresh) ExchangeContext(ctx context.Context, m *D.Msg) (*D.Msg, error) {
	c.calls.Add(1)
	select {
	case <-ctx.Done():
		return nil, ctx.Err()
	case <-c.release:
	}
	ans := new(D.Msg).SetReply(m)
	ans.Answer = []D.RR{&D.TXT{Hdr: D.RR_Header{Name: "fixture.invalid.", Rrtype: D.TypeTXT, Class: D.ClassINET, Ttl: 60}, Txt: []string{"ok"}}}
	return ans, nil
}
func TestHiProxFreshBypassesStaleResponse(t *testing.T) {
	c := &delayedRefresh{release: make(chan struct{}), stored: make(chan struct{}, 1)}
	close(c.release)
	r := &Resolver{main: []dnsClient{c}, cache: c}
	m := new(D.Msg).SetQuestion("fixture.invalid.", D.TypeTXT)
	answer, err := r.ExchangeFresh(context.Background(), m)
	if err != nil || len(answer.Answer) != 1 || c.calls.Load() != 1 {
		t.Fatalf("fresh query used cached answer: %v", err)
	}
	if _, err := r.ExchangeFresh(context.Background(), new(D.Msg)); err == nil {
		t.Fatal("accepted empty question")
	}
}

func TestHiProxStaleBurst(t *testing.T) {
	c := &delayedRefresh{release: make(chan struct{}), stored: make(chan struct{}, 1)}
	r := &Resolver{main: []dnsClient{c}, cache: c}
	m := new(D.Msg).SetQuestion("fixture.invalid.", D.TypeTXT)
	for i := 0; i < 128; i++ {
		if _, err := r.ExchangeContext(context.Background(), m); err != nil {
			t.Fatal(err)
		}
	}
	close(c.release)
	select {
	case <-c.stored:
	case <-time.After(2 * time.Second):
		t.Fatal("did not refresh")
	}
	if c.calls.Load() != 1 {
		t.Fatalf("upstream requests %d", c.calls.Load())
	}
}
