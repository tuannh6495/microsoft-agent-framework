# Agent API

A small agent built with **Microsoft Agent Framework** (the successor to Semantic Kernel and AutoGen)
on ASP.NET Core / .NET 10, with tool calling, memory management and multi-turn conversation.

## Run

Get a free key at <https://aistudio.google.com/apikey>, then from the repository root:

```powershell
dotnet user-secrets set "Llm:ApiKey" "<your-key>" --project src\AgentApi
dotnet run --project src\AgentApi
```

Chat UI: <http://localhost:5251/> · API explorer: <http://localhost:5251/scalar/v1> · OpenAPI:
`/openapi/v1.json` · sample requests: [AgentApi.http](src/AgentApi/AgentApi.http).

The `GEMINI_API_KEY` environment variable also works. On the free tier Google may use prompts and
responses to improve its products, so do not send sensitive data.

Free-tier quotas are per model and can be small (`gemini-3.8-flash` allows 20 requests a day, and a turn
that calls a tool uses at least two). A 429 response means the quota is used up; see
<https://aistudio.google.com/rate-limit>.

## Using the chat page

1. **Tên user** (`demo` by default) selects whose long-term memory is used. It is not a login.
2. Type a message and press Enter (Shift+Enter for a new line), or click an example.
3. Lines starting with 🔧 show the tools the agent called.
4. **Chat mới** starts an empty conversation; remembered facts are kept.
5. **Bộ nhớ** lists the facts remembered about the user and can erase them.

## API

| Method | Path | Purpose |
|---|---|---|
| POST | `/api/chat` | `{ userId, message, sessionId? }` → `{ sessionId, reply, toolCalls }` |
| POST | `/api/chat/stream` | Same input, server-sent events: `session`, `tool`, `delta`, `done`, `error` |
| GET / DELETE | `/api/sessions/{sessionId}` | Read or delete a conversation |
| GET / DELETE | `/api/users/{userId}/memories` | Read or erase long-term facts |
| GET | `/health` | Liveness (does not call the model) |

Errors are Problem Details: 400 invalid input, 404 unknown session, 429 provider rate limit,
502 provider failure, 503 model not configured.

## How it works

- **Agent:** [AgentService](src/AgentApi/Agents/AgentService.cs) wraps a `ChatClientAgent`.
  The tool loop is capped at 8 iterations per request.
- **Tools:** `get_current_time`, `calculate`, `get_weather` (simulated data), `remember`, `forget`.
- **Short-term memory:** one serialized `AgentSession` per `sessionId`, held in process with a sliding
  expiry. Only the latest `Agent:MaxHistoryMessages` messages are kept; tool call messages from earlier
  turns are compacted away. A failed turn leaves the history unchanged.
- **Long-term memory:** facts per `userId`, saved to `Agent:MemoryFile` and injected before every run
  by [UserMemoryProvider](src/AgentApi/Memory/UserMemoryProvider.cs). At most 50 facts per user.

## Configuration

| Key | Default |
|---|---|
| `Llm:Provider` | `Gemini` (or `OpenAI` for any OpenAI-compatible API) |
| `Llm:Model` | `gemini-3.5-flash-lite` |
| `Llm:ApiKey`, `Llm:Endpoint` | unset |
| `Agent:MaxHistoryMessages` | `20` |
| `Agent:SessionIdleMinutes` | `60` |
| `Agent:MemoryFile` | `data/memories.json` |

Example, OpenRouter instead of Gemini:

```powershell
$env:Llm__Provider = "OpenAI"
$env:Llm__Endpoint = "https://openrouter.ai/api/v1"
$env:Llm__Model    = "<a model that supports tool calling>"
$env:Llm__ApiKey   = "<key>"
```

## Test

```powershell
dotnet test
```

Tests use a scripted chat client, so they need no key or network.

## Deploy with Docker (inside WSL)

From PowerShell in the repository root, with Docker Engine installed in the default WSL distro:

```powershell
wsl --cd $PWD -e docker build -t agent-api .

# Pass the key from user secrets through the environment, not on the command line.
$id = "60b2f7b3-a5f2-4cad-9ef4-21bd32c11bee"
$env:GEMINI_API_KEY = (Get-Content "$env:APPDATA\Microsoft\UserSecrets\$id\secrets.json" -Raw | ConvertFrom-Json).'Llm:ApiKey'
$env:WSLENV = "GEMINI_API_KEY"
wsl -e docker run -d --name agent-api --restart unless-stopped -p 127.0.0.1:8080:8080 -e GEMINI_API_KEY -v agent-data:/app/data agent-api
```

Open <http://localhost:8080/>. WSL stops an idle distro, and the container with it, so keep a
WSL terminal open (or run `wsl --exec sleep infinity`). Logs: `wsl -e docker logs -f agent-api`.
Remove: `wsl -e docker rm -f agent-api`.

## Limits to fix before exposing it publicly

- There is **no authentication**: `userId` is taken on trust, so anyone who can reach the API can read or
  erase that user's memory and spend your model quota. Add authentication and derive `userId` from it.
- Sessions live in one process and are lost on restart; use a shared store before scaling out.
- The API explorer is enabled in every environment.
