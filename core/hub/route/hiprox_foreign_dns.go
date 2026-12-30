package route

import (
	"context"
	"crypto/tls"
	"net"
	"net/netip"
	"strings"
	"time"

	"github.com/metacubex/chi/render"
	"github.com/metacubex/http"
	"github.com/metacubex/mihomo/component/resolver"
	C "github.com/metacubex/mihomo/constant"
	coredns "github.com/metacubex/mihomo/dns"
	"github.com/metacubex/mihomo/tunnel"
	"github.com/miekg/dns"
)

func probeTUNDNS(w http.ResponseWriter, r *http.Request) {
	var host string
	switch r.URL.Query().Get("group") {
	case "0":
		host = "www.baidu.com"
	case "1":
		host = "github.com"
	case "2":
		host = "www.microsoft.com"
	default:
		render.Status(r, http.StatusBadRequest)
		render.JSON(w, r, newError("invalid DNS probe group"))
		return
	}
	probeSmartDNS(w, r, host, "")
}

func probeSmartDNS(w http.ResponseWriter, r *http.Request, host, group string) {
	active, ok := resolver.DefaultResolver.(interface {
		ProbeNameServer(context.Context, coredns.NameServer, *dns.Msg) (*dns.Msg, error)
	})
	var proxy C.Proxy
	if group != "" {
		proxy = tunnel.Proxies()[group]
	}
	if !ok || (group != "" && proxy == nil) {
		render.Status(r, http.StatusServiceUnavailable)
		render.JSON(w, r, newError("DNS probe requires an active HiProx Core"))
		return
	}

	server := r.URL.Query().Get("server")
	if len(server) == 0 || len(server) > 512 || strings.Contains(server, "#") {
		render.Status(r, http.StatusBadRequest)
		render.JSON(w, r, newError("invalid DNS probe server"))
		return
	}
	if group != "" {
		server += "#" + group
	}
	servers, err := coredns.ParseNameServer([]string{server})
	if err != nil || len(servers) != 1 || servers[0].ProxyName != group ||
		!supportedProbeDNS(servers[0].Net) ||
		(servers[0].Net == "https" && !strings.HasPrefix(server, "https://")) {
		render.Status(r, http.StatusBadRequest)
		render.JSON(w, r, newError("invalid DNS probe server"))
		return
	}

	ctx, cancel := context.WithTimeout(r.Context(), 5500*time.Millisecond)
	defer cancel()
	query := new(dns.Msg).SetQuestion(dns.Fqdn(host), dns.TypeA)
	start := time.Now()
	reply, err := active.ProbeNameServer(ctx, servers[0], query)
	if err != nil {
		render.Status(r, http.StatusBadGateway)
		render.JSON(w, r, newError("DNS resolution failed: "+err.Error()))
		return
	}
	resolveMS := elapsedMS(start)
	address := probePublicAnswer(reply)
	if !address.IsValid() {
		render.Status(r, http.StatusBadGateway)
		render.JSON(w, r, newError("DNS returned no public IPv4 address"))
		return
	}

	start = time.Now()
	transport := tunnel.NewDNSDialer(nil, proxy, group)
	conn, err := transport.DialContext(ctx, "tcp", net.JoinHostPort(address.String(), "443"))
	if err == nil {
		defer conn.Close()
		err = tls.Client(conn, &tls.Config{ServerName: host}).HandshakeContext(ctx)
	}
	if err != nil {
		render.Status(r, http.StatusBadGateway)
		render.JSON(w, r, newError("HTTPS verification failed: "+err.Error()))
		return
	}
	render.JSON(w, r, render.M{"resolve_ms": resolveMS, "connect_ms": elapsedMS(start)})
}

func elapsedMS(start time.Time) int64 {
	if ms := time.Since(start).Milliseconds(); ms > 0 {
		return ms
	}
	return 1
}

func supportedProbeDNS(transport string) bool {
	switch transport {
	case "", "tcp", "tls", "https":
		return true
	default:
		return false
	}
}

func probePublicAnswer(msg *dns.Msg) netip.Addr {
	if msg == nil || msg.Rcode != dns.RcodeSuccess {
		return netip.Addr{}
	}
	for _, answer := range msg.Answer {
		a, ok := answer.(*dns.A)
		if !ok {
			continue
		}
		address, ok := netip.AddrFromSlice(a.A)
		if !ok {
			continue
		}
		address = address.Unmap()
		if !address.Is4() || !address.IsGlobalUnicast() || address.IsPrivate() {
			continue
		}
		ip := address.As4()
		if ip[0] == 0 || ip[0] >= 224 || (ip[0] == 100 && ip[1]&0xc0 == 64) ||
			(ip[0] == 198 && (ip[1] == 18 || ip[1] == 19)) {
			continue
		}
		return address
	}
	return netip.Addr{}
}
