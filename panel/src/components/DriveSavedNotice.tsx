import { Alert, Anchor } from "@mantine/core";
import type { DriveSaved } from "../api/drive";

/** Shown after "Guardar en Drive": the sheet's name and a link that opens it in a new tab. */
export function DriveSavedNotice({ saved }: { saved: DriveSaved }) {
  return (
    <Alert color="green" title="Guardado en Drive">
      Se ha creado «{saved.name}» en la carpeta de exportaciones de la junta.{" "}
      <Anchor href={saved.url} target="_blank" rel="noopener noreferrer">
        Abrir la hoja
      </Anchor>
    </Alert>
  );
}
