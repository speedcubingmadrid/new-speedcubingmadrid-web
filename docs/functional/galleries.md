# Galleries

Phase 3 (D-090). Photo albums of competitions and activities, **for members only**. The board fills them by uploading photos to
Google Drive; the web picks them up every night. Server and panel: PR G1; the members' pages on the web: PR G2.

## How a gallery is made

1. In the shared drive **«Web AMS»**, folder **«Galerías»**, create a folder for the album (for example «Open de Madrid 2027»)
   and upload the photos to it: from Drive on the computer, the Drive app on the phone, or the Drive desktop app.
2. In the panel, **Galerías → Nueva galería**: pick that folder, give a title (the folder's name is suggested), a date and an
   optional description.
3. **That night at 3:00** the web reads the folder: each photo is turned into two web versions (400 and 1.600 px on the long
   side, WebP), upright, with **every metadata removed** (camera data, **location**, date). There is no button to read it
   sooner (spec); a Workspace admin can start the job from Sistema → Hangfire if it is urgent.
4. Check the photos in the panel: **hide** the ones that must not be shown (for example someone without photo consent, or a
   minor whose guardian did not consent), choose the **cover**, change the **order** (arrows), and **publish** the gallery.
   Members see nothing until it is published.

## Afterwards

- **New photos** uploaded to the folder appear the next night, at the end of the gallery (visible right away if the gallery
  is published).
- **A photo replaced** in Drive (same file, new content) is updated the next night; it keeps its place, cover and hidden state.
- **A photo deleted** (or moved out of the folder) in Drive disappears from the web the next night.
- **Photos that cannot be read** (iPhone HEIC, RAW, files over 40 MB, damaged files) are skipped and named in the panel
  («Revisar»), so they can be uploaded again as JPEG, PNG or WebP. If the folder itself cannot be read (deleted, moved out of
  «Galerías», Drive down), the panel says so and the photos already in the web stay.
- **Unpublish** with the same switch. **Borrar galería** removes it from the web only: the Drive folder and its photos stay.
- The title, date and description can be changed at any time. The web address (`/galerias/<slug>`) is fixed when the
  gallery is created (title and year).

## What members see

- **Galería** in the main menu (only shown to members) opens `/galerias`: the published galleries, newest first, each with
  its cover, title, date and number of photos.
- A gallery (`/galerias/<slug>`): title, date, description and a grid of photos. A photo opens the viewer (the large
  version): **Anterior / Siguiente** buttons or the arrow keys, **Cerrar**, Escape or a click outside to close.
- Someone signed in who is not a member sees "Las galerías son solo para socios y socias" with **Hazte socio**; someone not
  signed in goes to the login first. An unknown or unpublished gallery: "No hemos encontrado esta galería".
- The pages are not indexed by search engines (robots and `noindex`) and never cached by the web.

## Who can do what

| Who | What |
| --- | --- |
| Board and content editors (panel, Google sign-in) | Everything above: **Galerías** in the panel menu |
| Members (signed in, member now) | See the published galleries and their visible photos in `/galerias` |
| Everyone else | Nothing: the photos are only served to members, never from a public address |

## Privacy

- Photos are personal data of the people in them. Members-only galleries, hidden photos and the removal of location data
  follow the spec ("las galerías solo muestran a quien dio el consentimiento de fotos; se quita la ubicación").
- The web cannot know who appears in a photo: **checking consents before publishing is the board's job** (the "Fotos"
  consent of each member is in their file).
- The privacy policy explains all this in its section 2.7 "Galería de socios" (and Google Drive as a processor, and the
  retention row).
- A person who asks for a photo to be taken down: hide it in the panel (immediate) and delete it from Drive.

See the technical side in [galleries](../technical/galleries.md).
