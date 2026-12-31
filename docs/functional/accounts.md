# Accounts

> Covers the data rules and the e-mail/password flows (M2.4 to M2.6). Profile completion, consents and the member area come in later milestones. Technical details: [identity](../technical/identity.md).

One person has one account. An account signs in **either** with e-mail and password **or** with its WCA account ([see below](#wca-account)). A child can also have an account **without its own sign-in**, managed by its guardians ([see below](#children-and-guardians)). All screens and e-mails are in Spanish.

## Data rules visible to users

- **Name and surname:** required, up to 60 characters; letters (any alphabet), spaces, hyphens and apostrophes.
- **Birth date:** between 1 January 1900 and today.
- **Email:** up to 254 characters, valid format; stored in lower-case, so capitalisation does not matter.
- **Password:** 12 to 128 characters. There are no requirements about digits, symbols or capitals (long passphrases are encouraged). Passwords known from data breaches are rejected.
- **Username:** generated automatically as `name.surname` (first name and first surname, no accents or special characters, lower-case), 3 to 30 characters. If it is taken, a number is added (`name.surname2`). It cannot be changed.
- **NIF/NIE:** **mandatory from 18** (board decision 2026-12-12; optional below 18), validated (control letter); spaces, hyphens and lower-case are accepted.

## Age brackets

Age is calculated on the Madrid calendar date. Someone born on 29 February celebrates their birthday on 1 March in non-leap years.

| Bracket | Rule |
| --- | --- |
| Under 14 | Consents given by the guardian; not shown in the public member list |
| 14 to 17 (minor) | A guardian is required |
| 18 or older | Adult; guardian data can be kept or deleted when turning 18 |

## Flows

### Register

1. A three-step form (**Cuenta**, **Datos**, **Consentimientos**):
   - *Cuenta*: name, surname, e-mail, password.
   - *Datos*: birth date and, from 18, the NIF/NIE (optional field for minors). If the birth date makes the person under 18, the form asks for the guardian (name and surnames, NIF/NIE, e-mail, optional phone); under 14 it says "tu tutor o tutora debe rellenar este registro contigo y dar los consentimientos".
   - *Consentimientos*: the data-processing consent is mandatory; Telegram, photos, publishing data and newsletter are optional and start unchecked. Each full text can be opened. At the end the anti-spam check (ALTCHA, a small automatic proof of work: "Verificando que eres humano...") runs and the person presses "Crear cuenta".
   - Everything the profile needs is therefore collected at registration, even for people who do not use the WCA. If something is missing or could not be saved, the profile alert (below) asks for it later.
2. The page always says the same thing: **"Te hemos enviado un correo para confirmar tu dirección."** It does not say whether the e-mail already had an account.
3. New e-mail: an e-mail "Confirma tu correo en AMS" arrives with a link valid for **1 hour**. E-mail that already has an account: its owner receives "Ya tienes una cuenta en AMS" with links to sign in or reset the password.
4. The account can be used **before** confirming; confirming marks the address as verified (some actions, such as joining, may ask for it).

### Complete-your-profile alert

While the profile is incomplete (birth date missing, guardian data missing for a minor, data-processing consent not granted) or the keep/delete decision of the guardian data is pending after turning 18, every tab of `/cuenta` shows a notice at the top: "Completa tu perfil", the list of what is missing and a button **Completar perfil** that opens `/cuenta/completar`. It does not block anything. After signing in without a specific destination (`returnUrl`), a person with an incomplete profile lands on `/cuenta/completar` instead of `/cuenta`.

### Confirm e-mail

The link opens `/confirmar-correo`, which shows "Correo confirmado" or, if the link is old or already used, "El enlace no es válido o ha caducado. Pide uno nuevo."

### Sign in

- Screen `/acceder`: e-mail, password, checkbox **"Mantener la sesión iniciada"** (30 days instead of 12 hours of inactivity).
- Wrong e-mail or password: **"Correo o contraseña incorrectos."** (the same message in both cases, also for a locked account).
- After **3 failed attempts** from the same device/network for the same e-mail, the form shows the anti-spam check and asks to complete it before trying again.
- After **5 wrong passwords** the account is locked for **15 minutes**; during that time even the right password is refused with the same message.
- If the visit started on a page that needs an account, the person goes back to it after signing in (`returnUrl`, only site-internal addresses).
- Signing in from a device not seen before sends an e-mail "Nuevo acceso a tu cuenta de AMS" with the date (Madrid time) and the browser, a link to change the password and a button **"Cerrar todas las sesiones de mi cuenta"** ([see below](#it-was-not-me-close-all-sessions-from-an-e-mail)) if it was not them. The very first device of an account does not trigger it.
- If the account has two-step verification, after the right password the form asks for the **code** ([see below](#two-step-verification-optional)); the session is created only after it.
- Too many requests from one network show "Demasiadas peticiones. Inténtalo de nuevo en unos minutos."

### Forgot and reset password

1. `/recuperar`: the person types their e-mail. The page always answers **"Si existe una cuenta con ese correo, te hemos enviado un enlace."**
2. The e-mail "Restablece tu contraseña de AMS" has a link valid for 1 hour and usable once.
3. The new password follows the normal rules. When it is saved, **all sessions are closed** everywhere, the account lock is lifted, and an e-mail "Tu contraseña de AMS ha cambiado" is sent.

### My account (signed in)

- **Datos:** change name, surname and contact e-mail. The username does not change. The contact e-mail is where AMS writes to; it can differ from the sign-in e-mail.
- **Cambiar el correo de acceso:** needs the current password and the new address. A link is sent to the **new** address; the change happens only when it is confirmed there. The **old** address gets "Solicitud de cambio de correo" (so a stranger cannot do this unnoticed) and, when the change completes, "El correo de acceso de tu cuenta ha cambiado". On completion all sessions are closed and the person signs in again with the new address. If the new address already belongs to someone else, the screen shows the same confirmation and that person is told by e-mail.
- **Cambiar la contraseña:** needs the current password; the other devices are signed out and an e-mail "Tu contraseña de AMS ha cambiado" is sent; the current device stays signed in.
- **Sesiones:** a list of devices signed in ("Este dispositivo" is marked) with browser and last activity; each can be closed ("Cerrar sesión"), or all others at once ("Cerrar todas las demás sesiones").
- **Cerrar sesión** ends the current session. The same option is in the header: **Mi cuenta** opens a small menu (Datos, Acceso y seguridad, Socio, **Cerrar sesión**), so switching accounts takes one click from any page; after signing out the sign-in page opens.

### Two-step verification (optional)

In **Mi cuenta > Acceso > Verificación en dos pasos** any member can turn on a second check at sign-in: a 6-digit code from an authenticator app (Google Authenticator, Aegis, 2FAS, Microsoft Authenticator...). It is optional; the screen recommends it especially to guardians of minors.

1. **Activar:** type the current password. The screen shows a QR code to scan with the authenticator app; if scanning is not possible, the secret key (to type by hand) and a link that opens the app on a phone, then asks for the first 6-digit code.
2. **Códigos de recuperación:** when the code is right, 10 recovery codes (`XXXX-XXXX-XXXX`) are shown **once** (copy or download). Each works once and replaces the app code if the phone is lost. The person must press "Ya los he guardado".
3. **Signing in:** after e-mail and password the page asks for "Verificación en dos pasos". The app code or a recovery code is accepted. A wrong code shows "El código no es correcto..."; **5 wrong codes lock the account for 15 minutes** (same lock as passwords). A code can be used only once; if the page waits more than 5 minutes after the password step, it asks for e-mail and password again.
4. **Generar códigos nuevos** (password and a code needed) replaces the old recovery codes. **Desactivar** (password and a code needed) removes the second step and the recovery codes.

If a member loses the phone and all recovery codes, they cannot sign in and must contact the board (contacto@speedcubingmadrid.org). The board verifies who they are **outside the website** (video call, a known phone number, in person) and, from the person file in the panel (**Seguridad de la cuenta > Restablecer verificación en dos pasos**), removes the second step. The person gets an e-mail ("La junta ha desactivado la verificación en dos pasos de tu cuenta a petición tuya"), is signed out of every device, and can then sign in with e-mail and password only; they can turn the verification on again from **Mi cuenta > Acceso**. If the account is just locked after too many wrong attempts, it unlocks by itself after 15 minutes, or the board can unlock it earlier. See [admin-panel.md](admin-panel.md).

### WCA account

Anyone with an account on the World Cube Association website can use it here (phase 1, D-072). Only the WCA user number, the WCA ID (if any), the name and the country come from the WCA; the e-mail and birth date are always typed on our site. The button is shown only when the WCA sign-in is configured.

- **Entrar con la WCA** (`/acceder`): opens the WCA sign-in and comes back signed in. A **WCA ID** typed in the e-mail field (`2015GARC01`) also goes to the WCA. Accounts linked to the WCA have **no password**: the password form answers the usual "Correo o contraseña incorrectos." plus "Si tu cuenta está vinculada a la WCA, entra con «Entrar con la WCA»" (the same for every wrong login, so it reveals nothing). "He olvidado mi contraseña" for such an account sends "Tu cuenta de AMS entra con la WCA" instead of a reset link.
- **Sign up with the WCA**: if no account is linked to that WCA account, the person lands on `/registro?wca=1`, the normal three-step registration with the name already filled (first word / rest, editable), **no password** and no anti-spam check. The answer is the usual "Revisa tu correo"; the confirmation mail arrives as for any registration, and the account then enters with the WCA. If the e-mail already has an account, its owner gets "Ya tienes una cuenta en AMS" telling them to sign in and link the WCA from Mi cuenta. The pending sign-up lasts 30 minutes ("Han pasado más de 30 minutos. Vuelve a entrar con la WCA").
- **Link from Mi cuenta** (`/cuenta` > Acceso > "Vincular mi cuenta de la WCA"): needs the current password, then the WCA sign-in. Back on Acceso, the box **"¿Es esta tu cuenta de la WCA?"** shows the name and WCA ID of the WCA account that came back; nothing is linked until **"Sí, es mi cuenta: vincular"** is pressed. **"No es mi cuenta"** links nothing and explains how to sign out of the other WCA account on worldcubeassociation.org (the WCA cannot be made to ask for its password again, so a browser already signed in to someone else's WCA account would bring that one back). The confirmation lasts 10 minutes. On success **the password, the two-step verification and the recovery codes are removed**, the other devices are signed out, and the mail "Has vinculado tu cuenta de la WCA" (with the "Cerrar todas las sesiones" link) arrives. From then on the account enters only with the WCA; fees, payments and history do not change. The Acceso tab then shows "Tu cuenta está vinculada a la cuenta de la WCA de <name>" and the WCA ID (a link to its public WCA profile), and no longer offers e-mail/password changes or two-step verification.
- **Unlink** (Acceso > "Desvincular la WCA"): only for accounts that had e-mail and password **before** linking. The person chooses a new password (twice); the WCA account is unlinked, **the WCA ID is removed from the person file**, the other devices are signed out and the mail "Has desvinculado tu cuenta de la WCA" arrives. From then on the account enters with e-mail and the new password (two-step verification can be turned on again) and the WCA notice comes back. Accounts **created with the WCA** cannot be unlinked (they have no e-mail/password to go back to): Acceso says so and points to the contact form; the board can unlink them from the panel (Seguridad de la cuenta > "Desvincular la WCA"), after which the person chooses a password from the mail "Se ha desvinculado tu cuenta de la WCA".
- **Notice for people without WCA ID**: every `/cuenta` tab shows "¿Has competido alguna vez en un torneo oficial de la WCA?" with **Vincular mi cuenta de la WCA** (opens Acceso) and **Todavía no he competido**. The second hides the notice until the next Madrid competition ends; then it comes back.
- **People who have not competed yet**: an account linked to a WCA account without WCA ID gets it automatically. Every night the site asks the WCA, and when the ID appears it is saved and the mail "Ya tienes WCA ID" arrives.
- **Already have an account with that WCA ID**: if the board had typed the WCA ID on an existing password account, "Entrar con la WCA" says "Ya tienes una cuenta en esta web con ese WCA ID. Entra con tu correo y contraseña y vincula la WCA desde Mi cuenta → Acceso."
- **Conflicts**: if the WCA ID (or the WCA account) is already on another account of the site, nothing is linked, the screen says "Tu WCA ID ya está en otra cuenta de esta web. Hemos avisado a la junta para resolverlo" and the board gets the mail "WCA ID ya vinculado" (user names only) and the case appears in the panel home under "Conflictos de WCA ID" until a board member marks it reviewed. Same if the board had typed a different WCA ID on the person file.
- **Join wizard** (`/hazte-socio`): the account step offers **Continuar con la WCA**; signed-in people without WCA ID see an optional "¿Ya has competido alguna vez…?" hint pointing to Mi cuenta > Acceso.

Not in this phase: changing the e-mail of a WCA account (refused with "Tu cuenta entra con la WCA: no tiene contraseña en esta web."; the board can change it), unlinking an account created with the WCA by the person alone (the board can), and a guardian linking the WCA for a child.

### Children and guardians

A parent or legal guardian (an adult with their own account) manages the accounts of their children under 18 from **Mi cuenta > Hijos y tutores**. A child account belongs to the child (its own data, consents and membership); the guardians act on it.

- **Tengo hijos o hijas menores de edad**: a checkbox at the end of Mi cuenta > Datos (adults on their own account). The tab **Hijos y tutores** (and the header link) only appears once it is ticked; it is saved as soon as it changes. Becoming a guardian (adding a child, accepting an invitation, the board) ticks it, and it cannot be cleared while the person tutors someone ("Tienes hijos a tu cargo en la web: no puedes desmarcarlo."). A person tutored by someone also sees the tab (who tutors them, and "Terminar las tutelas" at 18), without the children part.

- **Add a child**: name, surname and birth date (under 18). The account is created **without its own sign-in**: nobody can enter it except its guardians. Up to 10 children per guardian. A minor cannot be a guardian.
- **Enter the child's account** ("Entrar en su cuenta"): from then on Mi cuenta shows "Estás gestionando la cuenta de *X*. Lo que cambies aquí se guarda en su cuenta." with **Volver a mi cuenta**, and the header menu says "Cuenta de *X*". Datos, Socio, Liga, Consentimientos and Hijos y tutores act on the child; the Acceso tab, "Tengo hijos" and the export and erasure of the guardian's own data are hidden and those actions answer "Vuelve a tu cuenta para hacer esto.". The next sign-in opens the last child account the guardian was in (if the guardianship is still active).
- **Second guardian**: inside the child's account, "Invitar a otro tutor" sends an e-mail with a link (`/tutela`, valid 7 days). The invited person signs in (or registers) and presses **Aceptar la tutela**; the other guardians get an e-mail. Pending invitations can be cancelled. The link is the proof: the account that accepts may use another e-mail.
- **Remove a guardian or leave** ("Quitar" / "Dejar la tutela"): refused with an explanation when it would leave an account without its own sign-in (a minor, or an adult who has not got own access yet) with no guardian ("Invita antes a otro tutor o dale acceso propio."). The person removed is mailed and stops acting on the account at once.
- **Own access**: "Dar acceso propio a *X*" sends the child an e-mail with a link (`/acceso-propio`, 7 days) to choose a password; that e-mail becomes its sign-in e-mail and the child is signed in. The child only sees its own account; the guardians keep managing it while the guardianship lasts.
- **WCA account of a child**: inside the child's account (only while it has no own sign-in), "Hijos y tutores > Cuenta de la WCA" asks for the guardian's password and opens the WCA, where the guardian signs in **with the child's WCA account**; back on the web it shows whose WCA account came back and asks "¿Es esta la cuenta de la WCA de *X*?" before linking. The child's WCA ID is then on its account; the guardianships and the guardian's own sign-in do not change. The child still cannot sign in with the WCA ("pide a tu tutor que te dé acceso propio") until it gets own access; from then on it can enter with its e-mail and password or with the WCA. A child with own access links its WCA account itself.
- **Make a child a member** ("Hacerle socio", next to "Entrar en su cuenta" in the list of children): Hazte socio opens in the child's account ("Estás haciendo socio a *X*. La cuota y la Liga son de su cuenta; pagas tú.", with **Volver a mi cuenta**, back to the list of children). The guardian completes the child's data and their own guardian data (name pre-filled), gives the consents and pays; the membership and the Liga are the child's. Hazte socio opened from the menu on the own account is always for oneself (no "for whom" choice).
- **Notices**: every notice about a minor's account (membership e-mails, "*X* ya tiene WCA ID") goes to **all its guardians** with an account, plus the guardian e-mail in the member data, and also to the minor from 14 on when it has its own sign-in.
- **At 18**: the morning after the birthday at the latest (09:00), the person (if it has its own sign-in) and every guardian get an e-mail. Nothing changes by itself: the guardians keep managing the account until the person, now an adult with its own sign-in, presses **Terminar las tutelas** in Mi cuenta > Hijos y tutores (with a confirmation step); the guardians then get "*X* ya es mayor de edad y ha terminado la tutela de su cuenta" and stop acting on it at once. If the person has no own sign-in yet, the guardians' e-mail asks them to give it. The board can also end the guardianships from the panel.
- Children with an active guardian are never deactivated for inactivity.

The board can add or end a guardianship from the panel ([admin-panel.md](admin-panel.md)).

### "It was not me": close all sessions from an e-mail

The e-mails "Nuevo acceso a tu cuenta de AMS", "Tu contraseña de AMS ha cambiado" and "El correo de acceso de tu cuenta de AMS ha cambiado" contain a link **"Cerrar todas las sesiones de mi cuenta"**, valid for **24 hours** and usable **once**. It opens `/cerrar-sesiones`, a page that explains what will happen and shows a button; **just opening the link does nothing**. Pressing **"Cerrar todas las sesiones"** signs the account out everywhere (this device too) without needing to be signed in. The password stays as it was, so the page then suggests changing it. A used or old link shows "El enlace no es válido o ha caducado."

## Sessions

A session lasts 12 hours since the last activity (30 days with "Mantener la sesión iniciada"). Closing a session from the list takes effect immediately on that device.

## Copy and erasure of your data

At the end of **Mi cuenta > Datos**, under "Exportar y borrar mis datos" (old links `/cuenta#mis-datos` open there), every signed-in person on its own account can:

- **Download a copy of their data** as JSON or as a PDF. It holds everything the web keeps about the account: sign-in and profile data (NIF, phone, birth date), the guardian data stored about them if they are a minor, the history of consents, membership periods and subscriptions, payments (with the payer name and NIF recorded), open sessions and known devices, a list of the e-mails sent (template, date and status only, never addresses or text), and their deletion requests. It never contains passwords or secrets, nor data of other people. Up to 5 downloads per hour.
- **Ask for the deletion of their data** with an optional reason (up to 300 characters). The request goes to the board (and the person receives a confirmation e-mail); **nothing is deleted yet**. The page then shows "Tu solicitud de borrado del … está pendiente". Only one request can be open at a time.

What the board does with a request (panel, **Privacidad**): reads it, closes it without erasing if there is a legal reason to keep the data, or erases the account. A person who is still a member must first be terminated by the board; the board confirms an erasure by typing the account's user name and re-confirming their own sign-in. **After an erasure** the person is signed out everywhere and **everything** of the account is deleted (board decision 2026-12-12): name, birth date, e-mail, NIF, phone, guardian data, payments, consents, membership periods, deletion requests, e-mail history and any record of e-mails to their addresses that bounced; the account shows as "Cuenta eliminada". What the law requires to keep (name, NIF and membership dates, payments with the payer's data, proof of the consents) survives only as an **encrypted** copy, deleted 6 years after the last fact it holds; the security (audit) log is kept for 6 years. Delivered e-mails stay in the recipients' mailboxes.

Automatic clean-up: **ex-members are anonymised five years after their last membership period ended**. Accounts that never became members (confirmed by the board 2026-12-12): after **one year** without signing in they get a notice ("se desactivará"); if the person does not sign in within 30 days the account is **deactivated**: sessions closed and an e-mail with a reactivation link (7 days). While deactivated, signing in with the right password shows "Tu cuenta está desactivada por inactividad. Revisa tu correo…" and a **"Reenviar el correo de activación"** button; the link opens `/reactivar-cuenta`, which reactivates the account (this counts as activity). After **two years** without activity the account gets the erasure notice and is erased 30 days later. Old e-mail records are blanked after 90 days. On production both account rules start in dry-run mode until the board reviews the first counts. Technical details and open legal questions: [data protection](../technical/data-protection.md).

## Screens (web)

All account screens are in Spanish, are not indexed by search engines and are never cached. They work from 360 px wide, every field has a label and its error is read together with the field.

| Screen | What the person sees |
| --- | --- |
| `/acceder` | **Entrar con la WCA** (when configured), then e-mail (or WCA ID), password, "Mantener la sesión iniciada"; a WCA error that comes back from the WCA is shown on top; links to "Crear una cuenta" and "¿Has olvidado tu contraseña?". After the 3rd failed attempt a "Verificando que eres humano..." check appears and must finish before sending. After signing in the person goes to the page they came from (`returnUrl`, only site-internal addresses) or to `/cuenta`. |
| `/registro` | Three steps (Cuenta, Datos, Consentimientos; "Siguiente" / "Atrás", the step title gets focus): account fields (password hint: 12 to 128 characters), birth date plus guardian block for minors, consents and the anti-spam check. The answer is always "Revisa tu correo": registering does **not** sign in. Step 1 also offers "Crear la cuenta con la WCA"; with `?wca=1` (after a WCA sign-in that matched no account) the password and the anti-spam check are not asked. |
| `/recuperar` | E-mail form; always answers "Si existe una cuenta con ese correo, te hemos enviado un enlace." With the link from the e-mail (`?token=`) it shows the new-password form (twice) and, on success, a link to sign in. |
| `/confirmar-correo` | Opened from the e-mail link: "Correo confirmado", or "Correo de acceso cambiado" (sessions are closed, sign in again), or "El enlace no es válido o ha caducado. Pide uno nuevo." |
| `/cerrar-sesiones` | Opened from the "it was not me" link of the alert e-mails (`?token=`). Explains and shows the button "Cerrar todas las sesiones"; nothing happens until it is pressed. Then confirms and offers "Cambiar la contraseña". Old or used link: "El enlace no es válido o ha caducado." |
| `/cuenta` | Not signed in: redirected to `/acceder?returnUrl=/cuenta`. Tabs (the address ends in `#datos`, `#acceso`, `#socio`, `#consentimientos`, `#hijos`; the old `#mis-datos` opens Datos at its second part; while acting on a child, Acceso is hidden): **Datos** (username and sign-in e-mail read-only; while the e-mail is not confirmed, a **"Reenviar el correo de confirmación"** button sends a new link, at most one every couple of minutes, and the old link stops working; edit name, surname, contact e-mail; the "Tengo hijos o hijas menores de edad" checkbox; then, in the same tab, the personal data: NIF/NIE and phone, guardian data for minors, the keep/delete choice for guardian data after turning 18, and "Descargar mis datos (JSON)", "Descargar mis datos (PDF)" and "Solicitar el borrado de mis datos", see [Copy and erasure](#copy-and-erasure-of-your-data)), **Acceso** (change sign-in e-mail, change password, two-step verification, open sessions with "Cerrar sesión" per device and "Cerrar todas las demás sesiones", sign out), **Socio** (membership state, period, receipts and payment buttons; see [membership.md](membership.md); the tab can also be opened with `/cuenta?tab=socio`), **Consentimientos** (each text can be read; accept or decline; texts that only the guardian can answer say "Tu tutor/a debe dar este consentimiento"), **Hijos y tutores** (only with "Tengo hijos" ticked, for a person someone tutors, or while acting; [see above](#children-and-guardians)). |
| `/cuenta/completar` | Lists what is still missing (personal data, including the NIF of an adult, guardian data, guardian keep/delete decision, required consents) and shows one step at a time. If the person has to sign in again in the middle, they come back to the same step. The profile is complete when the birth date is known, a minor has guardian data and the data-processing consent is granted (NIF and phone are optional here). The birth date is asked in the personal-data step and **can only be set once** (corrections through the board). |
| `/tutela` | Opened from the invitation e-mail (`?token=`): "Te han invitado a ser tutor de la cuenta de *X*...". Not signed in: "Iniciar sesión" (comes back here) or "Regístrate". Signed in: **Aceptar la tutela**, then "Ir a Hijos y tutores". Old, used or cancelled link: "El enlace no es válido o ha caducado. Pide una invitación nueva." |
| `/acceso-propio` | Opened by the child from its e-mail (`?token=`): shows the e-mail it will sign in with, asks the password twice and signs in. Bad link: same message, "Pide a tu madre, padre o tutor que te envíe un enlace nuevo". |

Error messages are short Spanish sentences (for example "La contraseña debe tener al menos 12 caracteres."); too many requests show "Demasiadas peticiones. Inténtalo de nuevo en unos minutos."; a lost connection shows "No hemos podido conectar con el servidor...".

## Panel button for the board

Accounts with the Junta directiva web role (set in the admin panel) see a padlock button at the right end of the menu row of the public site ("Panel de administración"). It only links to the admin panel, which has its own sign-in. Other members and visitors never see it. (`GET /api/auth/session` returns `showAdminPanel` for the site to decide; `GET /api/me` also returns `roles`.)
