# E-mails sent by the website

All e-mails are in Spanish, come from **"Asociación Madrileña de Speedcubing" <no-reply@speedcubingmadrid.org>**, and look the same: a header with the association name, the message, and a footer ("Este correo se ha enviado desde la web de la AMS"). Each has an HTML and a plain-text version. How they are queued and sent: [technical/messaging.md](../technical/messaging.md).

Replying to one of them reaches the board (notificaciones-web@), except the contact form mails, whose replies go to the person who wrote. If a mail cannot be sent it is retried automatically (up to 5 times over about an hour). Nothing about the content of a delivered mail is kept on the website, only the fact that it was sent. Every hour the website reads the delivery-failure notices that come back and keeps the failing addresses (for a year) so the board can see them later.

## Account and security

| E-mail | When | Recipient |
| --- | --- | --- |
| Confirma tu correo en AMS | Someone registers (or joins) with that address | The new address |
| Ya tienes una cuenta en AMS | Someone tries to register with an address that already has an account | The existing account's address |
| Restablece tu contraseña de AMS | "He olvidado mi contraseña" for a known address (the page answers the same for unknown ones) | The account's address |
| Tu contraseña de AMS ha cambiado | The password was changed (reset or from the account) | The account's address |
| Nuevo acceso a tu cuenta de AMS | First login from a new device (not the very first device) | The account's address |
| Confirma tu nuevo correo en AMS | Someone asks to change the login address | The **new** address |
| Solicitud de cambio de correo en AMS | The requested new address already belongs to another account | The would-be new address |
| Solicitud de cambio de correo en tu cuenta de AMS | A change of login address was requested | The **old** address |
| El correo de acceso de tu cuenta de AMS ha cambiado | The change was confirmed | The old address |
| Tu cuenta de AMS se ha desactivado por inactividad | The account was deactivated after a year without signing in and 30 days after the notice, or the person asked a new link from the login page; carries the reactivation link (7 days, single use) | The account's login address |
| Tu cuenta de la AMS se desactivará por inactividad | A non-member account has not signed in for a year: sign in before the date (30 days) to keep it active | The account's login address |
| Verificación en dos pasos desactivada en tu cuenta de AMS | The board reset the two-step verification of the account at the member request (says what happened, that all sessions were closed, a "si no lo has pedido tú, escribe a contacto@speedcubingmadrid.org" line and the "Cerrar todas las sesiones de mi cuenta" link) | The address of the account |

Links in these mails (confirm, reset) expire after 1 hour and work once. The page that asks for a reset never reveals whether the address has an account.

## WCA account

See [accounts](accounts.md#wca-account).

| E-mail | When | Recipient |
| --- | --- | --- |
| Has desvinculado tu cuenta de la WCA | The WCA was unlinked from Mi cuenta with a new password (WCA ID removed, other devices signed out); carries the "Cerrar todas las sesiones de mi cuenta" and change-password links | The account's address |
| Se ha desvinculado tu cuenta de la WCA | The board unlinked the WCA from the panel (WCA ID removed, every device signed out); carries the link to choose a password | The account's address |
| Has vinculado tu cuenta de la WCA | The account was linked to the WCA from Mi cuenta (password and two-step verification removed, other devices signed out); carries the "Cerrar todas las sesiones de mi cuenta" link | The account's address |
| Ya tienes una cuenta en AMS | Someone signed up with the WCA using an address that already has an account: sign in and link the WCA from Mi cuenta | The existing account's address |
| Tu cuenta de AMS entra con la WCA | "He olvidado mi contraseña" for an account that signs in with the WCA (no reset link) | The account's address |
| Ya tienes WCA ID / *X* ya tiene WCA ID | The nightly check found the WCA ID of a linked account that had none | The account's address; for a minor, every guardian (and the minor from 14 on with its own sign-in) |
| WCA ID ya vinculado | A WCA ID or WCA account is already on another account (sign-up, link, nightly check), or differs from the one the board typed; only user names and the WCA ID, never e-mails | The board (`Membership:BoardEmail`) |

## Children and guardians

See [accounts.md](accounts.md#children-and-guardians).

| E-mail | When | Recipient |
| --- | --- | --- |
| Te invitan a ser tutor de una cuenta de AMS | A guardian invites another guardian from the child's account; carries the `/tutela` link (7 days) | The invited address |
| Hay un nuevo tutor en la cuenta de *X* | Someone accepted an invitation, or the board added a guardian | The login address of every **other** active guardian |
| Ya no eres tutor de la cuenta de *X* | A guardian was removed by another guardian or by the board, or the person turned 18 and ended the guardianships (not when leaving by oneself) | The removed guardian's login address |
| Crea tu contraseña de AMS | A guardian gave the child its own access; carries the `/acceso-propio` link (7 days) | The child's address (it becomes its login address) |
| Ya eres mayor de edad: tu cuenta de la AMS | A ward turned 18 (daily, 09:00, within 7 days of the birthday): the guardians can still enter; "Terminar las tutelas" makes the account only theirs | The person's sign-in address (if it has own access) |
| *X* ya es mayor de edad | Same | Every active guardian; asks to give own access when the person has none |

## Contact form

| E-mail | When | Recipient |
| --- | --- | --- |
| `[Contacto web] <asunto>` | Someone sends the contact form | The board's notifications address; replying goes straight to the visitor |
| Hemos recibido tu mensaje - Asociación Madrileña de Speedcubing | Same | The visitor, with a copy of the message |

## Membership

Welcome, receipt, renewal notice, payment failed, cancellation, reactivation, end of membership, abandoned checkout, the 18th-birthday notice and the board's daily summary are listed in the "E-mails" section of [membership.md](membership.md).

## Liga AMS

| E-mail | When | Recipient |
| --- | --- | --- |
| Solicitud de la División Familiares aprobada | The board approved a request to join or leave Familiares; says from which season | The member (if they have their own sign-in) and every guardian |
| Solicitud de la División Familiares rechazada | The board rejected it; carries the reason | Same |
| Ya participas en la Liga AMS / Ya participas en la División Familiares | The nightly job added the member to the running season; says the season and the division, and that competitions already held count when they were a member | Same |
| Vincula tu cuenta de la WCA para sumar puntos en la Liga AMS | Three days after a Madrid competition (naming it), or from the panel; members without a WCA account linked, at most one a day | Same |
| ¿Eres tú? Vincula tu cuenta de la WCA | A new WCA ID of a Madrid competition has a name like the member's; gives the WCA ID, the name and the link to Mi cuenta → Acceso (nothing is linked automatically) | Same |

## Web analytics

| E-mail | When | Recipient |
| --- | --- | --- |
| Resumen semanal de visitas de la web | Every Monday at 09:00 (Madrid), once the weekly report exists and the feature is switched on | The board's web notifications address |

It lists the period, unique visitors, valid requests, the five most viewed pages and the top referring websites. The figures come from the server logs, without cookies and with masked IP addresses; the full HTML report stays on the server. Details: [technical/analytics.md](../technical/analytics.md).

## Staging

In staging only addresses on the test allow-list receive mail; everything else is silently skipped (and noted in the logs).

## Deliverability

Mails leave through Google Workspace from `no-reply@speedcubingmadrid.org`. The domain publishes the records that let inboxes trust them (checked 2026-12-11):

| Record | Value (summary) |
| --- | --- |
| SPF (`speedcubingmadrid.org` TXT) | `v=spf1 include:_spf.google.com ~all` |
| DKIM (`google._domainkey`) | Google Workspace key published |
| DMARC (`_dmarc`) | `v=DMARC1; p=none; rua=mailto:rua@dmarc.brevo.com` (reports to Brevo, set up in the WordPress era) |

A password-reset mail sent from staging arrived in Gmail with **SPF, DKIM and DMARC: PASS** ("Mostrar original"). In Outlook/Hotmail (2026-12-12) staging mails arrive in **Junk**: authentication passes, but Microsoft gives no reputation to a sender with almost no history and DMARC `p=none`. Still to do: read the verdict in the message headers (`Authentication-Results`, `X-MS-Exchange-Organization-SCL`), recheck once real volume exists, check each template in Outlook (layout) and, once the old WordPress/Brevo sending is gone, move DMARC to `p=quarantine` with reports to an address of the association (DNS at Squarespace).
