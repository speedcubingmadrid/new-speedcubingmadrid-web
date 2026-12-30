// Texts of the panel home pendings (pure, unit tested).

/** What the person was doing when the WCA ID turned out to be on another account (`kind` of the conflict). */
export function conflictKindLabel(kind: string): string {
  switch (kind) {
    case "signup":
      return "Alta con la WCA";
    case "link":
      return "Vincular la WCA";
    case "mismatch":
      return "WCA ID distinto del de su cuenta de la WCA";
    case "nightly":
      return "Comprobación nocturna";
    default:
      return kind;
  }
}

export function personName(person: { firstName: string; lastName: string } | null | undefined): string {
  return person ? `${person.firstName} ${person.lastName}`.trim() : "Cuenta eliminada";
}

/** "3 pendientes" / "Nada pendiente". */
export function pendingCount(count: number): string {
  if (count === 0) return "Nada pendiente";
  return count === 1 ? "1 pendiente" : `${count} pendientes`;
}
