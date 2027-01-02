# Galleries

Phase 3 (D-090, D-092). Photo albums of competitions and activities, **for members only**. The board fills them by uploading photos to
Google Drive; the web picks them up every night. Server and panel: PR G1; the members' pages on the web: PR G2; years and
photographers: PR G3.

## Folders in Drive

```
Web AMS/
└── Galerías/
    ├── 2027/                     ← one folder per year (the name is just the year)
    │   ├── Getafe Open/          ← one folder per gallery
    │   │   ├── Bryant/           ← optional: one folder per photographer
    │   │   ├── Ana López/
    │   │   └── (photos)          ← photos loose in the gallery folder are fine too
    │   └── Open de Madrid/
    └── 2026/
```

- Folders inside «Galerías» whose name is not a year are ignored, and so are folders inside a photographer folder.
- The name of a photographer folder is what members see («Fotos de Bryant»); renaming the folder renames it on the web the
  next night, and moving a photo between photographer folders moves it too.

## How a gallery is made

1. In **«Galerías»**, inside the folder of the year (create it the first time: «2027»), create a folder for the album (for
   example «Getafe Open») and upload the photos, loose or in one subfolder per photographer: from Drive on the computer, the
   Drive app on the phone, or the Drive desktop app.
2. In the panel, **Galerías → Nueva galería**: pick that folder (shown as «2027 / Getafe Open»), give a title (the folder's
   name is suggested), a date (it must be in the folder's year) and an optional description.
3. **That night at 3:00** the web reads the folder: each photo is turned into two web versions (400 and 1.600 px on the long
   side, WebP), upright, with **every metadata removed** (camera data, **location**, date). There is no button to read it
   sooner (spec); a Workspace admin can start the job from Sistema → Hangfire if it is urgent.
4. Check the photos in the panel: **hide** the ones that must not be shown (for example someone without photo consent, or a
   minor whose guardian did not consent), choose the **cover**, change the **order** (arrows; on the web each photographer's
   photos keep that order), and **publish** the gallery.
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
- The title, date (within its year) and description can be changed at any time. The web address
  (`/galerias/<year>/<slug>`) is fixed when the gallery is created (year folder and title). Moving the gallery folder to
  another year folder does not move the gallery: create it again from the new place.

## What members see

The same folders as in Drive, with a breadcrumb trail on top (Galerías › 2027 › Getafe Open › Bryant):

- **Galería** in the main menu (only shown to members) opens `/galerias`: one card per year, newest first, with the cover of
  its newest gallery and the number of galleries.
- A year (`/galerias/2027`): its published galleries, newest first, each with its cover, title, date, number of photos and
  of photographers.
- A gallery (`/galerias/2027/getafe-open`): title, date, description, one card per photographer (with the first of their
  photos and how many) and, under «Más fotos», the loose photos.
- A photographer (`/galerias/2027/getafe-open/bryant`): that photographer's photos.
- A photo opens the viewer (the large version): **Anterior / Siguiente** buttons or the arrow keys (within the photos shown),
  **Cerrar**, Escape or a click outside to close.
- Someone signed in who is not a member sees "Las galerías son solo para socios y socias" with **Hazte socio**; someone not
  signed in goes to the login first. An unknown or unpublished gallery, year or photographer: "No hemos encontrado esta galería". A published gallery with no visible photo yet (photos not uploaded, or all hidden) is left out of the lists; its direct address says "Todavía no hay fotos en esta galería". Empty year or photographer folders are not shown.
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
