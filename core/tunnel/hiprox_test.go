package tunnel

import (
	C "github.com/metacubex/mihomo/constant"
	"net/netip"
	"testing"
)

func TestHiProxMapping(t *testing.T) {
	s := newPacketSender().(*packetSender)
	defer s.Close()
	ip := netip.MustParseAddr("2001:db8::2")
	src := &C.Metadata{DstIP: ip}
	dst := &C.Metadata{DstIP: netip.MustParseAddr("192.0.2.1")}
	s.AddMapping(src, dst)
	if s.originToTarget[packetKey(src)] != dst.DstIP || s.RestoreReadFrom(dst.DstIP) != ip {
		t.Fatal("NAT roundtrip")
	}
	if packetKey(src) == packetKey(&C.Metadata{Host: ip.String()}) {
		t.Fatal("literal IP collided with hostname")
	}
}

var keySink destinationKey
var textSink string

func BenchmarkHiProxDatagramKey(b *testing.B) {
	m := &C.Metadata{DstIP: netip.MustParseAddr("2001:db8::1")}
	b.Run("upstream", func(b *testing.B) {
		for i := 0; i < b.N; i++ {
			textSink = m.String()
		}
	})
	b.Run("hiprox", func(b *testing.B) {
		for i := 0; i < b.N; i++ {
			keySink = packetKey(m)
		}
	})
}
