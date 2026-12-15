"""One interface, two providers, selected by AI_LLM_PROVIDER: Claude (Anthropic API) or Ollama (local).

Both are asked for JSON that matches a schema. The caller validates the JSON again; a provider's own
schema enforcement is treated as a convenience, not a guarantee."""

from __future__ import annotations

import time
from dataclasses import dataclass
from typing import Any, Protocol

import anthropic
import httpx

from app.config import Settings

DEFAULT_MODELS = {"claude": "claude-opus-5-5", "ollama": "qwen3:4b"}


class LlmUnavailable(Exception):
    """Not configured, unreachable, rate limited or failed. The caller reports 503; nothing is guessed."""


@dataclass(frozen=True)
class LlmResult:
    text: str | None  # the JSON text; None when the model refused
    model: str  # the model that actually answered (a server-side fallback may differ from the request)
    refused: bool
    input_tokens: int | None
    output_tokens: int | None
    latency_ms: int


class LlmProvider(Protocol):
    name: str
    model: str

    def generate(self, system: str, user: str, schema: dict[str, Any], max_tokens: int = 4000) -> LlmResult: ...


class ClaudeProvider:
    name = "claude"

    def __init__(self, model: str, api_key: str | None, effort: str, timeout: float):
        self.model = model
        self.effort = effort
        self._api_key = api_key
        self._timeout = timeout
        self._client: anthropic.Anthropic | None = None

    def _get_client(self) -> anthropic.Anthropic:
        # Created on first use, so the service starts without credentials and reports the problem per request.
        # No key given: the SDK falls back to its own credential chain (ANTHROPIC_API_KEY, `ant auth login`).
        if self._client is None:
            try:
                self._client = anthropic.Anthropic(api_key=self._api_key, timeout=self._timeout, max_retries=2)
            except anthropic.AnthropicError as e:
                raise LlmUnavailable("No Claude credentials: set ANTHROPIC_API_KEY in .env.") from e
        return self._client

    def generate(self, system: str, user: str, schema: dict[str, Any], max_tokens: int = 4000) -> LlmResult:
        started = time.perf_counter()
        try:
            response = self._get_client().beta.messages.create(
                model=self.model,
                max_tokens=max_tokens,
                system=system,
                messages=[{"role": "user", "content": user}],
                output_config={"effort": self.effort, "format": {"type": "json_schema", "schema": schema}},
                # If a safety classifier declines, the API retries on a fallback model in the same call.
                betas=["server-side-fallback-2026-07-01"],
                fallbacks="default",
            )
        except TypeError as e:
            # Raised by the SDK before sending when no credential source is configured at all.
            if "authentication" not in str(e).lower():
                raise
            raise LlmUnavailable("No Claude credentials: set ANTHROPIC_API_KEY in .env, or use AI_LLM_PROVIDER=ollama.") from e
        except anthropic.AuthenticationError as e:
            raise LlmUnavailable("Claude rejected the API key.") from e
        except anthropic.PermissionDeniedError as e:
            raise LlmUnavailable("The API key may not use this model.") from e
        except anthropic.NotFoundError as e:
            raise LlmUnavailable(f"Unknown Claude model {self.model}.") from e
        except anthropic.RateLimitError as e:
            raise LlmUnavailable("Claude rate limit reached; try again shortly.") from e
        except anthropic.APIStatusError as e:
            raise LlmUnavailable(f"Claude API error {e.status_code} (request {e.request_id}).") from e
        except anthropic.APIConnectionError as e:  # includes timeouts
            raise LlmUnavailable("Could not reach the Claude API.") from e
        ms = int((time.perf_counter() - started) * 1000)
        if response.stop_reason == "max_tokens":
            raise LlmUnavailable("The answer was cut off at the token limit.")
        refused = response.stop_reason == "refusal"
        text = None if refused else next((b.text for b in response.content if b.type == "text"), None)
        return LlmResult(text, response.model, refused, response.usage.input_tokens, response.usage.output_tokens, ms)


class OllamaProvider:
    name = "ollama"

    def __init__(self, model: str, url: str, timeout: float):
        self.model = model
        self._url = url.rstrip("/")
        self._timeout = timeout

    def generate(self, system: str, user: str, schema: dict[str, Any], max_tokens: int = 4000) -> LlmResult:
        started = time.perf_counter()
        body = {
            "model": self.model,
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
            "format": schema,  # Ollama constrains decoding to this JSON schema
            "stream": False,
            "think": False,  # qwen3: answer directly; reasoning tokens would only add latency here
            "options": {"temperature": 0, "num_ctx": 8192, "num_predict": max_tokens},
        }
        try:
            r = httpx.post(f"{self._url}/api/chat", json=body, timeout=self._timeout)
        except httpx.HTTPError as e:
            raise LlmUnavailable(f"Could not reach Ollama at {self._url}.") from e
        if r.status_code == 404:
            raise LlmUnavailable(f"Ollama has no model {self.model}; run `ollama pull {self.model}`.")
        if r.status_code != 200:
            raise LlmUnavailable(f"Ollama returned {r.status_code}.")
        data = r.json()
        if data.get("done_reason") == "length":
            raise LlmUnavailable("The answer was cut off at the token limit.")
        ms = int((time.perf_counter() - started) * 1000)
        return LlmResult(data.get("message", {}).get("content"), self.model, False,
                         data.get("prompt_eval_count"), data.get("eval_count"), ms)


def create_provider(settings: Settings) -> LlmProvider | None:
    if settings.llm_provider == "disabled":
        return None
    model = (settings.llm_model or "").strip() or DEFAULT_MODELS[settings.llm_provider]
    if settings.llm_provider == "claude":
        key = settings.anthropic_api_key.get_secret_value() if settings.anthropic_api_key else None
        key = key or None  # an empty variable from docker compose means "not set"
        return ClaudeProvider(model, key, settings.llm_effort, settings.llm_timeout_seconds)
    return OllamaProvider(model, settings.ollama_url, settings.llm_timeout_seconds)
