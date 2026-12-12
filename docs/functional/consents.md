# Consents, guardian data and the profile

What a person sees and must do in "Mi cuenta" about their personal data. The texts the user reads are in Spanish and are **drafts** until the legal texts arrive (U-11). Technical details: [membership](../technical/membership.md).

Related: [accounts](accounts.md)

## What is asked

| Data | Who | Notes |
| --- | --- | --- |
| Birth date | everyone | Asked once and then fixed; the board corrects mistakes |
| NIF (DNI or NIE) | **mandatory from 18**, optional below | Checked with its control letter. Asked at registration and in "Hazte socio"; an adult cannot clear it |
| Phone | optional | |
| Guardian: name and surnames, NIF, e-mail, phone (optional) | everyone under 18 | The guardian who authorises the membership, with or without a web account |

## Where it is asked

At registration (`/registro`, step "Datos" and "Consentimientos": birth date, guardian when under 18, the five consents; only the data-processing information box is mandatory and the others start unchecked) and, for anything missing, in "Mi cuenta" through the "Completar perfil" alert ([accounts](accounts.md#complete-your-profile-alert)). Under 14 the registration is filled in together with the guardian, and the consents are recorded as given by the guardian.

## Consents

Five consents, each shown with its text, the date it was given and who gave it:

| Consent | Mandatory |
| --- | --- |
| Processing of member data (`data_processing`) | yes, to join and pay. **Not a consent** (board decision 2026-12-12): the box reads "He leído la información sobre el tratamiento de mis datos…"; the legal basis is the membership relationship and legal obligations. It is still recorded like the others (date, text version, who), as proof that the person was informed |
| Telegram group | no. Means "send me the invitation link" (the web does not collect Telegram user names; the board sends the link by hand). Under 14 the member is **not** invited: the guardian receives the invitation and must identify themselves in the group as the guardian of that member |
| Photos | no. Minors are never named in published images |
| Publish name in the public members list (`publish_data`) | no |
| Newsletter | no |

Every answer is kept in a history (date, text version, who gave it); a change never overwrites the past. If the text changes, the consent must be answered again with the new text.

## By age

| Age | What happens |
| --- | --- |
| Under 14 | The guardian gives the consents. The account must first declare the guardian data; until then the consent switches are disabled. Not shown in the public members list; no voice or vote in the assembly |
| 14 to 17 | The person gives their own consents. Guardian data is still required. Voice but no vote in the assembly |
| 18 or more | The person gives their own consents. Guardian data can no longer be added |

For now the person using the account of a child under 14 is taken to be the guardian; later, guardians use their own accounts and manage their children's.

## Profile complete

A profile is ready for joining when the birth date is known, a person under 18 has guardian data, and the member-data consent is granted. Until then the account page shows what is missing.

## At 18: keep or delete the guardian data

When a member turns 18 the guardian data stops being mandatory and is hidden. In "Mi cuenta" the member is asked to choose:

- **Delete**: the guardian data is erased.
- **Keep**: the data stays (for example, to keep a family contact), still hidden from the board unless viewed on purpose.

The question stays visible until the member chooses.

## Records

Changes to NIF, phone, guardian data and consents leave an entry in the audit log (what changed, never the values).
