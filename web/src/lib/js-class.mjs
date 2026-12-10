// Inline script that marks a JS-capable browser before the first paint (Base.astro). Astro does not hash `is:inline`
// scripts into the CSP, so astro.config.mjs adds the hash of this exact text: keep both reading this constant.
export const JS_CLASS_SCRIPT = "document.documentElement.classList.add('js');";
