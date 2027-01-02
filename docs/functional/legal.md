# Legal texts

Every legal text of the public site, where it lives, its status and what is still missing. All are **drafts written in Spanish from what the system actually does** and stay behind the visible banner "BORRADOR - pendiente de texto legal (U-11)" until an advisor reviews them and the association supplies its legal data. The content tests enforce the banner on every `legal-*` page. Open legal questions: [data protection](../technical/data-protection.md#open-questions-legal-retention-for-the-advisor). Cookies and analytics facts: [analytics](../technical/analytics.md), [identity](../technical/identity.md#sessions-and-cookies-m24).

## Texts

| Text | Route | Source | Status |
| --- | --- | --- | --- |
| Aviso legal (LSSI-CE art. 10) | `/legal/aviso-legal` | `content/pages/legal-aviso-legal.json` | draft written, legal data filled; liability clause extended with the advisor's model (availability, viruses and downloads, informative content, signed opinions, access limited on misuse), wording pending (L2) |
| Politica de privacidad (RGPD art. 13/14, LOPDGDD) | `/legal/privacidad` | `content/pages/legal-privacidad.json` | draft written, needs legal data + advisor; section 2.7 "Galería de socios", Google Drive as a processor and the galleries retention row added 2027-01-02 (D-090) |
| Politica de cookies | `/legal/cookies` | `content/pages/legal-cookies.json` | draft written (no banner needed, technical cookies only) |
| Tratamiento de datos de socios (incl. minors and guardians) | `/legal/datos-socios` | `content/pages/legal-datos-socios.json` | draft written |
| Condiciones de la cuota de socio (price, renewal, cancellation, non-payment, 14-day withdrawal) | `/legal/condiciones-cuota` | `content/pages/legal-condiciones-cuota.json` | draft written; 14-day withdrawal granted on join and renewal with the model form (advisor 2026-12-14); price-change notice still open |
| Consent texts (5 types, include the guardian declaration in `data_processing`) | shown in `/registro`, `/hazte-socio`, "Mi cuenta" | `src/Modules/Ams.Membership/Consents/texts/es/<type>.v1.md` (embedded Markdown, not code) | draft written, still `v1` and with banner (tests require it). 2026-12-12: board review applied in place (no real consents recorded yet): `data_processing` is an information notice ("He leído…"), 14–17 guardian declaration fixed, Stripe/Google named, Telegram = invitation (under 14: the guardian is invited), minors not named in photos |
| Fee summary in the join wizard | `/hazte-socio` | `JoinWizard.tsx` (`FeeSummary`) | short summary with links to the fee terms and privacy |

The legal pages are linked from the privacy policy and from each other. The footer links Aviso legal, Privacidad and Cookies (as before); `/legal/datos-socios` and `/legal/condiciones-cuota` are in the sitemap and reached from the privacy policy, the join wizard and the member-data page. There is no separate guardian-authorisation text: the guardian declaration is a paragraph of the `data_processing` consent, because that is the only place where the system records the guardian's authorisation (`given_by_guardian`).

## Placeholders still to fill (input U-11)

| Placeholder | Meaning | Where |
| --- | --- | --- |
| `[[FECHA]]` | Date of the version; set when the texts are published | every page |

Filled on 2026-11-22 with the board's data: tax id (CIF), registered address, privacy address `juntadirectiva@speedcubingmadrid.org` (rights requests; general contact stays `contacto@`) and the production domain `speedcubingmadrid.org`. Registry: Registro de Asociaciones de la Comunidad de Madrid, no. 38668. The association plans to register later in the Madrid city council registry as well; add that number to the legal notice when it exists.
| `[[REVISAR ASESOR: ...]]` | Legal judgement needed, each tied to an advisor question | every page |

To finish: replace the placeholders, resolve every `[[REVISAR ASESOR]]`, bump the consent texts to `v2` if they change after real users accepted `v1`, then remove the `notice` block of each page (and the banner line of the consent texts and the `ConsentTextsTests` that require it).

## Board practices the texts promise

- **Contact form messages** (nothing is stored on the website): the board deletes them from its mailbox once the query is answered; a message with commercial or tax data (a payment, an invoice) is kept 6 years (art. 30 Código de Comercio). Advisor 2026-12-14.
- **No sharing with the AES, the WCA or other associations.** Sharing for a jointly organised competition needs a new, specific consent first, limited to taking part in those competitions (advisor 2026-12-14). No such consent exists in the system today.
- **No DPO**: the association is not obliged (advisor 2026-12-14).
- **Withdrawal**: handled as in [admin panel](admin-panel.md#withdrawal-14-days).

## What the drafts say the system does

- Data: [data protection inventory](../technical/data-protection.md#data-inventory); minors and guardians: [consents](consents.md).
- Processors: AWS Lightsail (eu-south-2, Spain; includes encrypted backups), Stripe (payments), Google Workspace/Gmail (mail; the Gmail transport is not implemented yet, U-05). No third-party scripts, fonts, maps or analytics.
- Cookies: `__Host-ams` (session), `__Host-ams-csrf` (on submit), `__Host-ams-device` (new-device alert, 1 year), `__Host-ams-admin` (panel); none on public pages. `sessionStorage` is used for the header state and form step.
- Statistics: server access log with masked IPs, no cookies or scripts (D-058).
- Rights: "Mi cuenta > Datos" (JSON/PDF export, deletion request, corrections), "Consentimientos", and e-mail; AEPD complaint.

Back to [functional index](README.md).
