package route

import (
	"context"
	"encoding/hex"
	"math"

	"github.com/metacubex/mihomo/component/dialer"
	"github.com/metacubex/mihomo/component/resolver"

	"github.com/metacubex/chi"
	"github.com/metacubex/chi/render"
	"github.com/metacubex/http"
	"github.com/miekg/dns"
	"github.com/samber/lo"
)

func dnsRouter() http.Handler {
	r := chi.NewRouter()
	r.Get("/query", queryDNS)
	return r
}

func queryDNS(w http.ResponseWriter, r *http.Request) {
	selected := resolver.DefaultResolver
	scope := r.URL.Query().Get("hiprox-resolver")
	switch scope {
	case "foreign-probe":
		probeSmartDNS(w, r, "github.com", "HiProx-Session")
		return
	case "windows-foreign-probe":
		probeSmartDNS(w, r, "github.com", "MAIN")
		return
	case "tun-probe":
		probeTUNDNS(w, r)
		return
	}
	switch scope {
	case "", "default":
	case "direct":
		selected = resolver.DirectHostResolver
	case "node":
		selected = resolver.ProxyServerHostResolver
	default:
		render.Status(r, http.StatusBadRequest)
		render.JSON(w, r, newError("unknown resolver"))
		return
	}
	if selected == nil || resolver.DefaultResolver == nil {
		render.Status(r, http.StatusInternalServerError)
		render.JSON(w, r, newError("DNS section is disabled"))
		return
	}

	name := r.URL.Query().Get("name")
	qTypeStr, _ := lo.Coalesce(r.URL.Query().Get("type"), "A")

	qType, exist := dns.StringToType[qTypeStr]
	if !exist {
		render.Status(r, http.StatusBadRequest)
		render.JSON(w, r, newError("invalid query type"))
		return
	}

	ctx, cancel := context.WithTimeout(context.Background(), resolver.DefaultDNSTimeout)
	defer cancel()

	msg := dns.Msg{}
	msg.SetQuestion(dns.Fqdn(name), qType)
	var resp *dns.Msg
	var err error
	fresh := scope != "" && r.URL.Query().Get("fresh") == "1"
	if trace := r.URL.Query().Get("hiprox-tun-trace"); scope == "node" && fresh && len(trace) == 32 {
		if _, err := hex.DecodeString(trace); err == nil {
			ctx = dialer.WithTunDNSTrace(ctx, trace)
		}
	}
	if fresh {
		live, ok := selected.(interface {
			ExchangeFresh(context.Context, *dns.Msg) (*dns.Msg, error)
		})
		if !ok {
			render.Status(r, http.StatusServiceUnavailable)
			render.JSON(w, r, newError("fresh DNS check unavailable"))
			return
		}
		resp, err = live.ExchangeFresh(ctx, &msg)
	} else {
		resp, err = selected.ExchangeContext(ctx, &msg)
	}
	if err != nil {
		render.Status(r, http.StatusInternalServerError)
		render.JSON(w, r, newError(err.Error()))
		return
	}

	responseData := render.M{
		"Status":   resp.Rcode,
		"Question": resp.Question,
		"TC":       resp.Truncated,
		"RD":       resp.RecursionDesired,
		"RA":       resp.RecursionAvailable,
		"AD":       resp.AuthenticatedData,
		"CD":       resp.CheckingDisabled,
	}

	rr2Json := func(rr dns.RR, _ int) render.M {
		header := rr.Header()
		return render.M{
			"name": header.Name,
			"type": header.Rrtype,
			"TTL":  header.Ttl,
			"data": lo.Substring(rr.String(), len(header.String()), math.MaxUint),
		}
	}

	if scope != "" {
		responseData["resolver"] = scope
		responseData["fresh"] = fresh
	}
	if len(resp.Answer) > 0 {
		responseData["Answer"] = lo.Map(resp.Answer, rr2Json)
	}
	if len(resp.Ns) > 0 {
		responseData["Authority"] = lo.Map(resp.Ns, rr2Json)
	}
	if len(resp.Extra) > 0 {
		responseData["Additional"] = lo.Map(resp.Extra, rr2Json)
	}

	render.JSON(w, r, responseData)
}
