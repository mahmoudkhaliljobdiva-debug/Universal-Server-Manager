package main

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestParseHealth(t *testing.T) {
	d, i, r := parseHealth("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/sda 100 43 57 43% /\ntmpfs 100 99 1 99% /run\n__INODES__\nFilesystem Inodes IUsed IFree IUse% Mounted on\n/dev/sda 100 21 79 21% /\n__MEMORY__\n               total used free shared buff/cache available\nMem: 100 60 20 5 20 45\n")
	if d == nil || i == nil || r == nil || *d != 43 || *i != 21 || *r != 55 {
		t.Fatal(d, i, r)
	}
}
func TestValidation(t *testing.T) {
	s := Server{Name: "Test", Host: "-oProxyCommand=bad", User: "user", Port: 22, Type: "Linux"}
	if validate(s) == nil {
		t.Fatal("invalid host allowed")
	}
	s.Host = "10.0.0.2"
	if validate(s) != nil {
		t.Fatal("valid host rejected")
	}
}
func TestAuthentication(t *testing.T) {
	token = "secret"
	r := httptest.NewRequest(http.MethodGet, "/api/state", nil)
	w := httptest.NewRecorder()
	api(w, r)
	if w.Code != 403 {
		t.Fatal(w.Code)
	}
	r.Header.Set("X-USM-Token", token)
	w = httptest.NewRecorder()
	api(w, r)
	if w.Code != 200 {
		t.Fatal(w.Code)
	}
}
func TestPruneApproval(t *testing.T) {
	token = "secret"
	state.Servers = []Server{{ID: "id", Name: "Test"}}
	r := httptest.NewRequest(http.MethodPost, "/api/run", strings.NewReader(`{"id":"id","action":"prune"}`))
	r.Header.Set("X-USM-Token", token)
	w := httptest.NewRecorder()
	api(w, r)
	if w.Code != 400 || !strings.Contains(w.Body.String(), "approve") {
		t.Fatal(w.Code, w.Body.String())
	}
}
