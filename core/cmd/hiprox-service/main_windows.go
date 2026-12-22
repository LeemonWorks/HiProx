//go:build windows

// HiProx TUN broker. No user-supplied executable, configuration file or API.
package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/svc"
	"golang.org/x/sys/windows/svc/mgr"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"
	"unsafe"
)

const name = "HiProxTun"
const pipeName = "\\\\.\\pipe\\HiProx.Tun.1"
const binary = "HiProxService.exe"

var coreHash string

type binding struct{ SID, App, Hash string }
type request struct {
	Port, Dns, Mtu, Timeout int
	Stack, Password         string
	IPv6                    bool
}
type dict = map[string]any

var invalid = errors.New("invalid service input")

func config(r request) ([]byte, error) {
	key, err := hex.DecodeString(r.Password)
	if err != nil || len(key) != 24 || r.Port < 1024 || r.Port > 65535 || r.Dns < 1024 || r.Dns > 65535 || r.Port == r.Dns ||
		(r.Stack != "mixed" && r.Stack != "system" && r.Stack != "gvisor") || r.Mtu < 0 || r.Mtu > 65535 || r.Mtu > 0 && r.Mtu < 576 || r.Timeout < 0 || r.Timeout > 86400 {
		return nil, invalid
	}
	tun := dict{"enable": true, "device": "HiProx TUN", "stack": r.Stack, "auto-route": true, "auto-detect-interface": true, "strict-route": true, "dns-hijack": []string{"any:53", "tcp://any:53"}}
	if r.Mtu != 0 {
		tun["mtu"] = r.Mtu
	}
	if r.Timeout != 0 {
		tun["udp-timeout"] = r.Timeout
	}
	return json.Marshal(dict{"ipv6": r.IPv6, "log-level": "error", "tun": tun, "mode": "rule", "allow-lan": false,
		"dns":     dict{"enable": true, "ipv6": r.IPv6, "enhanced-mode": "fake-ip", "fake-ip-range": "198.18.0.1/16", "fake-ip-filter": []string{"+.local", "+.lan", "+.home.arpa", "localhost"}, "nameserver": []string{fmt.Sprintf("tcp://127.0.0.1:%d", r.Dns)}},
		"proxies": []dict{{"name": "USER", "type": "socks5", "server": "127.0.0.1", "port": r.Port, "username": "tun", "password": r.Password, "udp": true}},
		"rules":   []string{"MATCH,USER"}})
}
func hash(data []byte) string { return fmt.Sprintf("%X", sha256.Sum256(data)) }
func identify(pid uint32) (b binding, err error) {
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, pid)
	if err != nil {
		return
	}
	defer windows.CloseHandle(h)
	var token windows.Token
	if err = windows.OpenProcessToken(h, windows.TOKEN_QUERY, &token); err != nil {
		return
	}
	defer token.Close()
	u, err := token.GetTokenUser()
	if err != nil {
		return
	}
	b.SID = u.User.Sid.String()
	path := make([]uint16, 32768)
	n := uint32(len(path))
	if err = windows.QueryFullProcessImageName(h, 0, &path[0], &n); err != nil {
		return
	}
	b.App = windows.UTF16ToString(path[:n])
	if !strings.EqualFold(filepath.Base(b.App), "HiProx.exe") || strings.HasPrefix(b.App, "\\\\") {
		return b, invalid
	}
	f, err := os.Open(b.App)
	if err != nil {
		return
	}
	defer f.Close()
	digest := sha256.New()
	_, err = io.Copy(digest, io.LimitReader(f, 512<<20))
	b.Hash = fmt.Sprintf("%X", digest.Sum(nil))
	return
}
func stop(s *mgr.Service) error {
	st, err := s.Query()
	if err != nil {
		return err
	}
	if st.State == svc.Stopped {
		return nil
	}
	if _, err = s.Control(svc.Stop); err != nil {
		return err
	}
	for i := 0; i < 100; i++ {
		time.Sleep(100 * time.Millisecond)
		st, err = s.Query()
		if err != nil {
			return err
		}
		if st.State == svc.Stopped {
			return nil
		}
	}
	return errors.New("service busy")
}
func manage(remove bool, pid uint32) error {
	if !windows.GetCurrentProcessToken().IsElevated() {
		return invalid
	}
	root, err := windows.KnownFolderPath(windows.FOLDERID_ProgramFiles, 0)
	if err != nil {
		return err
	}
	dir := filepath.Join(root, "HiProxTun")
	exe := filepath.Join(dir, binary)
	self, err := os.Executable()
	if err != nil {
		return err
	}
	meta := filepath.Join(dir, "owner.json")
	core := filepath.Join(dir, "mihomo.exe")
	m, err := mgr.Connect()
	if err != nil {
		return err
	}
	defer m.Disconnect()
	s, err := m.OpenService(name)
	if err != nil && !errors.Is(err, windows.ERROR_SERVICE_DOES_NOT_EXIST) {
		return err
	}
	if s != nil {
		defer s.Close()
		c, e := s.Config()
		if e != nil {
			return e
		}
		if !strings.EqualFold(strings.Trim(c.BinaryPathName, "\""), exe) {
			return invalid
		}
	}
	if info, e := os.Lstat(dir); e == nil {
		if !info.IsDir() || info.Mode()&os.ModeSymlink != 0 {
			return invalid
		}
		attrs, e := windows.GetFileAttributes(windows.StringToUTF16Ptr(dir))
		if e != nil || attrs&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
			return invalid
		}
	} else if !os.IsNotExist(e) {
		return e
	} else if !remove {
		if e = os.Mkdir(dir, 0700); e != nil {
			return e
		}
	}
	if remove {
		if s != nil {
			if err = stop(s); err != nil {
				return err
			}
			if err = s.Delete(); err != nil {
				return err
			}
		}
		for _, p := range []string{meta, core, exe, filepath.Join(dir, "cache.db")} {
			if err = os.Remove(p); err != nil && !os.IsNotExist(err) {
				return err
			}
		}
		return nil
	}
	b, err := identify(pid)
	if err != nil || !strings.EqualFold(filepath.Dir(b.App), filepath.Dir(self)) {
		return invalid
	}
	data, err := os.ReadFile(filepath.Join(filepath.Dir(self), "mihomo.exe"))
	if err != nil || hash(data) != coreHash {
		return invalid
	}
	me, err := os.ReadFile(self)
	if err != nil {
		return err
	}
	if s != nil {
		if err = stop(s); err != nil {
			return err
		}
	}
	record, _ := json.Marshal(b)
	for _, x := range []struct {
		path string
		body []byte
	}{{core, data}, {exe, me}, {meta, record}} {
		tmp, e := os.CreateTemp(dir, "stage-")
		if e != nil {
			return e
		}
		defer os.Remove(tmp.Name())
		_, e = tmp.Write(x.body)
		closeErr := tmp.Close()
		if e != nil {
			return e
		}
		if closeErr != nil {
			return closeErr
		}
		if e = os.Rename(tmp.Name(), x.path); e != nil {
			return e
		}
	}
	if s == nil {
		s, err = m.CreateService(name, exe, mgr.Config{StartType: mgr.StartAutomatic, DisplayName: "HiProx TUN", Description: "HiProx virtual network adapter"})
		if err != nil {
			return err
		}
		defer s.Close()
	}
	return s.Start()
}
func bridge(dir string, body []byte, pipe *os.File, quit <-chan struct{}) error {
	core := filepath.Join(dir, "mihomo.exe")
	raw, err := os.ReadFile(core)
	if err != nil || hash(raw) != coreHash {
		return invalid
	}
	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return err
	}
	defer windows.CloseHandle(job)
	var info windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	info.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err = windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation, uintptr(unsafe.Pointer(&info)), uint32(unsafe.Sizeof(info))); err != nil {
		return err
	}
	cmd := exec.Command(core, "-d", dir, "-f", "-")
	cmd.Dir = dir
	cmd.Env = []string{"SystemRoot=" + os.Getenv("SystemRoot"), "TEMP=" + dir, "TMP=" + dir, "USERPROFILE=" + dir}
	stdin, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	defer stdin.Close()
	if err = cmd.Start(); err != nil {
		return err
	}
	done := make(chan struct{})
	go func() { cmd.Wait(); close(done) }()
	defer func() { cmd.Process.Kill(); <-done }()
	process, err := windows.OpenProcess(windows.PROCESS_SET_QUOTA|windows.PROCESS_TERMINATE, false, uint32(cmd.Process.Pid))
	if err != nil {
		return err
	}
	err = windows.AssignProcessToJobObject(job, process)
	windows.CloseHandle(process)
	if err != nil {
		return err
	}
	if _, err = stdin.Write(body); err != nil {
		return err
	}
	stdin.Close()
	if _, err = pipe.Write([]byte{1}); err != nil {
		return err
	}
	disconnected := make(chan struct{})
	go func() { var b [1]byte; pipe.Read(b[:]); close(disconnected) }()
	select {
	case <-quit:
	case <-done:
	case <-disconnected:
	}
	return nil
}
func session(pipe *os.File, b binding, dir string, quit <-chan struct{}) {
	defer pipe.Close()
	defer windows.DisconnectNamedPipe(windows.Handle(pipe.Fd()))
	h := windows.Handle(pipe.Fd())
	if err := windows.ConnectNamedPipe(h, nil); err != nil && err != windows.ERROR_PIPE_CONNECTED {
		return
	}
	var pid uint32
	if windows.GetNamedPipeClientProcessId(h, &pid) != nil {
		return
	}
	client, err := identify(pid)
	if err != nil || client != b {
		return
	}
	var r request
	if json.NewDecoder(io.LimitReader(pipe, 1024)).Decode(&r) != nil {
		return
	}
	body, err := config(r)
	if err != nil {
		return
	}
	bridge(dir, body, pipe, quit)
}

type broker struct{}

func (broker) Execute(args []string, requests <-chan svc.ChangeRequest, status chan<- svc.Status) (bool, uint32) {
	status <- svc.Status{State: svc.StartPending}
	self, _ := os.Executable()
	dir := filepath.Dir(self)
	raw, err := os.ReadFile(filepath.Join(dir, "owner.json"))
	var b binding
	if err != nil || json.Unmarshal(raw, &b) != nil {
		return false, 13
	}
	sd, err := windows.SecurityDescriptorFromString("D:P(A;;GA;;;SY)(A;;GRGW;;;" + b.SID + ")")
	if err != nil {
		return false, 5
	}
	quit := make(chan struct{})
	defer close(quit)
	running := svc.Status{State: svc.Running, Accepts: svc.AcceptStop | svc.AcceptShutdown}
	status <- running
	for {
		h, e := windows.CreateNamedPipe(windows.StringToUTF16Ptr(pipeName), windows.PIPE_ACCESS_DUPLEX|windows.FILE_FLAG_FIRST_PIPE_INSTANCE, windows.PIPE_REJECT_REMOTE_CLIENTS, 1, 1024, 1024, 1000, &windows.SecurityAttributes{Length: uint32(unsafe.Sizeof(windows.SecurityAttributes{})), SecurityDescriptor: sd})
		if e != nil {
			return false, 5
		}
		done := make(chan struct{})
		go func() { session(os.NewFile(uintptr(h), "tun"), b, dir, quit); close(done) }()
		next := false
		for !next {
			select {
			case r := <-requests:
				if r.Cmd == svc.Stop || r.Cmd == svc.Shutdown {
					status <- svc.Status{State: svc.StopPending}
					return false, 0
				}
				if r.Cmd == svc.Interrogate {
					status <- running
				}
			case <-done:
				next = true
			}
		}
	}
}
func main() {
	if len(os.Args) == 1 {
		if svc.Run(name, broker{}) != nil {
			os.Exit(1)
		}
		return
	}
	if len(os.Args) == 2 && os.Args[1] == "remove" {
		if manage(true, 0) != nil {
			os.Exit(2)
		}
		return
	}
	if len(os.Args) == 3 && os.Args[1] == "install" {
		pid, e := strconv.ParseUint(os.Args[2], 10, 32)
		if e == nil && manage(false, uint32(pid)) == nil {
			return
		}
	}
	os.Exit(3)
}
