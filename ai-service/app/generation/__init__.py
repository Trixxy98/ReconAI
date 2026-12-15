"""LLM generation: a provider interface (Claude or a local Ollama model) and evidence-grounded answers.

The LLM only explains evidence. It never matches records, computes balances or posts anything, and every
citation and number in its output is checked against the evidence it was given (answer.py)."""
