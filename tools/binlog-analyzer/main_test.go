package main

import (
	"bytes"
	"compress/gzip"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeEmptyBinlog(t *testing.T) string {
	t.Helper()
	var gz bytes.Buffer
	zw := gzip.NewWriter(&gz)
	raw := []byte{28, 0, 0, 0, 18, 0, 0, 0, 0}
	if _, err := zw.Write(raw); err != nil {
		t.Fatal(err)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "empty.binlog")
	if err := os.WriteFile(path, gz.Bytes(), 0o600); err != nil {
		t.Fatal(err)
	}
	return path
}

func TestRunJSONAndText(t *testing.T) {
	path := writeEmptyBinlog(t)
	var out, errOut bytes.Buffer
	if code := run([]string{"-json", path}, &out, &errOut); code != 0 {
		t.Fatalf("run -json code = %d, stderr = %s", code, errOut.String())
	}
	var decoded map[string]any
	if err := json.Unmarshal(out.Bytes(), &decoded); err != nil {
		t.Fatalf("json output invalid: %v\n%s", err, out.String())
	}
	if _, ok := decoded["core_compile"]; !ok {
		t.Fatalf("json output lacks core_compile: %s", out.String())
	}

	out.Reset()
	errOut.Reset()
	if code := run([]string{"-format", "text", path}, &out, &errOut); code != 0 {
		t.Fatalf("run text code = %d, stderr = %s", code, errOut.String())
	}
	if !strings.Contains(out.String(), "CoreCompile: 0 completed targets") {
		t.Fatalf("text output missing summary: %s", out.String())
	}
}

func TestRunUsageErrors(t *testing.T) {
	var out, errOut bytes.Buffer
	if code := run(nil, &out, &errOut); code != 2 {
		t.Fatalf("missing input code = %d, want 2", code)
	}
	if code := run([]string{"-format", "xml", "x.binlog"}, &out, &errOut); code != 2 {
		t.Fatalf("bad format code = %d, want 2", code)
	}
	if code := run([]string{"/does/not/exist.binlog"}, &out, &errOut); code != 1 {
		t.Fatalf("missing file code = %d, want 1", code)
	}
}
