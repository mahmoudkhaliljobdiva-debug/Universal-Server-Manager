package main

import (
	"context"
	"crypto/rand"
	"crypto/subtle"
	"embed"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"time"
)

//go:embed index.html
var ui embed.FS

type Server struct {
	ID     string `json:"id"`
	Name   string `json:"name"`
	Host   string `json:"host"`
	User   string `json:"user"`
	Port   int    `json:"port"`
	Env    string `json:"env"`
	Type   string `json:"type"`
	Disk   *int   `json:"disk"`
	Inodes *int   `json:"inodes"`
	RAM    *int   `json:"ram"`
	Status string `json:"status"`
	Last   string `json:"last"`
}
type Entry struct {
	Time   string `json:"time"`
	Server string `json:"server"`
	Action string `json:"action"`
	Status string `json:"status"`
	Output string `json:"output"`
}
type State struct {
	Servers  []Server `json:"servers"`
	History  []Entry  `json:"history"`
	Warning  int      `json:"warning"`
	Critical int      `json:"critical"`
}

var mu sync.Mutex
var state = State{Servers: []Server{}, History: []Entry{}, Warning: 75, Critical: 85}
var path, token string
var operations = map[string]string{"disk": "LC_ALL=C df -h", "inodes": "LC_ALL=C df -i", "ram": "LC_ALL=C free -h", "docker": "docker system df", "logs": "find /var/log -type f -name '*.log' -size +100M -print", "journal": "journalctl --disk-usage", "prune": "docker builder prune -f"}

const health = `LC_ALL=C df -P -k; printf '\n__INODES__\n'; LC_ALL=C df -P -i; printf '\n__MEMORY__\n'; LC_ALL=C free -k`

var validHost = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.:-]{0,252}$`)
var validUser = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$`)

func id() string {
	b := make([]byte, 16)
	if _, e := rand.Read(b); e != nil {
		panic(e)
	}
	return hex.EncodeToString(b)
}
func save() error {
	b, e := json.MarshalIndent(state, "", "  ")
	if e != nil {
		return e
	}
	tmp := path + ".tmp"
	if e = os.WriteFile(tmp, b, 0600); e != nil {
		return e
	}
	return os.Rename(tmp, path)
}
func reply(w http.ResponseWriter, status int, data any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	json.NewEncoder(w).Encode(data)
}
func errReply(w http.ResponseWriter, e error) { reply(w, 400, map[string]string{"error": e.Error()}) }
func decode(w http.ResponseWriter, r *http.Request, v any) error {
	return json.NewDecoder(http.MaxBytesReader(w, r.Body, 16384)).Decode(v)
}
func getServer(s string) (Server, bool) {
	for _, v := range state.Servers {
		if v.ID == s {
			return v, true
		}
	}
	return Server{}, false
}
func validate(s Server) error {
	if strings.TrimSpace(s.Name) == "" || len(s.Name) > 100 || !validHost.MatchString(s.Host) || !validUser.MatchString(s.User) || s.Port < 1 || s.Port > 65535 || s.Type != "Linux" {
		return fmt.Errorf("Valid Linux hostname, username, name and SSH port required")
	}
	return nil
}
func run(s Server, cmd string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 90*time.Second)
	defer cancel()
	args := []string{"-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=10", "-o", "ClearAllForwardings=yes", "-o", "ForwardAgent=no", "-o", "PermitLocalCommand=no", "-p", strconv.Itoa(s.Port), "-l", s.User, "--", s.Host, cmd}
	c := exec.CommandContext(ctx, "ssh", args...)
	configure(c)
	var buf limited
	c.Stdout = &buf
	c.Stderr = &buf
	e := c.Run()
	if ctx.Err() != nil {
		e = ctx.Err()
	}
	return buf.String(), e
}

type limited struct {
	sync.Mutex
	strings.Builder
}

func (b *limited) Write(p []byte) (int, error) {
	b.Lock()
	defer b.Unlock()
	n := len(p)
	left := 65536 - b.Len()
	if left > 0 {
		if len(p) > left {
			p = p[:left]
		}
		b.Builder.Write(p)
	}
	return n, nil
}
func maxPercent(text string) *int {
	var max *int
	for _, line := range strings.Split(text, "\n") {
		f := strings.Fields(line)
		if len(f) < 6 {
			continue
		}
		if strings.HasPrefix(f[0], "tmpfs") || f[0] == "devtmpfs" || f[0] == "overlay" || f[0] == "udev" {
			continue
		}
		p := f[4]
		if !strings.HasSuffix(p, "%") {
			continue
		}
		n, e := strconv.Atoi(strings.TrimSuffix(p, "%"))
		if e == nil && n >= 0 && n <= 100 && (max == nil || n > *max) {
			v := n
			max = &v
		}
	}
	return max
}
func parseHealth(out string) (*int, *int, *int) {
	p := strings.Split(out, "__INODES__")
	if len(p) != 2 {
		return nil, nil, nil
	}
	q := strings.Split(p[1], "__MEMORY__")
	if len(q) != 2 {
		return nil, nil, nil
	}
	var ram *int
	for _, l := range strings.Split(q[1], "\n") {
		f := strings.Fields(l)
		if len(f) >= 7 && f[0] == "Mem:" {
			t, e := strconv.ParseInt(f[1], 10, 64)
			a, e2 := strconv.ParseInt(f[6], 10, 64)
			if e == nil && e2 == nil && t > 0 && a >= 0 && a <= t {
				v := int((t - a) * 100 / t)
				ram = &v
			}
		}
	}
	return maxPercent(p[0]), maxPercent(q[0]), ram
}
func api(w http.ResponseWriter, r *http.Request) {
	if subtle.ConstantTimeCompare([]byte(r.Header.Get("X-USM-Token")), []byte(token)) != 1 {
		http.Error(w, "Unauthorized", 403)
		return
	}
	if r.Method == "GET" && r.URL.Path == "/api/state" {
		mu.Lock()
		defer mu.Unlock()
		reply(w, 200, state)
		return
	}
	if r.Method != "POST" {
		http.Error(w, "Method not allowed", 405)
		return
	}
	switch r.URL.Path {
	case "/api/server":
		var s Server
		if e := decode(w, r, &s); e != nil {
			errReply(w, e)
			return
		}
		if e := validate(s); e != nil {
			errReply(w, e)
			return
		}
		mu.Lock()
		defer mu.Unlock()
		if s.ID == "" {
			s.ID = id()
			s.Status = "Not checked"
			state.Servers = append(state.Servers, s)
		} else {
			old, ok := getServer(s.ID)
			if !ok {
				errReply(w, fmt.Errorf("Unknown server"))
				return
			}
			if old.Host == s.Host && old.User == s.User && old.Port == s.Port {
				s.Disk = old.Disk
				s.Inodes = old.Inodes
				s.RAM = old.RAM
				s.Status = old.Status
				s.Last = old.Last
			} else {
				s.Status = "Not checked"
			}
			for i := range state.Servers {
				if state.Servers[i].ID == s.ID {
					state.Servers[i] = s
				}
			}
		}
		if e := save(); e != nil {
			errReply(w, e)
			return
		}
		reply(w, 200, s)
	case "/api/delete":
		var v struct{ ID string }
		if e := decode(w, r, &v); e != nil {
			errReply(w, e)
			return
		}
		mu.Lock()
		defer mu.Unlock()
		for i, s := range state.Servers {
			if s.ID == v.ID {
				state.Servers = append(state.Servers[:i], state.Servers[i+1:]...)
				break
			}
		}
		if e := save(); e != nil {
			errReply(w, e)
			return
		}
		reply(w, 200, true)
	case "/api/settings":
		var v struct{ Warning, Critical int }
		if e := decode(w, r, &v); e != nil {
			errReply(w, e)
			return
		}
		if v.Warning < 1 || v.Critical > 100 || v.Warning >= v.Critical {
			errReply(w, fmt.Errorf("Invalid thresholds"))
			return
		}
		mu.Lock()
		defer mu.Unlock()
		state.Warning = v.Warning
		state.Critical = v.Critical
		if e := save(); e != nil {
			errReply(w, e)
			return
		}
		reply(w, 200, true)
	case "/api/run":
		var v struct{ ID, Action, Confirm string }
		if e := decode(w, r, &v); e != nil {
			errReply(w, e)
			return
		}
		mu.Lock()
		s, ok := getServer(v.ID)
		mu.Unlock()
		if !ok {
			errReply(w, fmt.Errorf("Unknown server"))
			return
		}
		cmd, ok := operations[v.Action]
		if v.Action == "health" {
			cmd = health
			ok = true
		}
		if !ok {
			errReply(w, fmt.Errorf("Unknown operation"))
			return
		}
		if v.Action == "prune" && v.Confirm != s.Name {
			errReply(w, fmt.Errorf("Type the server name to approve cleanup"))
			return
		}
		select {
		case slots <- struct{}{}:
			defer func() { <-slots }()
		default:
			errReply(w, fmt.Errorf("Too many operations in progress"))
			return
		}
		if v.Action == "prune" {
			before, be := run(s, "docker system df")
			if be != nil {
				errReply(w, fmt.Errorf("Preflight failed: %s", before))
				return
			}
			out, e := run(s, cmd)
			after, ae := run(s, "docker system df")
			output := "BEFORE\n" + before + "\nCLEANUP\n" + out + "\nAFTER\n" + after
			if ae != nil {
				output += "\nAfter-check failed: " + ae.Error()
			}
			record(w, s, v.Action, output, e)
			return
		}
		out, e := run(s, cmd)
		record(w, s, v.Action, out, e)
	case "/api/exit":
		reply(w, 200, true)
		go func() { time.Sleep(250 * time.Millisecond); os.Exit(0) }()
	default:
		http.NotFound(w, r)
	}
}

var slots = make(chan struct{}, 5)

func record(w http.ResponseWriter, s Server, action, out string, e error) {
	entry := Entry{Time: time.Now().Format(time.RFC3339), Server: s.Name, Action: action, Status: "Completed", Output: out}
	if e != nil {
		entry.Status = "Failed"
		entry.Output += "\n" + e.Error()
	}
	mu.Lock()
	defer mu.Unlock()
	if action == "health" {
		for i := range state.Servers {
			p := &state.Servers[i]
			if p.ID == s.ID && p.Host == s.Host && p.User == s.User && p.Port == s.Port {
				p.Last = entry.Time
				if e == nil {
					p.Disk, p.Inodes, p.RAM = parseHealth(out)
					p.Status = "Connected"
					if p.Disk == nil || p.Inodes == nil || p.RAM == nil {
						p.Status = "Partial"
					}
				} else {
					p.Status = "Failed"
					p.Disk = nil
					p.Inodes = nil
					p.RAM = nil
				}
			}
		}
	}
	state.History = append([]Entry{entry}, state.History...)
	if len(state.History) > 200 {
		state.History = state.History[:200]
	}
	if e := save(); e != nil {
		errReply(w, e)
		return
	}
	reply(w, 200, entry)
}
func main() {
	dir, e := os.UserConfigDir()
	if e != nil {
		panic(e)
	}
	dir = filepath.Join(dir, "UniversalServerManager")
	if e = os.MkdirAll(dir, 0700); e != nil {
		panic(e)
	}
	path = filepath.Join(dir, "state.json")
	if b, e := os.ReadFile(path); e == nil {
		if e = json.Unmarshal(b, &state); e != nil {
			panic(e)
		}
	}
	token = id() + id()
	l, e := net.Listen("tcp4", "127.0.0.1:0")
	if e != nil {
		panic(e)
	}
	host := l.Addr().String()
	mux := http.NewServeMux()
	mux.HandleFunc("/api/", api)
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/" {
			http.NotFound(w, r)
			return
		}
		b, _ := ui.ReadFile("index.html")
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		io.WriteString(w, string(b))
	})
	server := http.Server{Handler: http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Host != host {
			http.Error(w, "Invalid host", 403)
			return
		}
		w.Header().Set("Cache-Control", "no-store")
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("Content-Security-Policy", "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
		mux.ServeHTTP(w, r)
	}), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 300 * time.Second}
	url := "http://" + host + "/#" + token
	fmt.Println(url)
	if os.Getenv("USM_NO_BROWSER") != "1" {
		go launch(url)
	}
	if e = server.Serve(l); e != nil {
		panic(e)
	}
}
func launch(url string) {
	if runtime.GOOS == "windows" {
		for _, base := range []string{os.Getenv("ProgramFiles(x86)"), os.Getenv("ProgramFiles"), os.Getenv("LOCALAPPDATA")} {
			if base == "" {
				continue
			}
			edge := filepath.Join(base, "Microsoft", "Edge", "Application", "msedge.exe")
			if _, e := os.Stat(edge); e == nil {
				if exec.Command(edge, "--app="+url).Start() == nil {
					return
				}
			}
		}
		exec.Command("rundll32.exe", "url.dll,FileProtocolHandler", url).Start()
	} else {
		exec.Command("xdg-open", url).Start()
	}
}
