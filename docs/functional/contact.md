# Contact form

Anyone can write to the association from `/contacto` without an account. Technical details: [contact](../technical/contact.md).

## What the visitor fills in

- Name and e-mail.
- Subject: General, Socios, Liga, Competiciones or Otro.
- Message: 10 to 5000 characters.
- Acceptance of the privacy policy (required).
- An anti-spam check (ALTCHA, solved by the browser without puzzles for the user).

## What happens

1. The message goes to the board's notifications address. Replying to it answers the visitor directly.
2. The visitor receives a copy by e-mail with an acknowledgement.
3. **Nothing is kept** on the website once the two e-mails are delivered (while they wait to be sent, or if delivery keeps failing, the text sits encrypted in the mail queue).

## Limits

- 5 messages per hour per connection (IP address). Beyond that the form asks the visitor to try again later.
- If the anti-spam check expires (5 minutes) the form asks to repeat it.

## Messages the visitor can see

All validation messages are in Spanish and come from stable codes (for example "El mensaje es demasiado corto"). The form never says whether an e-mail address belongs to a member.
