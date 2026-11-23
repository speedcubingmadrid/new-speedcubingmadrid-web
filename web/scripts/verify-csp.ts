// Fetches pages from a running web server and fails when one is not covered by its own CSP (see src/lib/csp-check.ts).
// Run with: node --experimental-strip-types scripts/verify-csp.ts http://127.0.0.1:4321 / /blog /acceder
import { cspProblems } from '../src/lib/csp-check.ts';

const [base, ...paths] = process.argv.slice(2);
if (!base || paths.length === 0) {
  console.error('usage: verify-csp.ts <base-url> <path>...');
  process.exit(2);
}

let failed = false;
for (const path of paths) {
  const response = await fetch(new URL(path, base));
  const html = await response.text();
  const problems = cspProblems(html, response.headers.get('content-security-policy'));
  console.log(`${problems.length === 0 ? 'ok  ' : 'FAIL'} ${response.status} ${path}`);
  for (const problem of problems) console.log(`       ${problem}`);
  failed ||= problems.length > 0;
}
process.exit(failed ? 1 : 0);
