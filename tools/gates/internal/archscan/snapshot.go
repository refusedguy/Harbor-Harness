package archscan

import (
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
)

// FileView is one file read through Snapshot: raw text plus the derived
// comment-stripped views the architecture rules ask for.
type FileView struct {
	rel  string
	abs  string
	text string

	strippedOnce sync.Once
	stripped     string

	newlineOnce  sync.Once
	newlineLines []string

	readLineOnce  sync.Once
	readLineLines []string

	rawLineOnce sync.Once
	rawLine     int
}

// Rel is the repository-relative, forward-slashed path.
func (f *FileView) Rel() string { return f.rel }

// Text is the raw file content.
func (f *FileView) Text() string { return f.text }

// StrippedText is the text with comments blanked by BlankComments.
func (f *FileView) StrippedText() string {
	f.strippedOnce.Do(func() {
		f.stripped = BlankComments(f.text)
	})
	return f.stripped
}

// StrippedNewlineLines is the comment-stripped text split on '\n', keeping a
// trailing empty line. This matches text.Split('\n') in the C# rules.
func (f *FileView) StrippedNewlineLines() []string {
	f.newlineOnce.Do(func() {
		f.newlineLines = strings.Split(f.StrippedText(), "\n")
	})
	return f.newlineLines
}

// StrippedReadLineLines is the comment-stripped text split the way
// File.ReadAllLines splits: CRLF, CR or LF, with no trailing empty line.
func (f *FileView) StrippedReadLineLines() []string {
	f.readLineOnce.Do(func() {
		f.readLineLines = SplitLikeReadLine(f.StrippedText())
	})
	return f.readLineLines
}

// RawLineCount is CountLikeReadLine over the raw text.
func (f *FileView) RawLineCount() int {
	f.rawLineOnce.Do(func() {
		f.rawLine = CountLikeReadLine(f.text)
	})
	return f.rawLine
}

// Snapshot is one walk of src/, apps/ and tests/, with one read per file.
type Snapshot struct {
	root string

	walkOnce sync.Once
	walkErr  error
	files    []string

	fileMu sync.Mutex
	byRel  map[string]*FileView
}

// NewSnapshot builds a snapshot rooted at root.
func NewSnapshot(root string) *Snapshot {
	return &Snapshot{
		root:  root,
		byRel: map[string]*FileView{},
	}
}

// Root is the repository root the snapshot reads.
func (s *Snapshot) Root() string { return s.root }

// ensureWalk walks the three architecture source trees once. Build output and
// sibling worktrees are pruned here, matching the shared snapshot's baseline
// filter; per-rule filters apply on top.
func (s *Snapshot) ensureWalk() error {
	s.walkOnce.Do(func() {
		var files []string
		for _, tree := range []string{"src", "apps", "tests"} {
			base := filepath.Join(s.root, filepath.FromSlash(tree))
			info, err := os.Stat(base)
			if err != nil || !info.IsDir() {
				continue
			}
			err = filepath.WalkDir(base, func(path string, entry os.DirEntry, walkErr error) error {
				if walkErr != nil {
					return walkErr
				}
				if entry.IsDir() {
					if path == base {
						return nil
					}
					switch entry.Name() {
					case "obj", "bin", ".worktrees":
						return filepath.SkipDir
					}
					return nil
				}
				rel, relErr := filepath.Rel(s.root, path)
				if relErr != nil {
					return relErr
				}
				files = append(files, filepath.ToSlash(rel))
				return nil
			})
			if err != nil {
				s.walkErr = err
				return
			}
		}
		sort.Strings(files)
		s.files = files
	})
	return s.walkErr
}

func (s *Snapshot) allFiles() ([]string, error) {
	if err := s.ensureWalk(); err != nil {
		return nil, err
	}
	return s.files, nil
}

// AllFiles returns every walked file under src/, apps/ and tests/.
func (s *Snapshot) AllFiles() ([]string, error) {
	files, err := s.allFiles()
	if err != nil {
		return nil, err
	}
	out := make([]string, len(files))
	copy(out, files)
	return out, nil
}

// ProductCsFiles are the product .cs files under src/ and apps/, minus the
// SourceScan.IsBuildOutput filter.
func (s *Snapshot) ProductCsFiles() ([]string, error) {
	return s.productFiles(".cs")
}

// ProductXamlFiles are the product .axaml files under src/ and apps/.
func (s *Snapshot) ProductXamlFiles() ([]string, error) {
	return s.productFiles(".axaml")
}

func (s *Snapshot) productFiles(suffix string) ([]string, error) {
	files, err := s.allFiles()
	if err != nil {
		return nil, err
	}
	var out []string
	for _, rel := range files {
		if !strings.HasSuffix(rel, suffix) {
			continue
		}
		if !isProductPath(rel) {
			continue
		}
		out = append(out, rel)
	}
	return out, nil
}

// TestCsFiles are every .cs under tests/, sorted, with build output and
// sibling worktrees pruned by the walk.
func (s *Snapshot) TestCsFiles() ([]string, error) {
	files, err := s.allFiles()
	if err != nil {
		return nil, err
	}
	var out []string
	for _, rel := range files {
		if !strings.HasPrefix(rel, "tests/") || !strings.HasSuffix(rel, ".cs") {
			continue
		}
		out = append(out, rel)
	}
	return out, nil
}

// AllTestFiles are every .cs under tests/ read by the process-environment
// rule: the shared filter also excludes contrib/ segments.
func (s *Snapshot) AllTestFiles() ([]string, error) {
	files, err := s.TestCsFiles()
	if err != nil {
		return nil, err
	}
	var out []string
	for _, rel := range files {
		if isExcludedTestPath(rel) {
			continue
		}
		out = append(out, rel)
	}
	return out, nil
}

func isProductPath(rel string) bool {
	p := "/" + rel
	return !strings.Contains(p, "/obj/") &&
		!strings.Contains(p, "/bin/") &&
		!strings.Contains(p, "/tests/") &&
		!strings.Contains(p, "/contrib/") &&
		!strings.Contains(p, "/.worktrees/")
}

func isExcludedTestPath(rel string) bool {
	p := "/" + rel
	return strings.Contains(p, "/obj/") ||
		strings.Contains(p, "/bin/") ||
		strings.Contains(p, "/contrib/") ||
		strings.Contains(p, "/.worktrees/")
}

// File reads one repository-relative file once and caches the view.
func (s *Snapshot) File(rel string) (*FileView, bool) {
	rel = filepath.ToSlash(rel)
	s.fileMu.Lock()
	if cached, ok := s.byRel[rel]; ok {
		s.fileMu.Unlock()
		return cached, cached != nil
	}
	s.fileMu.Unlock()

	abs := filepath.Join(s.root, filepath.FromSlash(rel))
	data, err := os.ReadFile(abs)
	if err != nil {
		s.fileMu.Lock()
		s.byRel[rel] = nil
		s.fileMu.Unlock()
		return nil, false
	}
	view := &FileView{rel: rel, abs: abs, text: string(data)}
	s.fileMu.Lock()
	if cached, ok := s.byRel[rel]; ok {
		s.fileMu.Unlock()
		return cached, cached != nil
	}
	s.byRel[rel] = view
	s.fileMu.Unlock()
	return view, true
}

// LoadedCount is the number of distinct files successfully read so far.
func (s *Snapshot) LoadedCount() int {
	s.fileMu.Lock()
	defer s.fileMu.Unlock()
	count := 0
	for _, view := range s.byRel {
		if view != nil {
			count++
		}
	}
	return count
}
