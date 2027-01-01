# Liga AMS

The Liga AMS ranks the association's members by their results in Madrid competitions, in divisions, over a season. The
rules are the reglamento's; how they are computed is in [the technical page](../technical/league.md). This page covers the
board's screens (panel, "Liga AMS" and "Familiares"), the public pages and "Mi cuenta".

## Seasons

- **Liga AMS** (board) lists the seasons with their dates, state (En preparación, En curso, Cerrándose, Cerrada), number
  of participants and competitions.
- **Nueva temporada** asks for:
  - a code (it goes in the public address, e.g. `2027`) and a name;
  - the first and last day;
  - N (most people per division), X (most points per competition, between half of N and N − 1; it is also the fewest
    people a division can have) and the most points of Familiares;
  - the WCA events that count, for the Liga and for Familiares.
- While the season has not started, **Editar** changes any of this.

## Starting a season

1. Add the competitions (see below). They can also be added later, and the nightly job adds the Madrid ones by itself.
2. **Calcular la propuesta de inicio.** It runs in the background (a few seconds per new participant, because it asks the
   WCA for each person's ranks). The banner at the top shows that it is running and then the result: participants, the
   size of each division and the Familiares participants.
   - Participants are the members on the first day (or today, if it has passed) with a WCA ID, the WCA knows them and they
     are not marked "no participa".
   - Everyone goes to the division they earned at the close of the last season they played. New people go where their SOR
     AMS puts them.
   - Familiares: who was in it last season stays, plus the requests approved for this season (or earlier); someone whose
     request to leave was approved goes back to the division of the last Liga season they played (or where their SOR AMS
     puts them).
   - **Reequilibrar por SOR AMS** ignores the previous divisions and orders everyone by SOR AMS.
   - Familiares is held only with 3 or more participants.
3. Check the proposed divisions below. Recalculate as often as needed.
4. **Empezar la temporada** (after a confirmation; it asks to confirm your sign-in if it is older than 15 minutes). Only
   one season can be running at a time.

## Competitions

- The list offers the Madrid competitions inside the season dates; any other can be added by its WCA identifier. It must
  start inside the season and not be cancelled.
- Each competition has a category: Bronce (points × 1), Plata (× 2) or Oro (× 3). It can be changed at any time. If the
  competition was already processed, its points are recalculated at once (in the background); if another action of the
  season is running, the nightly job does it, and the list says "Categoría cambiada: los puntos se recalculan".
- **Procesar** (running season) takes the results from the WCA and gives the points. It fails with a clear message when
  the WCA has not published the results yet. Only people who were members on the competition's first day score.
- **Reprocesar** recomputes from the stored results. **Descargar de nuevo** fetches them again from the WCA, for when the
  WCA has corrected them.
- **Resultados** shows each division: position in the division (ties marked), name, SOR, overall position and points.
  Equal SOR share the shown position ("empate"), but the points follow the season SOR AMS (the better one gets the
  higher place's points). With the same SOR and the same SOR AMS ("empate total") all of them get the points of the
  highest place they share and the places below give points to nobody (board decision 2026-12-31): two people tied 2nd
  with X = 6 in Oro get 15 each, the 12 of 3rd place go to nobody and the next person gets the 9 of 4th place.
- **Quitar** takes a competition out of the season and its points out of the standings. The nightly job does not add it again.

## Every night

The **proceso nocturno** runs every day at 01:45 (after the competitions list and the WCA ID check are refreshed):

- **Madrid competitions are added by themselves** to the seasons in preparation and the running one, as **Bronce** (the
  board can change it). A competition goes to the season whose dates include its **first day** (only the start date
  counts: one that starts the day before the season and ends inside it does not belong to it). Cancelled ones are not
  added.
  A competition the board took out (**Quitar**) is not added again; adding it by hand brings it back.
- **Members join the running season by themselves**: a member with a WCA ID who is not taking part (and not marked "no
  participa") enters with their SOR AMS, calculated with the season's start rankings. Someone who played before goes back
  to the division they earned (at most the last one); someone new goes where their SOR AMS puts them; Familiares when an
  approved request or their last season says so. They get an e-mail ("Ya participas en la Liga AMS", with the division;
  for minors, to their guardians).
- They score **every competition of the season that started when they were already a member**, also those already
  held: when someone joins, every processed competition is recalculated, and the others' positions and points change
  with it.
- Someone whose account no longer has a WCA ID leaves the running season (their results go; their manual adjustments
  come back if they return). A changed WCA ID leaves and joins again with the new one.
- **Category changes**: a processed competition whose category the board changed and that could not be recalculated at
  that moment is recalculated.
- **Finished competitions are processed by themselves**: the day after they end, when the WCA has published the results. If the results are not there yet, or the WCA does not answer, it tries again the next
  night.
- Each night shows in the season as the action "Proceso nocturno", with what it did. It does not run if a board action of
  that season is in progress at that moment (it runs the next night).

## During the season

- **Clasificación**: each division with position, points, SOR AMS and, once the close proposal exists, who goes up or down.
- **Ajustar puntos**: adds or subtracts points to one person with a reason (3-500 characters). The adjustments are listed
  and recorded.
- **Recalcular todas las competiciones**: reprocesses every competition from the stored results.
- Only one of these background actions runs at a time per season; the buttons are disabled meanwhile.

## Closing a season

1. **Calcular la propuesta de cierre** (in the background): takes fresh ranks for the close SOR AMS, decides ties for a
   promotion place and marks who goes up and down. The season goes to "Cerrándose". It can be recalculated.
2. Review the movements. When the last division would end too big, its lowest people start a new division (board decision
   of 2026-12-31: whoever would go down if there were one more division goes to it).
3. **Cerrar la temporada** (after a confirmation and a recent sign-in). It cannot be undone. The divisions of the next
   season start from here.

## "No participa"

- A member who asks the board not to take part is marked by WCA ID in **No participan** (Liga AMS page), after a
  confirmation that explains the effect.
- The person leaves the running season at once, with their results and adjustments. Every processed competition is then
  recalculated in the background from the stored results: the others move up in each competition **and get the points of
  their new place**, and the standings are rewritten.
- While another action of the running season is in progress the mark is refused ("Ya hay una acción de esta temporada en
  marcha"), so the recalculation can always start at once.
- The person is not in later seasons until the mark is removed. **Quitar la marca** also asks for a confirmation (name and
  WCA ID shown) so nobody is added by mistake. It does not put them back into the running season.

## Public pages

- The header is the Liga background with the league crest centred on it (no title over it, no colour layer); the crest is
  never cut, on any screen.
- **Sponsor**: below the introduction, the GAN logo and the old site's text ("GAN: patrocinador fabricante exclusivo de
  la Liga AMS…", with a link to gancube.com), on both pages.
- **Liga AMS** (`/liga`, menu and home card) and **Liga Familiares** (`/liga/familiares`, submenu) show the current season
  (the running one, or the last finished one), division by division: position, name (as on the WCA), WCA ID (link to the
  WCA profile) and points.
- During the season, green rows are in the promotion zone and red rows in the relegation zone ("Asciende",
  "Desciende"); after the close they are the real movements. Familiares has no movements.
- Ties show "empate"; hovering (or a screen reader) tells the SOR AMS that ordered it. A full tie in a competition shows
  "empate total".
- **Filters**: any published season, and "Toda la temporada" or one processed competition (position in the division,
  SOR and points of that competition). They work without JavaScript.
- The page says when it was last updated (the last competition processed). Links: the Liga rules (PDF) and the other
  league. When Familiares is not held (fewer than 3), its page says so.
- Seasons in preparation are never shown.

## Mi cuenta

**Liga** tab: the current season, the person's division, position (of how many), points and, while the season runs, whether
they are in the promotion or relegation zone; below, each competition where they scored with its date, category, SOR,
position and points (linked to that competition's standings). Without a WCA ID, marked "no participa" or not in the season,
it explains why. A guardian acting on a child's account sees the child's league.

Below, **División Familiares**: what it is and a button "Pedir entrar en Familiares" (or "Pedir salir de Familiares" for
someone in it). The dialog has an optional comment ("¿de quién eres familiar?", up to 500 characters). Only members with
the fee paid and a WCA ID can ask, one request at a time; the pending request can be withdrawn. Afterwards it shows the
pending request, or the board's last answer (approved from which season, or not approved with the reason). A guardian
acting on a child's account asks for the child.

## Familiares requests

Panel, **Liga → Familiares** (board; the home page lists the pending ones under "Pendientes"):

- **Inbox**: pending requests first, then the last resolved ones: date, member, WCA ID, join or leave, who sent it (the
  member or a guardian), comment and status. Above, how many people Familiares has in the running season (it is held with
  3 or more).
- **Request card**: the member (fee paid or not; their division, points and position in the running season) and their **WCA
  profile**: link to the WCA, number of competitions and year of the first one, a table per event with the best single and
  average and their world and national ranks (3x3, 2x2 and Pyraminx first, marked "Familiares"), and the **level they
  would have in Familiares** (SOR AMS and place among its participants). If the WCA does not answer, the card says so.
- **Aprobar**: choose the season it applies from (the running one or one not started yet). It asks for confirmation.
  - Running season: the change is immediate. The person's level for the new league is calculated, they move (to
    Familiares, or back to the division of the last Liga season they played, else where their SOR AMS puts them), and every
    processed competition is recalculated in the background. Someone joining Familiares loses the points they had in the
    Liga that season (the card warns of it). Refused while another action of the season is running.
  - Season not started yet: applied when its start proposal is calculated; if it was already calculated, it is voided
    and has to be calculated again.
  - The person stays in Familiares season after season until a request to leave is approved.
- **Rechazar**: with a reason of 3 to 500 characters.
- Either way the member gets an e-mail ("Solicitud de la División Familiares aprobada / rechazada", with the season or the
  reason), sent to the member if they have their own access and to their guardians.

## Exporting

**Exportar CSV** (season page, once started) downloads the standings of both leagues: division, position, name, WCA ID,
points, tie and movement. It opens in Excel or LibreOffice. The download is recorded.

## When an account is erased

The league results are kept, in every season: they are public WCA data and the history would look wrong without them
(board decision 2026-12-31). The person no longer takes part in later seasons because they are no longer a member.
Only the scoring data stays: their Familiares requests (with their comment and the board's reason), the WCA reminders and the "¿Eres tú?" matches are deleted. A
"no participa" mark also stays, so they stay out of the public standings.

## Members without a WCA ID

The WCA gives the WCA ID with the results of a person's first competition, so the web helps members link it as soon as it
exists (Mi cuenta already shows "¿Has competido alguna vez…?" with "Vincular mi cuenta de la WCA" and "Todavía no he
competido"):

- **Three days after each Madrid competition**, members without a WCA account linked get "Vincula tu cuenta de la WCA para
  sumar puntos en la Liga AMS" (it names the competition; at most one a day, for the latest competition). Minors: their
  guardians. Members whose WCA account is linked but who have no ID yet get nothing: the nightly check finds the ID and
  the league enrols them ("Ya participas en la Liga AMS", with the division).
- **¿Eres tú?**: once the competition's results are published, each new WCA ID (of that year, not linked to anyone) whose
  public name looks like the name of one of those members sends that member "¿Eres tú? Vincula tu cuenta de la WCA", with
  the WCA ID, the name and a link to Mi cuenta → Acceso. **Nothing is linked by the name alone**: the person has to link
  their WCA account. The same match is never mailed twice.
- Panel, **Liga → Socios sin WCA**: both lists of members (with the date of the last reminder), "Enviar recordatorio" for
  one person or for everyone without a WCA account (whoever got one that day is skipped), and the pending matches
  (member, WCA ID linked to the WCA profile, WCA name, competition, date) with **Descartar**. A match disappears when the
  member links a WCA ID.
- Names match when they have the same words, ignoring accents, case, punctuation, "de / del / la / y…" and a part in
  brackets; or when one name has at least two words, starts with the same first name and all its words are in the other
  ("Ana García" and "Ana García López").
- Hazte socio keeps the optional hint "¿Ya has competido alguna vez…?" pointing to Mi cuenta → Acceso, because linking
  needs the password and a confirmation there (D-072, D-073).

## Records

Every action (create, edit, add or remove a competition, each background action, start, close, adjustment, "no
participa", Familiares requests sent, withdrawn, approved or rejected, reminders sent from the panel (counts) and matches dismissed) is in the audit log (Sistema), without personal data beyond the account id.

Back to [functional index](README.md).
