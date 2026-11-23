# AMS web — documentation

Living documentation of the new Asociación Madrileña de Speedcubing (AMS) web. It is updated **in the same change** as the code it describes. Written in English; the website itself is in Spanish.

| Section | What it answers |
| --- | --- |
| [Functional](functional/README.md) | What the system does for visitors, members, guardians and the board; legal texts: [legal.md](functional/legal.md) |
| [Technical](technical/README.md) | How it is built, configured, deployed and operated |

Planning material (not product docs) is kept locally and is not published: the Spanish baseline specs, the development guide (decisions `D-xxx`, open questions `Q-xxx`, user inputs `U-xx`, infra review items `IR-xx`) and the changelog. Where they differ from these docs, these docs win.

## Writing rules
- One topic per file; link instead of duplicating; keep files under ~400 lines.
- Every file must be linked from the README of its section (and that from this page).
- Diagrams in Mermaid. No secrets, no real personal data.
- State the current behaviour (present tense); history goes to the changelog.
