// Package restoreruntimes relinks the native runtime assets omitted from the
// restored build-output cache.
//
// The cache carries managed outputs and apphosts but drops the duplicated
// runtimes/<rid>/native files, which are copies of NuGet package assets. The
// restored project outputs name the package path and asset for both CI RIDs
// in their <Assembly>.deps.json files; this helper hardlinks them back and
// downloads only packages the restored NuGet cache does not hold.
package restoreruntimes

import (
	"archive/zip"
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"sync"
	"time"

	"harbor.local/gates/internal/gate"
)

const toolName = "restore-runtimes"

var (
	solutionRe   = regexp.MustCompile(`<Project\s+Path="([^"]+)"`)
	solutionList = []string{"Harbor.slnx", "Harbor.Samples.slnx"}
	httpClient   = &http.Client{Timeout: 30 * time.Second}
)

type targetEntry struct {
	RuntimeTargets map[string]json.RawMessage `json:"runtimeTargets"`
}

type libraryEntry struct {
	Type string `json:"type"`
	Path string `json:"path"`
}

type depsFile struct {
	Targets   map[string]map[string]targetEntry `json:"targets"`
	Libraries map[string]libraryEntry           `json:"libraries"`
}

type packageRef struct {
	name    string
	version string
	path    string
}

type linkJob struct {
	source      string
	destination string
}

type assetRequest struct {
	pkg   packageRef
	asset string
	dest  string
}

// Run is the helper entry point.
func Run(args []string) int {
	repo := "."
	nuget := os.Getenv("NUGET_PACKAGES")
	selfTest := false
	for i := 0; i < len(args); i++ {
		switch args[i] {
		case "--repo":
			if i+1 >= len(args) {
				fmt.Fprintln(os.Stderr, "unknown argument: --repo needs a path")
				return gate.Broken
			}
			i++
			repo = args[i]
		case "--nuget":
			if i+1 >= len(args) {
				fmt.Fprintln(os.Stderr, "unknown argument: --nuget needs a path")
				return gate.Broken
			}
			i++
			nuget = args[i]
		case "--self-test":
			selfTest = true
		default:
			fmt.Fprintf(os.Stderr, "unknown argument: %s\n", args[i])
			return gate.Broken
		}
	}
	if selfTest {
		return selfTestRun()
	}
	if nuget == "" {
		fmt.Fprintln(os.Stderr, "restore-runtimes: --nuget or NUGET_PACKAGES is required")
		return gate.Broken
	}
	absoluteRepo, err := filepath.Abs(repo)
	if err != nil {
		fmt.Fprintf(os.Stderr, "restore-runtimes: %v\n", err)
		return gate.Broken
	}
	absoluteNuget, err := filepath.Abs(nuget)
	if err != nil {
		fmt.Fprintf(os.Stderr, "restore-runtimes: %v\n", err)
		return gate.Broken
	}
	tempRoot, err := os.MkdirTemp(tempBase(), "ci-runtimes-")
	if err != nil {
		fmt.Fprintf(os.Stderr, "restore-runtimes: %v\n", err)
		return gate.Broken
	}
	defer os.RemoveAll(tempRoot)

	out, err := restore(absoluteRepo, absoluteNuget, tempRoot, true)
	if err != nil {
		fmt.Fprintf(os.Stderr, "restore-runtimes: %v\n", err)
		return gate.Broken
	}
	fmt.Printf("[%s] linked %d cached + %d downloaded native asset(s) from %d package(s), missing %d\n",
		toolName, out.linkedCached, out.linkedDownloaded, out.packages, out.missing)
	if out.missing > 0 {
		fmt.Fprintf(os.Stderr, "restore-runtimes: %d native asset(s) missing\n", out.missing)
		return gate.Red
	}
	return gate.Green
}

type result struct {
	linkedCached     int
	linkedDownloaded int
	packages         int
	missing          int
}

func tempBase() string {
	if value := os.Getenv("RUNNER_TEMP"); value != "" {
		return value
	}
	return os.TempDir()
}

func projectDirs(repo string) ([]string, error) {
	seen := map[string]bool{}
	var dirs []string
	for _, name := range solutionList {
		data, err := os.ReadFile(filepath.Join(repo, name))
		if err != nil {
			if os.IsNotExist(err) {
				continue
			}
			return nil, err
		}
		for _, match := range solutionRe.FindAllStringSubmatch(string(data), -1) {
			project := filepath.Join(repo, filepath.FromSlash(match[1]))
			dir := filepath.Dir(filepath.Clean(project))
			if !seen[dir] {
				seen[dir] = true
				dirs = append(dirs, dir)
			}
		}
	}
	sort.Strings(dirs)
	return dirs, nil
}

func restore(repo, nuget, tempRoot string, allowDownload bool) (result, error) {
	var out result
	dirs, err := projectDirs(repo)
	if err != nil {
		return out, err
	}
	var cacheLinks []linkJob
	var requests []assetRequest
	needed := map[packageRef]map[string]bool{}
	destinations := map[string]bool{}

	for _, dir := range dirs {
		binDir := filepath.Join(dir, "bin", "Release", "net11.0")
		if info, err := os.Stat(binDir); err != nil || !info.IsDir() {
			continue
		}
		depsMatches, err := filepath.Glob(filepath.Join(binDir, "*.deps.json"))
		if err != nil {
			return out, err
		}
		for _, depsPath := range depsMatches {
			data, err := os.ReadFile(depsPath)
			if err != nil {
				return out, err
			}
			var deps depsFile
			if err := json.Unmarshal(data, &deps); err != nil {
				continue
			}
			targetName := ""
			for name := range deps.Targets {
				if strings.HasPrefix(name, ".NETCoreApp,Version=") {
					targetName = name
					break
				}
			}
			if targetName == "" {
				continue
			}
			for libraryKey, entry := range deps.Targets[targetName] {
				parts := strings.SplitN(libraryKey, "/", 2)
				if len(parts) != 2 {
					continue
				}
				lib, ok := deps.Libraries[libraryKey]
				if !ok || lib.Type != "package" {
					continue
				}
				pkgPath := lib.Path
				if pkgPath == "" {
					pkgPath = strings.ToLower(parts[0]) + "/" + parts[1]
				}
				if strings.Contains(pkgPath, "..") || filepath.IsAbs(pkgPath) {
					continue
				}
				pkg := packageRef{name: parts[0], version: parts[1], path: pkgPath}
				for asset := range entry.RuntimeTargets {
					pieces := strings.Split(asset, "/")
					if len(pieces) < 4 || pieces[0] != "runtimes" || pieces[2] != "native" {
						continue
					}
					if pieces[1] != "linux-x64" && pieces[1] != "linux-arm64" {
						continue
					}
					if strings.Contains(asset, "..") || filepath.IsAbs(asset) {
						continue
					}
					dest := filepath.Join(binDir, filepath.FromSlash(asset))
					if destinations[dest] {
						continue
					}
					if _, err := os.Lstat(dest); err == nil {
						continue
					}
					destinations[dest] = true
					source := filepath.Join(nuget, filepath.FromSlash(pkgPath), filepath.FromSlash(asset))
					if info, err := os.Stat(source); err == nil && !info.IsDir() {
						cacheLinks = append(cacheLinks, linkJob{source: source, destination: dest})
						continue
					}
					if needed[pkg] == nil {
						needed[pkg] = map[string]bool{}
					}
					needed[pkg][asset] = true
					requests = append(requests, assetRequest{pkg: pkg, asset: asset, dest: dest})
				}
			}
		}
	}

	for _, job := range cacheLinks {
		if err := place(job.source, job.destination); err != nil {
			return out, err
		}
		out.linkedCached++
	}
	if len(requests) == 0 {
		return out, nil
	}
	if !allowDownload {
		out.missing = len(requests)
		return out, nil
	}
	fetched := fetchPackages(needed, tempRoot)
	out.packages = len(fetched)
	for _, request := range requests {
		source := filepath.Join(tempRoot, filepath.FromSlash(request.pkg.path), filepath.FromSlash(request.asset))
		if _, err := os.Stat(source); err != nil {
			out.missing++
			continue
		}
		if err := place(source, request.dest); err != nil {
			return out, err
		}
		out.linkedDownloaded++
	}
	return out, nil
}

func fetchPackages(needed map[packageRef]map[string]bool, tempRoot string) []packageRef {
	workers := 8
	sem := make(chan struct{}, workers)
	var wait sync.WaitGroup
	var mutex sync.Mutex
	var fetched []packageRef
	for pkg, assets := range needed {
		pkg := pkg
		assetsList := make([]string, 0, len(assets))
		for asset := range assets {
			assetsList = append(assetsList, asset)
		}
		sort.Strings(assetsList)
		wait.Add(1)
		go func() {
			defer wait.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			if fetchPackage(pkg, assetsList, tempRoot) {
				mutex.Lock()
				fetched = append(fetched, pkg)
				mutex.Unlock()
			}
		}()
	}
	wait.Wait()
	return fetched
}

func fetchPackage(pkg packageRef, assets []string, tempRoot string) bool {
	name := strings.ToLower(pkg.name)
	version := strings.ToLower(pkg.version)
	url := fmt.Sprintf("https://api.nuget.org/v3-flatcontainer/%s/%s/%s.%s.nupkg", name, version, name, version)
	response, err := httpClient.Get(url)
	if err != nil {
		return false
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return false
	}
	body, err := io.ReadAll(response.Body)
	if err != nil {
		return false
	}
	archive, err := zip.NewReader(bytes.NewReader(body), int64(len(body)))
	if err != nil {
		return false
	}
	files := make(map[string]*zip.File, len(archive.File))
	for _, file := range archive.File {
		files[file.Name] = file
	}
	wrote := false
	for _, asset := range assets {
		file := files[asset]
		if file == nil {
			continue
		}
		reader, err := file.Open()
		if err != nil {
			continue
		}
		payload, err := io.ReadAll(reader)
		reader.Close()
		if err != nil {
			continue
		}
		target := filepath.Join(tempRoot, filepath.FromSlash(pkg.path), filepath.FromSlash(asset))
		if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
			continue
		}
		if err := os.WriteFile(target, payload, 0o644); err != nil {
			continue
		}
		wrote = true
	}
	return wrote
}

func place(source, destination string) error {
	if err := os.MkdirAll(filepath.Dir(destination), 0o755); err != nil {
		return err
	}
	if _, err := os.Lstat(destination); err == nil {
		return nil
	}
	if err := os.Link(source, destination); err == nil {
		return nil
	}
	input, err := os.Open(source)
	if err != nil {
		return err
	}
	defer input.Close()
	info, err := input.Stat()
	if err != nil {
		return err
	}
	output, err := os.OpenFile(destination, os.O_WRONLY|os.O_CREATE|os.O_TRUNC, info.Mode().Perm())
	if err != nil {
		return err
	}
	if _, err := io.Copy(output, input); err != nil {
		output.Close()
		return err
	}
	return output.Close()
}
