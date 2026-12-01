//go:build !windows

package main

import "os/exec"

func configure(c *exec.Cmd) {}
