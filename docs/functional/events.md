# Events page (`/eventos`)

Shows the upcoming official speedcubing competitions (WCA) so members and visitors can find the next one.

## What the page shows

- **Madrid** section first, then **España** (all Spanish competitions, including the Madrid ones). Two links at the top jump to each section.
- Per competition: name (link to its WCA page), start date and city. Competitions are ordered by start date.
- Competitions that already finished and cancelled competitions are never shown. A competition that is in progress stays visible until its last day.
- "Última actualización": when the list was last refreshed from the WCA.
- A link to the full competition list on the WCA website.
- Empty section: "No hay competiciones próximas." If the data cannot be loaded: "No se han podido cargar las competiciones. Inténtalo de nuevo en unos minutos."

## How fresh is it

The list is refreshed from the WCA **every night at 01:15 (Madrid time)**. The website keeps the result for a few minutes, so a new competition can take up to about 15 minutes to appear after a refresh. Nobody edits this list by hand.

The first time a competition is seen, an internal "competition announced" event is recorded; a later task will use it to notify members.

## What counts as "Madrid" (Q-010, confirmed by the board 2026-12-14)

A competition is Madrid when its WCA city contains the word "Madrid" (so `Madrid` and `El Vellón, Madrid` count, `Madridejos, Toledo` does not). This means the **whole Comunidad de Madrid**, not only the municipality, which is what the board confirmed on 2026-12-14. Changing it would only need a configuration change (`Wca:MadridKeywords`).

See the technical details in [WCA integration](../technical/wca-integration.md) and [web frontend](../technical/web-frontend.md).
