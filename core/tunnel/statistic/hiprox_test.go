package statistic

import (
	"strconv"
	"testing"
)

type sampleFlow struct {
	Tracker
	id string
}

func (c sampleFlow) ID() string         { return c.id }
func (c sampleFlow) Info() *TrackerInfo { return new(TrackerInfo) }
func TestHiProxCount(t *testing.T) {
	m := new(Manager)
	a := sampleFlow{id: "a"}
	m.Join(a)
	m.Join(a)
	if m.ConnectionCount() != 1 {
		t.Fatal("duplicate count")
	}
	m.Leave(a)
	m.Leave(a)
	if m.ConnectionCount() != 0 {
		t.Fatal("stale count")
	}
}
func BenchmarkHiProxCount(b *testing.B) {
	m := new(Manager)
	for i := 0; i < 500; i++ {
		m.Join(sampleFlow{id: strconv.Itoa(i)})
	}
	b.Run("summary", func(b *testing.B) {
		for i := 0; i < b.N; i++ {
			if m.ConnectionCount() != 500 {
				b.Fatal()
			}
		}
	})
	b.Run("snapshot", func(b *testing.B) {
		for i := 0; i < b.N; i++ {
			if len(m.Snapshot().Connections) != 500 {
				b.Fatal()
			}
		}
	})
}
