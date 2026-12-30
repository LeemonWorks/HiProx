//go:build hiprox_macos

package main

import (
	"fmt"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"time"

	"golang.org/x/sys/unix"
)

// The socket is inside a private directory created by the desktop host.
// Only a local administrator service can hand us a kernel descriptor.
func init() {
	dir := os.Getenv("HIPROX_TUN_SESSION")
	if dir == "" {
		return
	}
	parent := os.Getppid()
	go func() {
		for range time.NewTicker(time.Second).C {
			if os.Getppid() != parent || parent == 1 {
				os.Exit(1)
			}
		}
	}()
	socket, err := net.ListenUnix("unix", &net.UnixAddr{Name: filepath.Join(dir, "tun"), Net: "unix"})
	if err != nil {
		os.Exit(1)
	}
	go func() {
		defer socket.Close()
		for {
			conn, err := socket.AcceptUnix()
			if err != nil {
				return
			}
			handleTunService(conn, dir)
			conn.Close()
		}
	}()
}

func handleTunService(conn *net.UnixConn, dir string) {
	raw, err := conn.SyscallConn()
	if err != nil {
		return
	}
	admin := false
	if raw.Control(func(fd uintptr) {
		cred, e := unix.GetsockoptXucred(int(fd), unix.SOL_LOCAL, unix.LOCAL_PEERCRED)
		admin = e == nil && cred.Uid == 0
	}) != nil || !admin {
		return
	}
	deadline := time.Now().Add(25 * time.Second)
	conn.SetDeadline(deadline)
	data := make([]byte, 16)
	control := make([]byte, unix.CmsgSpace(4))
	_, size, _, _, err := conn.ReadMsgUnix(data, control)
	if err != nil {
		return
	}
	msg, err := unix.ParseSocketControlMessage(control[:size])
	if err != nil || len(msg) != 1 {
		return
	}
	fds, err := unix.ParseUnixRights(&msg[0])
	if err != nil || len(fds) != 1 {
		return
	}
	fd := fds[0]
	unix.CloseOnExec(fd)
	// Once published, the Core listener owns the descriptor. On a failed
	// activation the desktop discards the entire candidate Core.
	temp := filepath.Join(dir, "pending")
	if err := os.WriteFile(temp, []byte(strconv.Itoa(fd)), 0600); err != nil {
		unix.Close(fd)
		return
	}
	if err := os.Rename(temp, filepath.Join(dir, "fd")); err != nil {
		unix.Close(fd)
		return
	}
	tunHandshakeEvent("fd-published", nil)
	for time.Now().Before(deadline) {
		if _, err := os.Stat(filepath.Join(dir, "ready")); err == nil {
			if _, err = conn.Write([]byte("R")); err != nil {
				tunHandshakeEvent("send-R-failed", err)
				return
			}
			tunHandshakeEvent("R-sent", nil)
			var ack [1]byte
			if _, err = conn.Read(ack[:]); err != nil {
				tunHandshakeEvent("receive-A-failed", err)
			} else if ack[0] != 'A' {
				tunHandshakeEvent("unexpected-ack", nil)
			} else {
				tunHandshakeEvent("A-received", nil)
				tunHandshakeEvent("write-active", os.WriteFile(filepath.Join(dir, "active"), []byte("1"), 0600))
			}
			return
		}
		time.Sleep(50 * time.Millisecond)
	}
	tunHandshakeEvent("ready-timeout", nil)
}

func tunHandshakeEvent(stage string, err error) {
	fmt.Fprintf(os.Stderr, "HIPROX_TUN_CORE time=%s stage=%s error=%q\n",
		time.Now().UTC().Format(time.RFC3339Nano), stage, fmt.Sprint(err))
}
