package main

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"strings"
)

const (
	serverName         = "harbor-insights"
	serverVersion      = "0.3.0"
	defaultMCPProtocol = "2024-11-05"
	maxMCPMessageBytes = 8 << 20
)

type rpcRequest struct {
	JSONRPC string          `json:"jsonrpc"`
	ID      json.RawMessage `json:"id,omitempty"`
	Method  string          `json:"method"`
	Params  json.RawMessage `json:"params,omitempty"`
}

type rpcError struct {
	Code    int    `json:"code"`
	Message string `json:"message"`
}

type rpcResponse struct {
	JSONRPC string          `json:"jsonrpc"`
	ID      json.RawMessage `json:"id"`
	Result  any             `json:"result,omitempty"`
	Error   *rpcError       `json:"error,omitempty"`
}

func isNotificationID(id json.RawMessage) bool {
	trimmed := strings.TrimSpace(string(id))
	return trimmed == "" || trimmed == "null"
}

func writeRPCResponse(w io.Writer, resp rpcResponse) error {
	if resp.JSONRPC == "" {
		resp.JSONRPC = "2.0"
	}
	if len(resp.ID) == 0 {
		resp.ID = json.RawMessage("null")
	}
	data, err := json.Marshal(resp)
	if err != nil {
		return err
	}
	_, err = w.Write(append(data, '\n'))
	return err
}

func serveMCP(ctx context.Context, in io.Reader, out io.Writer, env EnvConfig) error {
	reader := bufio.NewReaderSize(in, 64*1024)
	for {
		line, readErr := readMCPLine(reader)
		if readErr != nil && len(line) == 0 {
			if errors.Is(readErr, io.EOF) {
				return nil
			}
			return readErr
		}
		trimmed := strings.TrimSpace(string(line))
		if trimmed != "" {
			if err := handleMCPMessage(ctx, []byte(trimmed), out, env); err != nil {
				return err
			}
		}
		if readErr != nil {
			if errors.Is(readErr, io.EOF) {
				return nil
			}
			return readErr
		}
	}
}

func readMCPLine(r *bufio.Reader) ([]byte, error) {
	var buf []byte
	for {
		chunk, err := r.ReadSlice('\n')
		buf = append(buf, chunk...)
		if len(buf) > maxMCPMessageBytes {
			return nil, fmt.Errorf("MCP message exceeds %d bytes", maxMCPMessageBytes)
		}
		if err == bufio.ErrBufferFull {
			continue
		}
		if err != nil {
			return buf, err
		}
		return buf, nil
	}
}

func handleMCPMessage(ctx context.Context, message []byte, out io.Writer, env EnvConfig) error {
	// Support Content-Length framed peers as well as newline-delimited stdio.
	text := string(message)
	if strings.HasPrefix(strings.ToLower(text), "content-length:") {
		return nil
	}
	var req rpcRequest
	if err := json.Unmarshal(message, &req); err != nil {
		return writeRPCResponse(out, rpcResponse{ID: json.RawMessage("null"), Error: &rpcError{Code: -32700, Message: "parse error: " + err.Error()}})
	}
	notification := isNotificationID(req.ID)
	if req.Method == "" {
		if notification {
			return nil
		}
		return writeRPCResponse(out, rpcResponse{ID: req.ID, Error: &rpcError{Code: -32600, Message: "invalid request: missing method"}})
	}
	var result any
	var rpcErr *rpcError
	switch req.Method {
	case "initialize":
		result = mcpInitialize(req.Params)
	case "notifications/initialized", "notifications/cancelled", "notifications/roots/list_changed":
		return nil
	case "ping":
		result = map[string]any{}
	case "tools/list":
		result = map[string]any{"tools": allToolSpecs()}
	case "tools/call":
		result, rpcErr = mcpToolsCall(ctx, req.Params, env)
	default:
		if strings.HasPrefix(req.Method, "notifications/") {
			return nil
		}
		rpcErr = &rpcError{Code: -32601, Message: "method not found: " + req.Method}
	}
	if notification {
		return nil
	}
	if rpcErr != nil {
		return writeRPCResponse(out, rpcResponse{ID: req.ID, Error: rpcErr})
	}
	return writeRPCResponse(out, rpcResponse{ID: req.ID, Result: result})
}

func mcpInitialize(params json.RawMessage) map[string]any {
	protocol := defaultMCPProtocol
	if len(params) > 0 {
		var p struct {
			ProtocolVersion string `json:"protocolVersion"`
		}
		if err := json.Unmarshal(params, &p); err == nil && strings.TrimSpace(p.ProtocolVersion) != "" {
			protocol = strings.TrimSpace(p.ProtocolVersion)
		}
	}
	return map[string]any{
		"protocolVersion": protocol,
		"capabilities": map[string]any{
			"tools": map[string]any{},
		},
		"serverInfo": map[string]any{
			"name":    serverName,
			"version": serverVersion,
		},
		"instructions": "Read-only local observability for Harbor agents. Tools: sessions_stats (OpenCode SQLite usage), session_notes (read-only session-tree notes list/read with caller identity from _meta), notes_search (FTS5 search over a derived local notes cache within caller project/session scope), subagent_activity (recent child sessions, activity signal, redacted last tool summary), subagent_trace (bounded read-only action trace with phases, CI/PR/cleanup signals, failures, flags), worktree_status (read-only git worktree status/diffstat), pr_status (GitHub pull request, check, and changed-file status via GET), ci_run_status (GitHub Actions runs/jobs), ci_failure_findings (trimmed failed job error excerpts), project_affected (project-graph.json reverse-reference closure with conservative fallback). Successful tool output is JSON text; failures return isError with a message. No message contents or secrets are returned.",
	}
}

func mcpToolsCall(ctx context.Context, params json.RawMessage, env EnvConfig) (any, *rpcError) {
	var p struct {
		Name      string         `json:"name"`
		Arguments map[string]any `json:"arguments"`
		Meta      map[string]any `json:"_meta"`
	}
	if len(params) > 0 {
		if err := json.Unmarshal(params, &p); err != nil {
			return nil, &rpcError{Code: -32602, Message: "invalid params: " + err.Error()}
		}
	}
	if strings.TrimSpace(p.Name) == "" {
		return nil, &rpcError{Code: -32602, Message: "invalid params: tool name is required"}
	}
	if !isKnownTool(p.Name) {
		return nil, &rpcError{Code: -32602, Message: "unknown tool: " + p.Name}
	}
	callEnv := env
	if caller := argString(p.Meta, sessionNotesMetaKey); caller != "" {
		callEnv.CallerSessionID = caller
	} else if caller := argString(p.Meta, "ai.opencode/sessionId"); caller != "" {
		callEnv.CallerSessionID = caller
	}
	value, err := callTool(ctx, p.Name, p.Arguments, callEnv)
	if err != nil {
		return toolErrorResult(err), nil
	}
	maxChars := argInt(p.Arguments, "maxOutputChars", defaultMaxOutputChars)
	result, err := boundedToolResultText(value, maxChars)
	if err != nil {
		return toolErrorResult(fmt.Errorf("encode tool result: %w", err)), nil
	}
	return result, nil
}

func isKnownTool(name string) bool {
	for _, spec := range allToolSpecs() {
		if spec.Name == name {
			return true
		}
	}
	return false
}
