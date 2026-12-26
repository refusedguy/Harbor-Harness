package binlog

import (
	"bytes"
	"compress/gzip"
	"encoding/binary"
	"encoding/json"
	"strings"
	"testing"
)

type testWriter struct {
	raw      bytes.Buffer
	strings  map[string]int
	nvlCount int
}

func newTestWriter() *testWriter {
	w := &testWriter{strings: map[string]int{}}
	w.raw.Write([]byte{28, 0, 0, 0, 18, 0, 0, 0})
	return w
}

func writeVarint(buf *bytes.Buffer, v int) {
	u := uint32(int32(v))
	for {
		b := byte(u & 0x7f)
		u >>= 7
		if u != 0 {
			b |= 0x80
		}
		buf.WriteByte(b)
		if u == 0 {
			break
		}
	}
}

func (w *testWriter) sref(s string) int {
	if s == "" {
		return 1
	}
	if id, ok := w.strings[s]; ok {
		return id
	}
	id := len(w.strings) + 10
	w.strings[s] = id
	var rec bytes.Buffer
	writeVarint(&rec, KindString)
	b := []byte(s)
	writeVarint(&rec, len(b))
	rec.Write(b)
	w.raw.Write(rec.Bytes())
	return id
}

func (w *testWriter) dictRef(values map[string]string) int {
	if len(values) == 0 {
		return 0
	}
	type pair struct{ k, v int }
	pairs := make([]pair, 0, len(values))
	for k, v := range values {
		pairs = append(pairs, pair{w.sref(k), w.sref(v)})
	}
	id := 10 + w.nvlCount
	w.nvlCount++
	var rec bytes.Buffer
	writeVarint(&rec, KindNameValueList)
	payload := &bytes.Buffer{}
	writeVarint(payload, len(pairs))
	for _, p := range pairs {
		writeVarint(payload, p.k)
		writeVarint(payload, p.v)
	}
	writeVarint(&rec, payload.Len())
	rec.Write(payload.Bytes())
	w.raw.Write(rec.Bytes())
	return id
}

func (w *testWriter) event(kind int, fn func(p *payloadWriter)) {
	p := &payloadWriter{w: w}
	fn(p)
	var rec bytes.Buffer
	writeVarint(&rec, kind)
	writeVarint(&rec, p.buf.Len())
	rec.Write(p.buf.Bytes())
	w.raw.Write(rec.Bytes())
}

type payloadWriter struct {
	w   *testWriter
	buf bytes.Buffer
}

func (p *payloadWriter) int7(v int) { writeVarint(&p.buf, v) }
func (p *payloadWriter) bool(v bool) {
	if v {
		p.buf.WriteByte(1)
	} else {
		p.buf.WriteByte(0)
	}
}
func (p *payloadWriter) int64(v int64) {
	var b [8]byte
	binary.LittleEndian.PutUint64(b[:], uint64(v))
	p.buf.Write(b[:])
}
func (p *payloadWriter) sref(s string)            { p.int7(p.w.sref(s)) }
func (p *payloadWriter) dict(m map[string]string) { p.int7(p.w.dictRef(m)) }
func (p *payloadWriter) context(c Context) {
	p.int7(c.NodeID)
	p.int7(c.ProjectContextID)
	p.int7(c.TargetID)
	p.int7(c.TaskID)
	p.int7(c.SubmissionID)
	p.int7(c.ProjectInstanceID)
	p.int7(c.EvaluationID)
}

type fieldsSpec struct {
	context    *Context
	ticks      *int64
	message    *string
	args       []string
	importance *int
	project    *string
	line, col  bool
	sender     *string
}

func (p *payloadWriter) fields(spec fieldsSpec) {
	flags := 0
	if spec.context != nil {
		flags |= fieldContext
	}
	if spec.ticks != nil {
		flags |= fieldTimestamp
	}
	if spec.message != nil {
		flags |= fieldMessage
	}
	if len(spec.args) > 0 {
		flags |= fieldArguments
	}
	if spec.importance != nil {
		flags |= fieldImportance
	}
	if spec.project != nil {
		flags |= fieldProjectFile
	}
	if spec.line {
		flags |= fieldLine
	}
	if spec.col {
		flags |= fieldColumn
	}
	if spec.sender != nil {
		flags |= fieldSender
	}
	p.int7(flags)
	if spec.message != nil {
		p.sref(*spec.message)
	}
	if spec.context != nil {
		p.context(*spec.context)
	}
	if spec.sender != nil {
		p.sref(*spec.sender)
	}
	if spec.ticks != nil {
		p.int64(*spec.ticks)
		p.int7(1)
	}
	if spec.project != nil {
		p.sref(*spec.project)
	}
	if spec.line {
		p.int7(1)
	}
	if spec.col {
		p.int7(1)
	}
	if len(spec.args) > 0 {
		p.int7(len(spec.args))
		for _, a := range spec.args {
			p.sref(a)
		}
	}
	if spec.importance != nil {
		p.int7(*spec.importance)
	}
}

func intPtr(v int) *int       { return &v }
func strPtr(v string) *string { return &v }
func int64Ptr(v int64) *int64 { return &v }

func buildSyntheticWarmBinlog(t *testing.T) []byte {
	t.Helper()
	w := newTestWriter()
	base := int64(639000000000000000)
	ms := func(n int64) int64 { return base + n*10000 }
	ctxProject := func(node, pc int) Context {
		return Context{NodeID: node, ProjectContextID: pc, TargetID: -1, TaskID: -1, SubmissionID: 0, ProjectInstanceID: pc, EvaluationID: pc}
	}
	ctxTarget := func(node, pc, target int) Context {
		c := ctxProject(node, pc)
		c.TargetID = target
		return c
	}
	ctxTask := func(node, pc, target, task int) Context {
		c := ctxTarget(node, pc, target)
		c.TaskID = task
		return c
	}

	start := ms(0)
	w.event(KindBuildStarted, func(p *payloadWriter) {
		p.fields(fieldsSpec{ticks: &start})
		p.int7(0)
	})

	// Project 1: implementation change, CoreCompile runs because a refint
	// reference assembly is newer than the project output.
	project1 := "/repo/src/Harbor.Tui.CellForge/Harbor.Tui.CellForge.csproj"
	p1Start := ms(1)
	w.event(KindProjectStarted, func(p *payloadWriter) {
		c := ctxProject(1, 10)
		p.fields(fieldsSpec{context: &c, ticks: &p1Start})
		p.bool(false)
		p.sref(project1)
		p.int7(1)
		p.sref("Build")
		p.sref("Current")
		p.int7(0)
		p.dict(map[string]string{
			"ProduceReferenceAssembly": "true",
			"TargetFramework":          "net11.0",
			"Configuration":            "Release",
		})
		p.int7(0)
	})
	ccStart := ms(10)
	w.event(KindTargetStarted, func(p *payloadWriter) {
		c := ctxTarget(1, 10, 100)
		p.fields(fieldsSpec{context: &c, ticks: &ccStart})
		p.sref("CoreCompile")
		p.sref(project1)
		p.sref("")
		p.sref("Build")
		p.int7(6)
	})
	buildMsg := ms(11)
	w.event(KindMessage, func(p *payloadWriter) {
		c := ctxTarget(1, 10, 100)
		p.fields(fieldsSpec{context: &c, ticks: &buildMsg, message: strPtr(`Building target "CoreCompile" completely.`), importance: intPtr(1)})
	})
	newerMsg := ms(12)
	w.event(KindMessage, func(p *payloadWriter) {
		c := ctxTarget(1, 10, 100)
		p.fields(fieldsSpec{
			context: &c, ticks: &newerMsg,
			message: strPtr(`Input file "{0}" is newer than output file "{1}".`),
			args: []string{
				"/repo/src/Harbor.Tui.CellForge/Chat/Widgets/ShellChrome.cs",
				"/repo/src/Harbor.Tui.CellForge/obj/Release/net11.0/refint/Harbor.Tui.CellForge.dll",
			},
			importance: intPtr(1),
		})
	})
	cscStart := ms(20)
	w.event(KindTaskStarted, func(p *payloadWriter) {
		c := ctxTask(1, 10, 100, 500)
		p.fields(fieldsSpec{context: &c, ticks: &cscStart, line: true, col: true})
		p.sref("Csc")
		p.sref(project1)
		p.sref("Csc")
		p.sref("")
	})
	cmdTime := ms(21)
	w.event(KindTaskCommandLine, func(p *payloadWriter) {
		c := ctxTask(1, 10, 100, 500)
		p.fields(fieldsSpec{context: &c, ticks: &cmdTime, importance: intPtr(1)})
		p.sref(`/usr/share/dotnet/sdk/11.0.101/Roslyn/bincore/csc /out:obj/Release/net11.0/Harbor.Tui.CellForge.dll /refout:obj/Release/net11.0/refint/Harbor.Tui.CellForge.dll /analyzer:src/Harbor.Arch.Analyzers/bin/Release/net11.0/Harbor.Arch.Analyzers.dll "/analyzer:/home/runner/.nuget/packages/roslynator/1.0/analyzers/dotnet/cs/Roslynator.dll"`)
		p.sref("Csc")
	})
	cscEnd := ms(1020)
	w.event(KindTaskFinished, func(p *payloadWriter) {
		c := ctxTask(1, 10, 100, 500)
		p.fields(fieldsSpec{context: &c, ticks: &cscEnd})
		p.bool(true)
		p.sref("Csc")
		p.sref(project1)
		p.sref("Csc")
	})
	rarStart := ms(1030)
	w.event(KindTaskStarted, func(p *payloadWriter) {
		c := ctxTask(1, 10, 100, 501)
		p.fields(fieldsSpec{context: &c, ticks: &rarStart, line: true, col: true})
		p.sref("ResolveAssemblyReference")
		p.sref(project1)
		p.sref("ResolveAssemblyReference")
		p.sref("")
	})
	rarEnd := ms(1035)
	w.event(KindTaskFinished, func(p *payloadWriter) {
		c := ctxTask(1, 10, 100, 501)
		p.fields(fieldsSpec{context: &c, ticks: &rarEnd})
		p.bool(true)
		p.sref("ResolveAssemblyReference")
		p.sref(project1)
		p.sref("ResolveAssemblyReference")
	})
	ccEnd := ms(1110)
	w.event(KindTargetFinished, func(p *payloadWriter) {
		c := ctxTarget(1, 10, 100)
		p.fields(fieldsSpec{context: &c, ticks: &ccEnd})
		p.bool(true)
		p.sref(project1)
		p.sref("")
		p.sref("CoreCompile")
		p.int7(0)
	})
	p1End := ms(1120)
	w.event(KindProjectFinished, func(p *payloadWriter) {
		c := ctxProject(1, 10)
		p.fields(fieldsSpec{context: &c, ticks: &p1End})
		p.sref(project1)
		p.bool(true)
	})

	// Project 2: CoreCompile skipped, up to date.
	project2 := "/repo/src/Harbor.Intelligence/Harbor.Intelligence.csproj"
	p2Start := ms(1200)
	w.event(KindProjectStarted, func(p *payloadWriter) {
		c := ctxProject(1, 20)
		p.fields(fieldsSpec{context: &c, ticks: &p2Start})
		p.bool(false)
		p.sref(project2)
		p.int7(2)
		p.sref("Build")
		p.sref("Current")
		p.int7(0)
		p.dict(map[string]string{"ProduceReferenceAssembly": "true", "TargetFramework": "net11.0", "Configuration": "Release"})
		p.int7(0)
	})
	skipTime := ms(1201)
	w.event(KindTargetStarted, func(p *payloadWriter) {
		c := ctxTarget(1, 20, 200)
		p.fields(fieldsSpec{context: &c, ticks: &skipTime})
		p.sref("CoreCompile")
		p.sref(project2)
		p.sref("")
		p.sref("")
		p.int7(0)
	})
	w.event(KindTargetSkipped, func(p *payloadWriter) {
		c := ctxTarget(1, 20, 200)
		p.fields(fieldsSpec{context: &c, ticks: &skipTime})
		p.sref("")
		p.sref("CoreCompile")
		p.sref("Build")
		p.sref("")
		p.sref("")
		p.bool(true)
		p.int7(2)
		p.int7(3) // OutputsUpToDate
		p.bool(false)
	})
	skipEnd := ms(1202)
	w.event(KindTargetFinished, func(p *payloadWriter) {
		c := ctxTarget(1, 20, 200)
		p.fields(fieldsSpec{context: &c, ticks: &skipEnd})
		p.bool(true)
		p.sref(project2)
		p.sref("")
		p.sref("CoreCompile")
		p.int7(0)
	})
	p2End := ms(1203)
	w.event(KindProjectFinished, func(p *payloadWriter) {
		c := ctxProject(1, 20)
		p.fields(fieldsSpec{context: &c, ticks: &p2End})
		p.sref(project2)
		p.bool(true)
	})

	// Project 3: CoreCompile runs because an output file is missing.
	project3 := "/repo/src/Harbor.DesignSystem/Harbor.DesignSystem.csproj"
	p3Start := ms(1300)
	w.event(KindProjectStarted, func(p *payloadWriter) {
		c := ctxProject(1, 30)
		p.fields(fieldsSpec{context: &c, ticks: &p3Start})
		p.bool(false)
		p.sref(project3)
		p.int7(3)
		p.sref("Build")
		p.sref("Current")
		p.int7(0)
		p.dict(map[string]string{"ProduceReferenceAssembly": "false", "TargetFramework": "net11.0", "Configuration": "Release"})
		p.int7(0)
	})
	cc3Start := ms(1310)
	w.event(KindTargetStarted, func(p *payloadWriter) {
		c := ctxTarget(1, 30, 300)
		p.fields(fieldsSpec{context: &c, ticks: &cc3Start})
		p.sref("CoreCompile")
		p.sref(project3)
		p.sref("")
		p.sref("Build")
		p.int7(6)
	})
	b3 := ms(1311)
	w.event(KindMessage, func(p *payloadWriter) {
		c := ctxTarget(1, 30, 300)
		p.fields(fieldsSpec{context: &c, ticks: &b3, message: strPtr(`Building target "CoreCompile" completely.`), importance: intPtr(1)})
	})
	m3 := ms(1312)
	w.event(KindMessage, func(p *payloadWriter) {
		c := ctxTarget(1, 30, 300)
		p.fields(fieldsSpec{context: &c, ticks: &m3, message: strPtr(`Output file "obj/Release/net11.0/Harbor.DesignSystem.xml" does not exist.`), importance: intPtr(1)})
	})
	c3Start := ms(1320)
	w.event(KindTaskStarted, func(p *payloadWriter) {
		c := ctxTask(1, 30, 300, 600)
		p.fields(fieldsSpec{context: &c, ticks: &c3Start, line: true, col: true})
		p.sref("Csc")
		p.sref(project3)
		p.sref("Csc")
		p.sref("")
	})
	c3End := ms(1570)
	w.event(KindTaskFinished, func(p *payloadWriter) {
		c := ctxTask(1, 30, 300, 600)
		p.fields(fieldsSpec{context: &c, ticks: &c3End})
		p.bool(true)
		p.sref("Csc")
		p.sref(project3)
		p.sref("Csc")
	})
	cc3End := ms(1580)
	w.event(KindTargetFinished, func(p *payloadWriter) {
		c := ctxTarget(1, 30, 300)
		p.fields(fieldsSpec{context: &c, ticks: &cc3End})
		p.bool(true)
		p.sref(project3)
		p.sref("")
		p.sref("CoreCompile")
		p.int7(0)
	})
	p3End := ms(1590)
	w.event(KindProjectFinished, func(p *payloadWriter) {
		c := ctxProject(1, 30)
		p.fields(fieldsSpec{context: &c, ticks: &p3End})
		p.sref(project3)
		p.bool(true)
	})

	end := ms(2000)
	w.event(KindBuildFinished, func(p *payloadWriter) {
		p.fields(fieldsSpec{ticks: &end})
		p.bool(true)
	})
	w.event(KindEndOfFile, func(p *payloadWriter) {})

	var gz bytes.Buffer
	zw := gzip.NewWriter(&gz)
	if _, err := zw.Write(w.raw.Bytes()); err != nil {
		t.Fatal(err)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	return gz.Bytes()
}

func TestAnalyzeSyntheticWarmBinlog(t *testing.T) {
	data := buildSyntheticWarmBinlog(t)
	report, err := Analyze(bytes.NewReader(data), "synthetic.binlog")
	if err != nil {
		t.Fatalf("Analyze: %v", err)
	}
	if got := report.Parser.ParseErrorCount(); got != 0 {
		t.Fatalf("parse errors = %d: %v", got, report.Parser.ParseErrorSamples)
	}
	if report.Parser.FormatVersion != 28 || report.Parser.MinimumReaderVersion != 18 {
		t.Fatalf("format = %d/%d", report.Parser.FormatVersion, report.Parser.MinimumReaderVersion)
	}
	if report.Build.DurationMs != 2000 {
		t.Fatalf("build duration = %v, want 2000", report.Build.DurationMs)
	}
	if !report.Build.Succeeded || !report.Build.Finished {
		t.Fatalf("build flags wrong: %+v", report.Build)
	}
	if len(report.CoreCompile) != 2 {
		t.Fatalf("CoreCompile count = %d, want 2", len(report.CoreCompile))
	}
	first := report.CoreCompile[0]
	if first.Name != "Harbor.Tui.CellForge" || first.DurationMs != 1100 {
		t.Fatalf("first CoreCompile = %+v", first)
	}
	if first.ProduceReferenceAssembly != "true" || first.ReferenceOut == "" || first.AnalyzerCount != 2 {
		t.Fatalf("first CoreCompile metadata wrong: %+v", first)
	}
	if len(first.Reasons) != 1 || !strings.Contains(first.Reasons[0], "is newer than output file") {
		t.Fatalf("first CoreCompile reasons = %v", first.Reasons)
	}
	second := report.CoreCompile[1]
	if second.Name != "Harbor.DesignSystem" || second.DurationMs != 270 || second.ProduceReferenceAssembly != "false" {
		t.Fatalf("second CoreCompile = %+v", second)
	}
	if len(second.Reasons) != 1 || !strings.Contains(second.Reasons[0], "does not exist") {
		t.Fatalf("second CoreCompile reasons = %v", second.Reasons)
	}

	if len(report.Incremental.NewerInputs) != 1 || !report.Incremental.NewerInputs[0].Refint {
		t.Fatalf("NewerInputs = %+v", report.Incremental.NewerInputs)
	}
	if report.Incremental.NewerInputs[0].Target != "CoreCompile" {
		t.Fatalf("NewerInputs target = %q", report.Incremental.NewerInputs[0].Target)
	}
	if len(report.Incremental.MissingOutputs) != 1 || report.Incremental.MissingOutputs[0].Refint {
		t.Fatalf("MissingOutputs = %+v", report.Incremental.MissingOutputs)
	}
	if len(report.Incremental.BuildingTargets) != 2 {
		t.Fatalf("BuildingTargets = %d, want 2", len(report.Incremental.BuildingTargets))
	}
	if report.TargetSkipped.Total != 1 || report.TargetSkipped.ByReason["OutputsUpToDate"] != 1 {
		t.Fatalf("TargetSkipped = %+v", report.TargetSkipped)
	}
	if len(report.TargetSkipped.KeyTargets) != 1 || report.TargetSkipped.KeyTargets[0].Target != "CoreCompile" {
		t.Fatalf("KeyTargets = %+v", report.TargetSkipped.KeyTargets)
	}

	if report.Refint.ProduceReferenceAssemblyCounts["true"] != 1 || report.Refint.ProduceReferenceAssemblyCounts["false"] != 1 {
		t.Fatalf("ProduceReferenceAssembly counts = %+v", report.Refint.ProduceReferenceAssemblyCounts)
	}
	if report.Refint.CoreCompileWithRefOut != 1 || len(report.Refint.NewerInputsRefint) != 1 {
		t.Fatalf("refint = %+v", report.Refint)
	}
	if len(report.Refint.ProjectsWithRefintNewerInput) != 1 || report.Refint.ProjectsWithRefintNewerInput[0] != "/repo/src/Harbor.Tui.CellForge/Harbor.Tui.CellForge.csproj" {
		t.Fatalf("refint projects = %v", report.Refint.ProjectsWithRefintNewerInput)
	}

	if report.Timing.CscCount != 2 || report.Timing.CscTotalMs != 1250 {
		t.Fatalf("Csc timing = %d / %v", report.Timing.CscCount, report.Timing.CscTotalMs)
	}
	if report.Timing.ResolveAssemblyReferenceCount != 1 || report.Timing.ResolveAssemblyReferenceTotalMs != 5 {
		t.Fatalf("RAR timing = %d / %v", report.Timing.ResolveAssemblyReferenceCount, report.Timing.ResolveAssemblyReferenceTotalMs)
	}
	if len(report.Timing.AnalyzerStats) != 2 {
		t.Fatalf("AnalyzerStats = %+v", report.Timing.AnalyzerStats)
	}
	foundHarborAnalyzer := false
	for _, s := range report.Timing.AnalyzerStats {
		if strings.HasSuffix(s.Path, "Harbor.Arch.Analyzers.dll") {
			foundHarborAnalyzer = s.Projects == 1 && s.CscMs == 1000
		}
	}
	if !foundHarborAnalyzer {
		t.Fatalf("Harbor analyzer stat missing: %+v", report.Timing.AnalyzerStats)
	}
	if report.Stats.ProjectsStarted != 3 || report.Stats.ProjectsFinished != 3 || report.Stats.UniqueProjects != 3 {
		t.Fatalf("project stats = %+v", report.Stats)
	}
	if report.Stats.TasksStarted != 3 || report.Stats.TasksFinished != 3 {
		t.Fatalf("task counts = %+v", report.Stats)
	}
	foundCoreStat := false
	for _, ts := range report.Stats.TargetStats {
		if ts.Target == "CoreCompile" {
			foundCoreStat = ts.Count == 2 && ts.Skipped == 1
		}
	}
	if !foundCoreStat {
		t.Fatalf("CoreCompile target stat wrong: %+v", report.Stats.TargetStats)
	}

	blob, err := json.Marshal(report)
	if err != nil {
		t.Fatalf("json.Marshal: %v", err)
	}
	var decoded Report
	if err := json.Unmarshal(blob, &decoded); err != nil {
		t.Fatalf("json.Unmarshal: %v", err)
	}
	if len(decoded.CoreCompile) != 2 || decoded.CoreCompile[0].Name != "Harbor.Tui.CellForge" {
		t.Fatalf("json round trip failed: %+v", decoded.CoreCompile)
	}

	var text bytes.Buffer
	WriteText(&text, report)
	out := text.String()
	for _, want := range []string{
		"CoreCompile: 2 completed targets",
		"Harbor.Tui.CellForge",
		"TargetSkipped: total=1",
		"OutputsUpToDate",
		"refint newer inputs: 1 across 1 projects",
		"Harbor.Arch.Analyzers.dll",
	} {
		if !strings.Contains(out, want) {
			t.Errorf("text summary missing %q\n%s", want, out)
		}
	}
	if line := SummaryLine(report); !strings.Contains(line, "CoreCompile 2") || !strings.Contains(line, "refint 1") {
		t.Errorf("SummaryLine = %q", line)
	}
}

func TestUnknownRecordAndMalformedPayloadAreDiagnosed(t *testing.T) {
	w := newTestWriter()
	start := int64(10000000)
	w.event(KindBuildStarted, func(p *payloadWriter) {
		p.fields(fieldsSpec{ticks: &start})
		p.int7(0)
	})
	// Unknown record kind with payload.
	var unknown bytes.Buffer
	writeVarint(&unknown, 99)
	writeVarint(&unknown, 3)
	unknown.Write([]byte{1, 2, 3})
	w.raw.Write(unknown.Bytes())
	// Truncated TargetStarted payload.
	var bad bytes.Buffer
	writeVarint(&bad, KindTargetStarted)
	writeVarint(&bad, 1)
	bad.WriteByte(0)
	w.raw.Write(bad.Bytes())
	end := int64(20000000)
	w.event(KindBuildFinished, func(p *payloadWriter) {
		p.fields(fieldsSpec{ticks: &end})
		p.bool(true)
	})
	w.event(KindEndOfFile, func(p *payloadWriter) {})

	var gz bytes.Buffer
	zw := gzip.NewWriter(&gz)
	if _, err := zw.Write(w.raw.Bytes()); err != nil {
		t.Fatal(err)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	report, err := Analyze(bytes.NewReader(gz.Bytes()), "malformed.binlog")
	if err != nil {
		t.Fatalf("Analyze returned fatal error: %v", err)
	}
	if report.Parser.UnknownRecords == 0 {
		t.Fatalf("UnknownRecords = 0, want >0")
	}
	if report.Parser.ParseErrorCount() == 0 {
		t.Fatalf("ParseErrorCount = 0, want >0")
	}
	if len(report.Parser.ParseErrorSamples) == 0 {
		t.Fatalf("missing parse error samples")
	}
	if report.Build.DurationMs != 1000 {
		t.Fatalf("build duration = %v, want 1000", report.Build.DurationMs)
	}
}

func TestParseCommandLine(t *testing.T) {
	info := parseCommandLine(`csc /out:"out dir/App.dll" /refout:obj/refint/App.dll /generatedfilesout:obj/Generated /analyzer:a/Analyzer.dll /analyzer:"b/B Analyzer.dll" /refonly`, "Csc")
	if info.Output != "out dir/App.dll" {
		t.Errorf("Output = %q", info.Output)
	}
	if info.ReferenceOut != "obj/refint/App.dll" {
		t.Errorf("ReferenceOut = %q", info.ReferenceOut)
	}
	if info.GeneratedFilesOut != "obj/Generated" {
		t.Errorf("GeneratedFilesOut = %q", info.GeneratedFilesOut)
	}
	if len(info.Analyzers) != 2 || info.Analyzers[1] != "b/B Analyzer.dll" {
		t.Errorf("Analyzers = %v", info.Analyzers)
	}
	if !info.RefOnly {
		t.Errorf("RefOnly = false")
	}
}

func TestFormatMessage(t *testing.T) {
	got := formatMessage(`Input file "{0}" is newer than output file "{1}".`, []string{"a.cs", "b.dll"})
	want := `Input file "a.cs" is newer than output file "b.dll".`
	if got != want {
		t.Errorf("formatMessage = %q, want %q", got, want)
	}
}
