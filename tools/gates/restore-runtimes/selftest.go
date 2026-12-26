package restoreruntimes

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"harbor.local/gates/internal/gate"
)

const fixtureDeps = `{
  "targets": {
    ".NETCoreApp,Version=v11.0": {
      "demo.native/1.0.0": {
        "runtimeTargets": {
          "runtimes/linux-x64/native/libdemo.so": {"rid": "linux-x64", "assetType": "native"},
          "runtimes/linux-arm64/native/libdemo.so": {"rid": "linux-arm64", "assetType": "native"},
          "runtimes/win-x64/native/demo.dll": {"rid": "win-x64", "assetType": "native"}
        }
      }
    }
  },
  "libraries": {
    "demo.native/1.0.0": {"type": "package", "path": "demo.native/1.0.0"}
  }
}`

func writeFixtureFile(path, content string) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	return os.WriteFile(path, []byte(content), 0o644)
}

func selfTestRun() int {
	fail := func(format string, args ...any) int {
		fmt.Fprintf(os.Stderr, "restore-runtimes self-test: "+format+"\n", args...)
		return gate.Red
	}
	root, err := os.MkdirTemp("", "harbor-restore-runtimes-")
	if err != nil {
		return fail("%v", err)
	}
	defer os.RemoveAll(root)

	repo := filepath.Join(root, "repo")
	nuget := filepath.Join(root, "nuget")
	temp := filepath.Join(root, "temp")
	if err := writeFixtureFile(filepath.Join(repo, "Harbor.slnx"),
		`<Solution><Project Path="tests/Example.Tests/Example.Tests.csproj" /></Solution>`); err != nil {
		return fail("%v", err)
	}
	binDir := filepath.Join(repo, "tests/Example.Tests/bin/Release/net11.0")
	if err := writeFixtureFile(filepath.Join(binDir, "Example.Tests.deps.json"), fixtureDeps); err != nil {
		return fail("%v", err)
	}
	for _, rid := range []string{"linux-x64", "linux-arm64"} {
		if err := writeFixtureFile(
			filepath.Join(nuget, "demo.native/1.0.0/runtimes", rid, "native/libdemo.so"),
			"native-"+rid,
		); err != nil {
			return fail("%v", err)
		}
	}

	out, err := restore(repo, nuget, temp, false)
	if err != nil {
		return fail("restore failed: %v", err)
	}
	if out.linkedCached != 2 || out.missing != 0 {
		return fail("expected 2 cached links and no missing assets, got %+v", out)
	}
	for _, rid := range []string{"linux-x64", "linux-arm64"} {
		path := filepath.Join(binDir, "runtimes", rid, "native/libdemo.so")
		data, err := os.ReadFile(path)
		if err != nil {
			return fail("missing restored asset %s: %v", path, err)
		}
		if string(data) != "native-"+rid {
			return fail("%s has content %q", path, string(data))
		}
	}
	win := filepath.Join(binDir, "runtimes/win-x64/native/demo.dll")
	if _, err := os.Stat(win); err == nil {
		return fail("non-CI RID asset was restored at %s", win)
	}

	// A missing asset must be reported as missing when downloading is not
	// allowed, so the failure path is reachable without the network.
	missingPackage := strings.ReplaceAll(fixtureDeps, "demo.native/1.0.0", "absent.native/2.0.0")
	missingDir := filepath.Join(repo, "src/Absent/bin/Release/net11.0")
	if err := writeFixtureFile(filepath.Join(missingDir, "Absent.deps.json"), missingPackage); err != nil {
		return fail("%v", err)
	}
	if err := writeFixtureFile(filepath.Join(repo, "Harbor.Samples.slnx"),
		`<Solution><Project Path="src/Absent/Absent.csproj" /></Solution>`); err != nil {
		return fail("%v", err)
	}
	missingOut, err := restore(repo, nuget, temp, false)
	if err != nil {
		return fail("missing-asset restore failed: %v", err)
	}
	if missingOut.missing != 2 {
		return fail("expected one missing asset, got %+v", missingOut)
	}
	fmt.Println("restore-runtimes self-test: passed")
	return gate.Green
}
