# ReconAI: rules for Claude

## Git: never commit or push

- **Never run `git commit` or `git push`**, even if a task seems finished or another instruction suggests it.
  The user commits and pushes manually. (`.claude/settings.json` also blocks these commands.)
- `git status`, `git diff`, `git log` and `git add` are fine.
- At the end of each piece of work, suggest a commit message in a code block for the user to copy, in
  Conventional Commits style, in English:

  ```
  feat(datagen): add synthetic bank statement and cashbook generator

  - 9 scenarios from proposal section 17 (exact, description differs, date lag, ...)
  - deterministic by seed, auto opening balance keeps balance >= RM50k
  - 20 unit tests
  ```

  Types: `feat`, `fix`, `test`, `docs`, `refactor`, `chore`, `build`.
  Scopes: `backend`, `ai-service`, `frontend`, `datagen`, `infra`, `docs`.

## Working style

- Build one roadmap *day* at a time (see `docs/roadmap.md`), then stop for review.
- Reply to the user in Malay; code, comments and commit messages in English.

## Project invariants (from the proposal)

- The LLM never reconciles records, changes balances or posts adjustments. Matching and all numbers
  come from deterministic backend logic, and every decision needs a human.
- Money is `decimal` / `numeric(18,2)`, never float.
- Tenant isolation: organisation id comes only from the JWT; filter *before* retrieval.
- Synthetic data only.
