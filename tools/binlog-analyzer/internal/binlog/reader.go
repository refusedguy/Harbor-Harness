package binlog

import (
	"bufio"
	"encoding/binary"
	"fmt"
	"io"
	"strconv"

	"compress/gzip"
)

// BinaryLogRecordKind is the record kind enum from msbuild
// Microsoft.Build.Logging.BinaryLogRecordKind (format v28).
const (
	KindEndOfFile                         = 0
	KindBuildStarted                      = 1
	KindBuildFinished                     = 2
	KindProjectStarted                    = 3
	KindProjectFinished                   = 4
	KindTargetStarted                     = 5
	KindTargetFinished                    = 6
	KindTaskStarted                       = 7
	KindTaskFinished                      = 8
	KindError                             = 9
	KindWarning                           = 10
	KindMessage                           = 11
	KindTaskCommandLine                   = 12
	KindCriticalBuildMessage              = 13
	KindProjectEvaluationStarted          = 14
	KindProjectEvaluationFinished         = 15
	KindProjectImported                   = 16
	KindProjectImportArchive              = 17
	KindTargetSkipped                     = 18
	KindPropertyReassignment              = 19
	KindUninitializedPropertyRead         = 20
	KindEnvironmentVariableRead           = 21
	KindPropertyInitialValueSet           = 22
	KindNameValueList                     = 23
	KindString                            = 24
	KindTaskParameter                     = 25
	KindResponseFileUsed                  = 26
	KindAssemblyLoad                      = 27
	KindBuildCheckMessage                 = 28
	KindBuildCheckWarning                 = 29
	KindBuildCheckError                   = 30
	KindBuildCheckTracing                 = 31
	KindBuildCheckAcquisition             = 32
	KindBuildSubmissionStarted            = 33
	KindBuildCanceled                     = 34
	KindLoggersRegistered                 = 35
	KindMSBuildServerLifecycle            = 36
	KindAssemblyResolutionSearchTrace     = 37
	KindAssemblyConflictDependencyDetails = 38
	KindAssemblyConflictWarning           = 39
)

var recordKindNames = map[int]string{
	0: "EndOfFile", 1: "BuildStarted", 2: "BuildFinished", 3: "ProjectStarted",
	4: "ProjectFinished", 5: "TargetStarted", 6: "TargetFinished",
	7: "TaskStarted", 8: "TaskFinished", 9: "Error", 10: "Warning",
	11: "Message", 12: "TaskCommandLine", 13: "CriticalBuildMessage",
	14: "ProjectEvaluationStarted", 15: "ProjectEvaluationFinished",
	16: "ProjectImported", 17: "ProjectImportArchive", 18: "TargetSkipped",
	19: "PropertyReassignment", 20: "UninitializedPropertyRead",
	21: "EnvironmentVariableRead", 22: "PropertyInitialValueSet",
	23: "NameValueList", 24: "String", 25: "TaskParameter",
	26: "ResponseFileUsed", 27: "AssemblyLoad", 28: "BuildCheckMessage",
	29: "BuildCheckWarning", 30: "BuildCheckError", 31: "BuildCheckTracing",
	32: "BuildCheckAcquisition", 33: "BuildSubmissionStarted",
	34: "BuildCanceled", 35: "LoggersRegistered", 36: "MSBuildServerLifecycle",
	37: "AssemblyResolutionSearchTrace", 38: "AssemblyConflictDependencyDetails",
	39: "AssemblyConflictWarning",
}

func recordKindName(kind int) string {
	if name, ok := recordKindNames[kind]; ok {
		return name
	}
	return "Unknown" + strconv.Itoa(kind)
}

// Diagnostics describes the parser state and any recoverable read errors.
type Diagnostics struct {
	FormatVersion        int              `json:"format_version"`
	MinimumReaderVersion int              `json:"minimum_reader_version"`
	Strings              int              `json:"strings"`
	NameValueLists       int              `json:"name_value_lists"`
	RecordCounts         map[string]int64 `json:"record_counts"`
	ParseErrors          map[string]int   `json:"parse_errors"`
	ParseErrorSamples    []string         `json:"parse_error_samples,omitempty"`
	BadStringRefs        int64            `json:"bad_string_refs"`
	BadNameValueListRefs int64            `json:"bad_name_value_list_refs"`
	UnknownRecords       int64            `json:"unknown_records"`
}

func (d *Diagnostics) ParseErrorCount() int {
	n := 0
	for _, v := range d.ParseErrors {
		n += v
	}
	return n
}

// Fields is the common BuildEventArgs payload present in MSBuild events.
type Fields struct {
	Flags           int      `json:"flags"`
	HasMessage      bool     `json:"-"`
	Message         string   `json:"message,omitempty"`
	HasContext      bool     `json:"-"`
	Context         Context  `json:"context"`
	ThreadID        int      `json:"thread_id,omitempty"`
	HelpKeyword     string   `json:"help_keyword,omitempty"`
	SenderName      string   `json:"sender_name,omitempty"`
	HasTimestamp    bool     `json:"-"`
	TimestampTicks  int64    `json:"timestamp_ticks,omitempty"`
	TimestampKind   int      `json:"-"`
	Subcategory     string   `json:"subcategory,omitempty"`
	Code            string   `json:"code,omitempty"`
	File            string   `json:"file,omitempty"`
	ProjectFile     string   `json:"project_file,omitempty"`
	LineNumber      int      `json:"line_number,omitempty"`
	ColumnNumber    int      `json:"column_number,omitempty"`
	EndLineNumber   int      `json:"end_line_number,omitempty"`
	EndColumnNumber int      `json:"end_column_number,omitempty"`
	Arguments       []string `json:"arguments,omitempty"`
	HasImportance   bool     `json:"-"`
	Importance      int      `json:"importance,omitempty"`
}

// Context is BuildEventContext.
type Context struct {
	NodeID            int `json:"node_id"`
	ProjectContextID  int `json:"project_context_id"`
	TargetID          int `json:"target_id"`
	TaskID            int `json:"task_id"`
	SubmissionID      int `json:"submission_id"`
	ProjectInstanceID int `json:"project_instance_id"`
	EvaluationID      int `json:"evaluation_id"`
}

const (
	fieldContext     = 1 << 0
	fieldHelp        = 1 << 1
	fieldMessage     = 1 << 2
	fieldSender      = 1 << 3
	fieldThread      = 1 << 4
	fieldTimestamp   = 1 << 5
	fieldSubcategory = 1 << 6
	fieldCode        = 1 << 7
	fieldFile        = 1 << 8
	fieldProjectFile = 1 << 9
	fieldLine        = 1 << 10
	fieldColumn      = 1 << 11
	fieldEndLine     = 1 << 12
	fieldEndColumn   = 1 << 13
	fieldArguments   = 1 << 14
	fieldImportance  = 1 << 15
	fieldExtended    = 1 << 16
)

// Reader decodes the gzip-compressed MSBuild binary log stream.
type Reader struct {
	br      *bufio.Reader
	strings []string
	nvls    [][][2]int
	diag    Diagnostics
	version int
	minVer  int
}

// NewReader opens a gzip MSBuild .binlog stream and reads its header.
func NewReader(r io.Reader) (*Reader, error) {
	gz, err := gzip.NewReader(r)
	if err != nil {
		return nil, fmt.Errorf("open gzip binlog: %w", err)
	}
	br := bufio.NewReaderSize(gz, 64*1024)
	var hdr [8]byte
	if _, err := io.ReadFull(br, hdr[:]); err != nil {
		return nil, fmt.Errorf("read binlog header: %w", err)
	}
	version := int(int32(binary.LittleEndian.Uint32(hdr[0:4])))
	minVersion := int(int32(binary.LittleEndian.Uint32(hdr[4:8])))
	if version < 1 || version > 64 {
		return nil, fmt.Errorf("unsupported binlog format version %d", version)
	}
	if version < 18 {
		return nil, fmt.Errorf("unsupported binlog format version %d: analyzer requires v18 or newer", version)
	}
	return &Reader{
		br:      br,
		version: version,
		minVer:  minVersion,
		diag: Diagnostics{
			FormatVersion:        version,
			MinimumReaderVersion: minVersion,
			RecordCounts:         map[string]int64{},
			ParseErrors:          map[string]int{},
		},
	}, nil
}

// Diagnostics returns a snapshot of reader diagnostics.
func (r *Reader) Diagnostics() Diagnostics {
	d := r.diag
	d.Strings = len(r.strings)
	d.NameValueLists = len(r.nvls)
	if d.RecordCounts == nil {
		d.RecordCounts = map[string]int64{}
	}
	if d.ParseErrors == nil {
		d.ParseErrors = map[string]int{}
	}
	return d
}

func (r *Reader) addParseError(kind string, err error) {
	r.diag.ParseErrors[kind]++
	if len(r.diag.ParseErrorSamples) < 8 {
		r.diag.ParseErrorSamples = append(r.diag.ParseErrorSamples, kind+": "+err.Error())
	}
}

// Record is one non-auxiliary binary log event payload.
type Record struct {
	Kind int
	Data []byte
}

// Next returns the next event record. String, NameValueList and
// ProjectImportArchive records are consumed internally.
func (r *Reader) Next() (*Record, error) {
	for {
		kind, err := r.readInt7()
		if err == io.EOF {
			return nil, io.EOF
		}
		if err != nil {
			return nil, fmt.Errorf("read record kind: %w", err)
		}
		kindName := recordKindName(kind)
		switch kind {
		case KindEndOfFile:
			r.diag.RecordCounts[kindName]++
			return nil, io.EOF
		case KindString:
			n, err := r.readInt7()
			if err != nil {
				return nil, fmt.Errorf("read string length: %w", err)
			}
			if n < 0 {
				return nil, fmt.Errorf("negative string length %d", n)
			}
			buf := make([]byte, n)
			if _, err := io.ReadFull(r.br, buf); err != nil {
				return nil, fmt.Errorf("read string bytes: %w", err)
			}
			r.strings = append(r.strings, string(buf))
			r.diag.RecordCounts[kindName]++
		case KindNameValueList:
			storageLen, err := r.readInt7()
			if err != nil {
				return nil, fmt.Errorf("read nvl length: %w", err)
			}
			if storageLen < 0 || storageLen > 64<<20 {
				return nil, fmt.Errorf("invalid nvl length %d", storageLen)
			}
			buf := make([]byte, storageLen)
			if _, err := io.ReadFull(r.br, buf); err != nil {
				return nil, fmt.Errorf("read nvl bytes: %w", err)
			}
			pr := &payloadReader{data: buf}
			count := pr.int7()
			if count < 0 || count > 1<<20 {
				r.addParseError(kindName, fmt.Errorf("invalid nvl count %d", count))
				r.diag.RecordCounts[kindName]++
				continue
			}
			pairs := make([][2]int, count)
			for i := 0; i < count; i++ {
				pairs[i][0] = pr.int7()
				pairs[i][1] = pr.int7()
			}
			if pr.err != nil {
				r.addParseError(kindName, pr.err)
			} else {
				r.nvls = append(r.nvls, pairs)
			}
			r.diag.RecordCounts[kindName]++
		case KindProjectImportArchive:
			length, err := r.readInt7()
			if err != nil {
				return nil, fmt.Errorf("read archive length: %w", err)
			}
			if length < 0 {
				return nil, fmt.Errorf("negative archive length %d", length)
			}
			if _, err := io.CopyN(io.Discard, r.br, int64(length)); err != nil {
				return nil, fmt.Errorf("skip archive bytes: %w", err)
			}
			r.diag.RecordCounts[kindName]++
		default:
			length, err := r.readInt7()
			if err != nil {
				return nil, fmt.Errorf("read record length for %s: %w", kindName, err)
			}
			if length < 0 {
				return nil, fmt.Errorf("negative record length %d for %s", length, kindName)
			}
			if !parsedKind(kind) {
				if _, err := io.CopyN(io.Discard, r.br, int64(length)); err != nil {
					return nil, fmt.Errorf("skip payload for %s: %w", kindName, err)
				}
				r.diag.RecordCounts[kindName]++
				if kind > 39 {
					r.diag.UnknownRecords++
				}
				return &Record{Kind: kind}, nil
			}
			buf := make([]byte, length)
			if _, err := io.ReadFull(r.br, buf); err != nil {
				return nil, fmt.Errorf("read payload for %s: %w", kindName, err)
			}
			r.diag.RecordCounts[kindName]++
			return &Record{Kind: kind, Data: buf}, nil
		}
	}
}

func parsedKind(kind int) bool {
	switch kind {
	case KindBuildStarted, KindBuildFinished,
		KindProjectStarted, KindProjectFinished,
		KindProjectEvaluationFinished,
		KindTargetStarted, KindTargetFinished,
		KindTaskStarted, KindTaskFinished,
		KindMessage, KindCriticalBuildMessage,
		KindTaskCommandLine, KindTargetSkipped:
		return true
	}
	return false
}

func (r *Reader) readInt7() (int, error) {
	var result uint64
	var shift uint
	for {
		b, err := r.br.ReadByte()
		if err != nil {
			return 0, err
		}
		result |= uint64(b&0x7f) << shift
		if b&0x80 == 0 {
			break
		}
		shift += 7
		if shift > 35 {
			return 0, fmt.Errorf("invalid 7-bit integer")
		}
	}
	return int(int32(uint32(result))), nil
}

func (r *Reader) stringAt(index int) (string, error) {
	if index == 0 {
		return "", nil
	}
	if index == 1 {
		return "", nil
	}
	i := index - 10
	if i < 0 || i >= len(r.strings) {
		r.diag.BadStringRefs++
		return "", fmt.Errorf("string reference %d out of range (have %d)", index, len(r.strings))
	}
	return r.strings[i], nil
}

func (r *Reader) dictLookup(index int, wanted map[string]bool) (map[string]string, error) {
	out := map[string]string{}
	if index == 0 {
		return out, nil
	}
	i := index - 10
	if i < 0 || i >= len(r.nvls) {
		r.diag.BadNameValueListRefs++
		return nil, fmt.Errorf("name-value list reference %d out of range (have %d)", index, len(r.nvls))
	}
	for _, pair := range r.nvls[i] {
		key, err := r.stringAt(pair[0])
		if err != nil {
			return nil, err
		}
		if wanted == nil || wanted[key] {
			value, err := r.stringAt(pair[1])
			if err != nil {
				return nil, err
			}
			out[key] = value
		}
	}
	return out, nil
}

type payloadReader struct {
	data []byte
	pos  int
	err  error
}

func (p *payloadReader) fail(err error) {
	if p.err == nil {
		p.err = err
	}
}

func (p *payloadReader) byte() byte {
	if p.err != nil {
		return 0
	}
	if p.pos >= len(p.data) {
		p.fail(io.ErrUnexpectedEOF)
		return 0
	}
	b := p.data[p.pos]
	p.pos++
	return b
}

func (p *payloadReader) bool() bool { return p.byte() != 0 }

func (p *payloadReader) int7() int {
	if p.err != nil {
		return 0
	}
	var result uint64
	var shift uint
	for {
		if p.pos >= len(p.data) {
			p.fail(io.ErrUnexpectedEOF)
			return 0
		}
		b := p.data[p.pos]
		p.pos++
		result |= uint64(b&0x7f) << shift
		if b&0x80 == 0 {
			break
		}
		shift += 7
		if shift > 35 {
			p.fail(fmt.Errorf("invalid 7-bit integer"))
			return 0
		}
	}
	return int(int32(uint32(result)))
}

func (p *payloadReader) int64le() int64 {
	if p.err != nil {
		return 0
	}
	if p.pos+8 > len(p.data) {
		p.fail(io.ErrUnexpectedEOF)
		return 0
	}
	v := int64(binary.LittleEndian.Uint64(p.data[p.pos : p.pos+8]))
	p.pos += 8
	return v
}

func (p *payloadReader) skip(n int) {
	if p.err != nil {
		return
	}
	if n < 0 || p.pos+n > len(p.data) {
		p.fail(io.ErrUnexpectedEOF)
		return
	}
	p.pos += n
}

func (p *payloadReader) sref(r *Reader) string {
	index := p.int7()
	if p.err != nil {
		return ""
	}
	s, err := r.stringAt(index)
	if err != nil {
		p.fail(err)
		return ""
	}
	return s
}

func (p *payloadReader) context() Context {
	return Context{
		NodeID:            p.int7(),
		ProjectContextID:  p.int7(),
		TargetID:          p.int7(),
		TaskID:            p.int7(),
		SubmissionID:      p.int7(),
		ProjectInstanceID: p.int7(),
		EvaluationID:      p.int7(),
	}
}

func (p *payloadReader) skipContext() {
	for i := 0; i < 7; i++ {
		p.int7()
	}
}

func (p *payloadReader) fields(r *Reader, readImportance bool) Fields {
	flags := p.int7()
	f := Fields{Flags: flags}
	if flags&fieldMessage != 0 {
		f.HasMessage = true
		f.Message = p.sref(r)
	}
	if flags&fieldContext != 0 {
		f.HasContext = true
		f.Context = p.context()
	}
	if flags&fieldThread != 0 {
		f.ThreadID = p.int7()
	}
	if flags&fieldHelp != 0 {
		f.HelpKeyword = p.sref(r)
	}
	if flags&fieldSender != 0 {
		f.SenderName = p.sref(r)
	}
	if flags&fieldTimestamp != 0 {
		f.HasTimestamp = true
		f.TimestampTicks = p.int64le()
		f.TimestampKind = p.int7()
	}
	if flags&fieldExtended != 0 {
		_ = p.sref(r)
		_ = p.int7() // extended metadata dictionary index
		_ = p.sref(r)
	}
	if flags&fieldSubcategory != 0 {
		f.Subcategory = p.sref(r)
	}
	if flags&fieldCode != 0 {
		f.Code = p.sref(r)
	}
	if flags&fieldFile != 0 {
		f.File = p.sref(r)
	}
	if flags&fieldProjectFile != 0 {
		f.ProjectFile = p.sref(r)
	}
	if flags&fieldLine != 0 {
		f.LineNumber = p.int7()
	}
	if flags&fieldColumn != 0 {
		f.ColumnNumber = p.int7()
	}
	if flags&fieldEndLine != 0 {
		f.EndLineNumber = p.int7()
	}
	if flags&fieldEndColumn != 0 {
		f.EndColumnNumber = p.int7()
	}
	if flags&fieldArguments != 0 {
		n := p.int7()
		if n < 0 || n > 1<<16 {
			p.fail(fmt.Errorf("invalid arguments count %d", n))
			return f
		}
		f.Arguments = make([]string, n)
		for i := 0; i < n; i++ {
			f.Arguments[i] = p.sref(r)
		}
	}
	if flags&fieldImportance != 0 {
		f.HasImportance = true
		f.Importance = p.int7()
	} else if readImportance {
		f.Importance = 2 // MessageImportance.Low is omitted
	}
	return f
}
