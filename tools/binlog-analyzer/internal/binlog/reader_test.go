package binlog

import (
	"bytes"
	"compress/gzip"
	"testing"
)

func gzipBytes(t *testing.T, raw []byte) []byte {
	t.Helper()
	var gz bytes.Buffer
	zw := gzip.NewWriter(&gz)
	if _, err := zw.Write(raw); err != nil {
		t.Fatal(err)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	return gz.Bytes()
}

func TestNewReaderRejectsBadHeader(t *testing.T) {
	if _, err := NewReader(bytes.NewReader([]byte("not gzip"))); err == nil {
		t.Fatal("NewReader accepted non-gzip input")
	}
	raw := []byte{17, 0, 0, 0, 17, 0, 0, 0}
	if _, err := NewReader(bytes.NewReader(gzipBytes(t, raw))); err == nil {
		t.Fatal("NewReader accepted format version 17")
	}
}

func TestReaderEmptyLog(t *testing.T) {
	raw := []byte{28, 0, 0, 0, 18, 0, 0, 0, 0}
	r, err := NewReader(bytes.NewReader(gzipBytes(t, raw)))
	if err != nil {
		t.Fatalf("NewReader: %v", err)
	}
	if _, err := r.Next(); err == nil {
		t.Fatal("Next returned a record for empty log")
	}
	diag := r.Diagnostics()
	if diag.FormatVersion != 28 || diag.MinimumReaderVersion != 18 {
		t.Fatalf("header diagnostics = %+v", diag)
	}
	if diag.RecordCounts["EndOfFile"] != 1 {
		t.Fatalf("EndOfFile count = %d", diag.RecordCounts["EndOfFile"])
	}
}
