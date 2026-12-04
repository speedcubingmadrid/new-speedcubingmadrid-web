import type { AdminRole } from "../api/types";

/** Web roles a member account can have. They only control the "Panel" button of the public site. */
export const WEB_ROLES: { value: AdminRole; label: string }[] = [
  { value: "board", label: "Junta directiva" },
  { value: "content_editor", label: "Editor de contenido" },
];

export function roleLabel(role: string): string {
  return WEB_ROLES.find((r) => r.value === role)?.label ?? role;
}

/** Returns the roles with `role` switched on or off, in the canonical order of `WEB_ROLES`. */
export function toggleRole(
  roles: readonly AdminRole[],
  role: AdminRole,
  on: boolean,
): AdminRole[] {
  const set = new Set(roles);
  if (on) set.add(role);
  else set.delete(role);
  return WEB_ROLES.map((r) => r.value).filter((r) => set.has(r));
}

export function sameRoles(a: readonly string[], b: readonly string[]): boolean {
  return (
    a.length === b.length && [...a].sort().join("|") === [...b].sort().join("|")
  );
}
