package main

import (
	"fmt"
	"io"
	"sort"
)

func WriteStats(w io.Writer, g *Graph, top int) {
	if top < 0 {
		top = 0
	}
	fanIn := map[string]int{}
	fanOut := map[string]int{}
	for _, p := range g.Projects {
		fanOut[p.Name] = len(p.References)
		for _, ref := range p.References {
			fanIn[ref]++
		}
	}
	solution := g.Stats.SolutionProjects
	if solution == 0 {
		solution = len(g.Projects)
	}
	fmt.Fprintf(w, "Agent map schema v%d, generated from %s\n", g.Version, displaySHA(g.GeneratedFrom))
	fmt.Fprintf(w, "Projects: %d (solution rows: %d)\n", len(g.Projects), solution)
	fmt.Fprintf(w, "Tests: %d\n", len(g.Tests))
	fmt.Fprintf(w, "Unresolved references: %d; conditional references: %d\n", len(g.Unresolved), len(g.Conditional))
	fmt.Fprintf(w, "Skipped contrib references: %d\n", len(g.SkippedContrib))
	fmt.Fprintf(w, "Conservative fallback required: %t\n", g.Conservative || len(g.Unresolved) > 0)

	fmt.Fprintln(w, "\nTop fan-in (direct dependents):")
	writeRanking(w, g.Projects, fanIn, top)
	fmt.Fprintln(w, "\nTop fan-out (direct dependencies):")
	writeRanking(w, g.Projects, fanOut, top)

	fmt.Fprintln(w, "\nTest mapping:")
	tests := append([]TestProject(nil), g.Tests...)
	sort.Slice(tests, func(i, j int) bool { return tests[i].Name < tests[j].Name })
	for _, t := range tests {
		refs := "none"
		if len(t.References) > 0 {
			refs = joinNames(t.References)
		}
		fmt.Fprintf(w, "  %s -> %s\n", t.Name, refs)
	}
}

func writeRanking(w io.Writer, projects []Project, metric map[string]int, top int) {
	if len(projects) == 0 || top == 0 {
		fmt.Fprintln(w, "  (none)")
		return
	}
	names := make([]string, 0, len(projects))
	seen := map[string]bool{}
	for _, p := range projects {
		if !seen[p.Name] {
			seen[p.Name] = true
			names = append(names, p.Name)
		}
	}
	sort.Slice(names, func(i, j int) bool {
		mi, mj := metric[names[i]], metric[names[j]]
		if mi != mj {
			return mi > mj
		}
		return names[i] < names[j]
	})
	if top > len(names) {
		top = len(names)
	}
	for _, name := range names[:top] {
		fmt.Fprintf(w, "  %4d  %s\n", metric[name], name)
	}
}

func displaySHA(sha string) string {
	if sha == "" {
		return "(not a git checkout)"
	}
	if len(sha) > 12 {
		return sha[:12]
	}
	return sha
}

func joinNames(names []string) string {
	out := ""
	for i, n := range names {
		if i > 0 {
			out += ", "
		}
		out += n
	}
	return out
}
