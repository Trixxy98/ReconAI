import os

# Tests always use their own values, even when a developer's shell has .env loaded.
os.environ["AI_INTERNAL_API_KEY"] = "test-internal-key-0123456789abcdef"
os.environ["AI_RERANKER_ENABLED"] = "false"
os.environ["AI_EMBEDDING_ENABLED"] = "false"  # tests install a fake embedder; real-model tests load their own
os.environ["AI_LLM_PROVIDER"] = "disabled"  # tests install fake providers; no call leaves the machine
