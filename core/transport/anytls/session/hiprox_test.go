package session

import (
	"context"
	"errors"
	"io"
	"math"
	"net"
	"testing"
	"time"
)

func TestHiProxStaleSession(t *testing.T) {
	for _, cancelled := range []bool{false, true} {
		ctx, cancel := context.WithCancel(context.Background())
		calls := 0
		sentinel := errors.New("fresh dial")
		c := NewClient(ctx, func(context.Context) (net.Conn, error) { calls++; return nil, sentinel }, nil, "", 0, 0, 0, false)
		a, b := net.Pipe()
		stale := NewClientSession(a, nil, "")
		stale.Close()
		b.Close()
		c.idleSession.Insert(math.MaxUint64, stale)
		req, stop := context.WithCancel(ctx)
		if cancelled {
			stop()
		}
		_, err := c.CreateStream(req)
		stop()
		c.Close()
		cancel()
		if cancelled {
			if calls != 0 || !errors.Is(err, io.ErrClosedPipe) {
				t.Fatal(calls, err)
			}
		} else if calls != 1 || !errors.Is(err, sentinel) {
			t.Fatal(calls, err)
		}
	}
}

func TestHiProxDelayedAck(t *testing.T) {
	a, b := net.Pipe()
	defer b.Close()
	s := NewClientSession(a, nil, "")
	defer s.Close()
	go s.recvLoop()
	s.watchOpen(2)
	time.Sleep(3500 * time.Millisecond)
	// A second frame forces the receiver to finish processing SYNACK first.
	b.SetWriteDeadline(time.Now().Add(2 * time.Second))
	if _, err := b.Write([]byte{cmdSYNACK, 0, 0, 0, 2, 0, 0, cmdWaste, 0, 0, 0, 0, 0, 0}); err != nil {
		t.Fatal(err)
	}
	s.synDoneLock.Lock()
	defer s.synDoneLock.Unlock()
	if s.IsClosed() || s.synTimer != nil || s.ackBudget != 8*time.Second {
		t.Fatal("delayed ack was not accepted")
	}
}

func TestHiProxAck(t *testing.T) {
	a, b := net.Pipe()
	defer b.Close()
	s := NewClientSession(a, nil, "")
	defer s.Close()
	s.watchOpen(2)
	s.watchOpen(3)
	s.confirmOpen(2)
	if s.synTimer == nil || s.ackBudget != 6*time.Second {
		t.Fatal("stale ack")
	}
	s.synStart = time.Now().Add(-4 * time.Second)
	s.confirmOpen(3)
	if s.synTimer != nil || s.ackBudget != 8*time.Second {
		t.Fatal("slow ack")
	}
	for i := uint32(4); i < 14; i++ {
		s.watchOpen(i)
		s.confirmOpen(i)
	}
	if s.ackBudget != 3*time.Second {
		t.Fatal("decay")
	}
}

func TestHiProxStreamCloseOnce(t *testing.T) {
	a, b := net.Pipe()
	defer b.Close()
	s := NewClientSession(a, nil, "")
	defer s.Close()
	s.buffering = true
	calls := 0
	st, err := s.openStream(func(owner *Session) {
		if owner != s {
			t.Error("owner")
		}
		calls++
	})
	if err != nil {
		t.Fatal(err)
	}
	st.closeLocally()
	st.Close()
	s.Close()
	if calls != 1 {
		t.Fatalf("close calls %d", calls)
	}
}
