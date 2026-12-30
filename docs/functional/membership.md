# Membership: "Hazte socio" and "Mi cuenta → Socio"

How a person becomes a member from the website and how they see their membership. Technical side: [../technical/membership.md](../technical/membership.md), [../technical/web-frontend.md](../technical/web-frontend.md).

The fee is **10 EUR per year**, paid by card on the payment provider's page (Stripe). It renews automatically; cancelling takes effect at the end of the paid period. After each payment (join or automatic renewal) the person has **14 calendar days to withdraw** and get the whole fee back (advisor 2026-12-14: the consumer law gives no exception for associations); after that the fee is not refundable. The welcome and renewal-receipt mails remind the 14 days and link the fee terms, which include the model withdrawal form. How the board handles a withdrawal: [admin panel](admin-panel.md#withdrawal-14-days). The wording shown in the summary is a **draft** ("BORRADOR — pendiente de texto legal (U-11)").

**Members' Google Group.** While someone is a member, the address that receives the membership e-mails (their own; for a minor, the guardians', plus the minor's own from 14 with their own access) is in the members' Google Group (`notificaciones-socios@`), so the board can write to all members at once. It is added within the hour after joining and removed within the hour after the membership ends. Addresses the board adds to the group by hand are left alone. Only in production. Details: [google-groups-and-drive](../technical/google-groups-and-drive.md).

## `/hazte-socio`

A short wizard. Steps depend on whether the visitor is signed in.

| Step | Anonymous | Signed in |
| --- | --- | --- |
| **Cuenta** (name, surname, e-mail, password) | shown | skipped |
| **Datos** (birth date; guardian data if under 18) | shown | shown only if the birth date or the guardian data is missing; a stored birth date is read-only |
| **Consentimientos** (same texts as `/registro`; "tratamiento de datos" is required) | shown | shown only if a required consent is missing |
| **Resumen y pago** (fee summary, anti-spam check only when anonymous, button **Pagar con tarjeta**) | shown | shown |

- A signed-in person with a complete profile lands directly on **Resumen y pago**. The same happens when Stripe sends them back with `?step=pago` after cancelling (`/hazte-socio?step=pago`); if something is still missing, the wizard starts at the first missing step instead.
- The **Cuenta** step also offers **Continuar con la WCA** (sign in, or sign up with the WCA and come back); signed-in people without WCA ID see an optional hint to link the WCA from Mi cuenta > Acceso (not needed to join). See [accounts](accounts.md#wca-account).
- Anonymous visitors create their account as part of the flow and are signed in right away; they do not need to confirm their e-mail before paying (the confirmation e-mail is sent as usual).
- **Pagar con tarjeta** sends the data to the API and redirects the browser to the Stripe payment page.
- **For a child** (guardianships): Hazte socio is always for the signed-in person. A guardian makes a child a member from Mi cuenta > Hijos y tutores > **Hacerle socio**: the session moves into the child's account and the same wizard runs for it, under the notice "Estás haciendo socio a *X*. La cuota y la Liga son de su cuenta; pagas tú." (**Volver a mi cuenta** goes back to the list of children). The guardian fills the guardian data (their name is pre-filled), gives the consents and pays; the payer on Stripe is the guardian, as for any minor. See [accounts](accounts.md#children-and-guardians).

```mermaid
flowchart TD
  A[/hazte-socio/] --> B{Signed in?}
  B -- no --> C[Cuenta] --> D[Datos] --> E[Consentimientos] --> F[Resumen y pago]
  B -- yes --> G{Profile complete?}
  G -- no --> D2[Datos / Consentimientos: only what is missing] --> F
  G -- yes --> F
  F -->|Pagar con tarjeta| S[Stripe payment page]
  S -->|paid| T["/hazte-socio/gracias"]
  S -->|cancelled| A2["/hazte-socio?step=pago"]
  T --> M[Ya eres socio]
```

### Messages and edge cases

| Situation | What the person sees |
| --- | --- |
| E-mail already has an account (anonymous) | "Ya tienes cuenta con ese correo: inicia sesión para hacerte socio." + link **Iniciar sesión** (returns to `/hazte-socio`) |
| Already a member | "Ya eres socio o socia." + link to **Mi cuenta → Socio** (also shown when opening the wizard as a member) |
| Stripe unavailable | "No hemos podido abrir la página de pago. Inténtalo de nuevo en unos minutos." The account and data are kept; retrying only needs the payment page |
| Profile became incomplete while paying | Notice and the wizard shows the missing steps |
| Too many attempts | "Demasiadas peticiones. Inténtalo de nuevo en unos minutos." (anonymous joins are limited per IP) |

## `/hazte-socio/gracias`

Stripe returns here after payment (`?session_id=...`). The page asks the API every 2 seconds, for up to 30 seconds, whether the payment has been registered:

- **member** → "¡Ya eres socio!" with a link to **Mi cuenta → Socio**.
- **no answer in 30 s** → "Estamos confirmando el pago. Te avisaremos por correo en cuanto esté listo." + link to Mi cuenta (the payment confirmation can arrive later).
- Session still open or expired → "El pago no se ha completado. No te hemos cobrado nada." + **Volver a intentarlo**.
- Unknown session → "No encontramos ese pago."
- Not signed in → redirected to sign-in and back.

## Mi cuenta → Socio

`/cuenta?tab=socio` (or `/cuenta#socio`).

| State | Label | Notes |
| --- | --- | --- |
| registered | Sin cuota | button **Hacerte socio** |
| payment_started | Pago iniciado | button **Terminar el pago** |
| member | Socio | "Se renueva el <date>" |
| scheduled_cancellation | Socio (baja programada) | "Tu cuota termina el <date>" |
| payment_pending | Pago pendiente | warning to update the payment method. Still a member, also after the end date, until Stripe gives up (about 3 weeks of retries) and cancels the subscription; the recorded end is then the original date |
| expired | Cuota caducada | button **Hacerte socio** |

Also shown: "Socio desde <date>" (historical membership), the receipts table (date, amount, status Pagado / Reembolso parcial / Reembolsado, link **Ver recibo**) and, when the person has paid before, the button **Gestionar pago**, which opens the Stripe customer portal (update card, cancel at period end). The portal returns to this tab. An adult whose payments are still in their guardian's name sees a notice ("Los pagos siguen a nombre de tu tutor. Puedes cambiar los datos de pago en «Gestionar pago».") until the payer data in the portal changes.

## Members area (menu "Área socios", members only)

Visible in the header only to people who are members. Both pages are personal (never cached, not indexed) and send people who are not signed in to sign-in and back.

- **`/area-socios/documentos`**: documents reserved for members (accounts, assembly minutes...), grouped as Actas de asamblea, Cuentas and Otros documentos. Each group first lists its **Google Drive folders** (the board keeps the minutes and the accounts in Drive, decision 2026-12-14; they open in a new tab) and then the uploaded files, newest first, each with date and size and a download link. Signed in but not a member: "Esta sección es solo para socios y socias" with a **Hazte socio** button. The board adds the Drive links and uploads the documents from the admin panel. The Drive addresses are only sent to members, never written in the public pages.
- **`/area-socios/cancelar`**:
  - Subscription active: explains that the person stays a member until the end of the paid period and will not be charged again, and asks for confirmation ("¿Cancelar tu suscripción?", **Sí, cancelar** / **No, volver**). After confirming: "Tu baja queda programada..." and a confirmation e-mail.
  - Cancellation already scheduled: "Tu baja está programada para el <date>" and the button **Mantener mi cuota**, which undoes it (the membership renews normally).
  - Paid another way (no automatic subscription): "Tu cuota se pagó por otro medio..." with a link to **Contacto** to write to the board.
  - Not a member: invitation to join.

## E-mails

All are in Spanish, sent from the web (see [e-mails](emails.md) for the general rules). A minor's mails go to **every guardian** with an account (their sign-in address) and to the guardian address given in the member data; from 14 on, if the young person has their own access, they get a copy. Adults get them at their own address. Each mail is sent at most once per event, even if Stripe or the daily jobs repeat it.

| E-mail | When | Who |
| --- | --- | --- |
| Ya eres socio de la AMS (`welcome`) | First payment received. Includes the receipt link and, if the address is still unconfirmed, the confirmation link, and the 14-day withdrawal reminder with a link to the fee terms. | Member / guardian |
| Hemos renovado tu cuota (`renewal-receipt`) | A yearly renewal was charged. Receipt link and the 14-day withdrawal reminder. | Member / guardian |
| Tu cuota se renovará pronto / termina pronto (`renewal-notice`) | 30 days before the end. Says it renews automatically, or (scheduled cancellation, manual or migrated membership) invites to renew. | Member / guardian |
| No hemos podido cobrar tu cuota (`payment-failed`) | A renewal charge failed. Link to «Gestionar pago». | Member / guardian |
| Hemos programado la baja (`cancellation-scheduled`) | The member scheduled the cancellation. Shows the end date. | Member / guardian |
| Tu cuota sigue activa (`reactivated`) | The scheduled cancellation was undone. | Member / guardian |
| Tu cuota ha terminado (`ended`) | The membership ended (not renewed or cancelled). | Member / guardian |
| Tu pago se quedó a medias / ¿Sigues queriendo hacerte socio? (`abandoned-checkout`) | 24 hours and 7 days after an unfinished payment, only if they are still not a member and the payment really is not complete. Link to resume. | Member / guardian |
| Revisa los datos de pago (`adult-payer-notice`) | The member turned 18 (within the last 7 days) and payments are still in the guardian's name. | The member only |
| Resumen diario de socios (`board-daily-summary`) | Every morning, if something happened in the last 24 hours (new members, renewals, ended, failed payments; counts only). | The board address (`Membership:BoardEmail`; none configured = not sent) |

Back to [functional index](README.md).
