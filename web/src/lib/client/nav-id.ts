/** Element id for a navigation submenu: `nav-` + the label as ASCII lowercase words joined by `-` ("Liga AMS" → `nav-liga-ams`). */
export function navId(label: string): string {
  const slug = label
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '');
  return `nav-${slug}`;
}
