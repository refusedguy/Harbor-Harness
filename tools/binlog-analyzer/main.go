package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"os"

	"harbor.local/binlog-analyzer/internal/binlog"
)

func main() {
	os.Exit(run(os.Args[1:], os.Stdout, os.Stderr))
}

func run(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("binlog-analyzer", flag.ContinueOnError)
	fs.SetOutput(stderr)
	jsonOut := fs.Bool("json", false, "emit the full structured report as JSON")
	format := fs.String("format", "text", "output format: text or json")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() != 1 {
		fmt.Fprintln(stderr, "usage: binlog-analyzer [-json] [-format text|json] <file.binlog>")
		return 2
	}
	wantJSON := *jsonOut || *format == "json"
	if *format != "text" && *format != "json" {
		fmt.Fprintf(stderr, "binlog-analyzer: unknown format %q (want text or json)\n", *format)
		return 2
	}
	path := fs.Arg(0)
	report, err := binlog.AnalyzeFile(path)
	if err != nil {
		fmt.Fprintf(stderr, "binlog-analyzer: %v\n", err)
		return 1
	}
	if wantJSON {
		enc := json.NewEncoder(stdout)
		enc.SetIndent("", "  ")
		if err := enc.Encode(report); err != nil {
			fmt.Fprintf(stderr, "binlog-analyzer: encode json: %v\n", err)
			return 1
		}
	} else {
		binlog.WriteText(stdout, report)
	}
	if report.Parser.ParseErrorCount() > 0 {
		fmt.Fprintf(stderr, "binlog-analyzer: %d parser error(s); see diagnostics\n", report.Parser.ParseErrorCount())
		return 1
	}
	return 0
}
