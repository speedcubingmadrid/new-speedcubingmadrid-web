// Toast for pages that do not exist yet. Works without React: any `<a href="#" data-unavailable>` shows it
// (delegated click listener, installed once from the base layout). The live region `#toast-region` is in Base.astro.

export const UNAVAILABLE_MESSAGE = 'Esta página aún no está disponible';
export const TOAST_DURATION_MS = 4000;

let timer: ReturnType<typeof setTimeout> | undefined;

/** Replaces the current toast (no stacking) and removes it after `duration`. */
export function showToast(
  message: string = UNAVAILABLE_MESSAGE,
  duration = TOAST_DURATION_MS,
  doc: Document = document,
): void {
  const region = doc.getElementById('toast-region');
  if (!region) return;
  if (timer) clearTimeout(timer);
  region.textContent = '';
  const toast = doc.createElement('p');
  toast.className = 'toast';
  toast.textContent = message;
  region.append(toast);
  timer = setTimeout(() => {
    toast.remove();
  }, duration);
}

let installed = false;

export function installToastLinks(doc: Document = document): void {
  if (installed) return;
  installed = true;
  doc.addEventListener('click', (event) => {
    const target = event.target;
    if (!(target instanceof Element)) return;
    const link = target.closest('[data-unavailable]');
    if (!link) return;
    event.preventDefault();
    showToast(link.getAttribute('data-unavailable') || UNAVAILABLE_MESSAGE, TOAST_DURATION_MS, doc);
  });
}
