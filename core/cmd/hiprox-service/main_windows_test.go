//go:build windows

package main

import (
	"encoding/json"
	"strings"
	"testing"
)

func TestHiProxServiceRequest(t *testing.T) {
	r := request{Port: 17010, Dns: 17011, Password: strings.Repeat("a", 48), Stack: "mixed", Mtu: 1500, Timeout: 30}
	data, err := config(r)
	if err != nil {
		t.Fatal(err)
	}
	var cfg dict
	if json.Unmarshal(data, &cfg) != nil || cfg["external-controller"] != nil || cfg["allow-lan"] != false || cfg["tun"].(dict)["device"] != "HiProx TUN" {
		t.Fatal("service controls")
	}
	proxy := cfg["proxies"].([]any)[0].(dict)
	if proxy["server"] != "127.0.0.1" || proxy["type"] != "socks5" {
		t.Fatal("untrusted upstream")
	}
	for _, edit := range []func(*request){
		func(v *request) { v.Port = 0 }, func(v *request) { v.Dns = v.Port }, func(v *request) { v.Port = 65536 },
		func(v *request) { v.Password = "" }, func(v *request) { v.Stack = "other" }, func(v *request) { v.Mtu = -1 }, func(v *request) { v.Timeout = -5 },
	} {
		v := r
		edit(&v)
		if _, err := config(v); err == nil {
			t.Fatal("invalid parameter accepted")
		}
	}
}
