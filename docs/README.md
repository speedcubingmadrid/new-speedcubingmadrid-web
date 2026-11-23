# AMS web — documentation

Living documentation of the new Asociación Madrileña de Speedcubing (AMS) web. It is updated **in the same change** as the code it describes (see [CLAUDE.md](../CLAUDE.md)). Written in English; the website itself is in Spanish.

| Section | What it answers |
| --- | --- |
| [Functional](functional/README.md) | What the system does for visitors, members, guardians and the board; legal texts: [legal.md](functional/legal.md) |
| [Technical](technical/README.md) | How it is built, configured, deployed and operated |
| [Changelog](changelog.md) | What changed and when |

Planning material (not product docs):
- [Development guide](../initial-docs/dev-guide/README.md) — step-by-step build plan, decisions and open questions.
- Spanish baseline specs in [`initial-docs/`](../initial-docs/) — frozen starting point; where they differ from these docs, these docs win.

## Writing rules
- One topic per file; link instead of duplicating; keep files under ~400 lines.
- Every file must be linked from the README of its section (and that from this page).
- Diagrams in Mermaid. No secrets, no real personal data.
- State the current behaviour (present tense); history goes to the changelog.
